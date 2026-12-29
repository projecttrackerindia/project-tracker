import { expect, test, type Page } from '@playwright/test'
import { seedTeam, signInUI, sql, uniqueEmail } from './helpers'

/* Hours in one press, buttons under notifications, inviting again, two projects with one name, reporting and blocking. */

const shot = async (page: Page, name: string) => { if (process.env.LOOK) { await page.waitForTimeout(600); await page.screenshot({ path: `/tmp/look/${name}.png` }) } }
const wide = async (page: Page) => expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(0)
/** Every day is a work day and the day ends at once, so it is always time to ask. */
const evening = async (ws: string) => {
  await sql(`update "Workspaces" set "WorkDays" = 127, "TimesheetDueDay" = 0, "TimesheetDueTime" = '23:59' where "Id" = $1`, [ws])
  await sql('update "Members" set "WeeklyHours" = 56 where "WorkspaceId" = $1', [ws])
  await sql(`insert into "WorkHours" ("WorkspaceId", "Start", "End") values ($1, '00:00', '00:01') on conflict ("WorkspaceId") do update set "Start" = '00:00', "End" = '00:01'`, [ws])
}

test('the day is saved in one press, with a change first', async ({ page }) => {
  const t = await seedTeam('hours'), me = t.owner.me
  await evening(me.workspaceId)
  const p = await t.owner.call('POST', '/projects', { name: 'Shop app', memberIds: [] })
  for (const title of ['UPI payment page', 'New logo', 'Order emails for customers who paid but got nothing']) await t.owner.call('POST', '/tasks', { projectId: p.id, title, assigneeMemberId: me.memberId, status: 'InProgress' })
  await signInUI(page, t.emails.owner, undefined, '/my-work?hours=today')
  const card = page.getByRole('region', { name: /Today you worked on these/ })
  await expect(card).toBeVisible()
  await shot(page, 'hours-d')
  const all = await card.getByRole('listitem').count(), first = card.getByRole('listitem').first()
  await expect(card.getByRole('button', { name: /^Yes, save 8h$/ })).toBeVisible()
  await first.getByRole('button', { name: /^Less time/ }).click()
  await expect(card.getByRole('button', { name: /^Yes, save 7\.5h$/ })).toBeVisible()
  await page.setViewportSize({ width: 390, height: 844 }); await wide(page); await shot(page, 'hours-p'); await page.setViewportSize({ width: 1280, height: 800 })
  await card.getByRole('button', { name: /^Yes, save/ }).click()
  await expect(page.locator('.toast')).toContainText('7.5h saved for today.')
  await expect(card).toHaveCount(0)
  const day = await sql('select count(*)::int as n, sum("Minutes")::int as m from "TimeEntries" where "MemberId" = $1', [me.memberId])
  expect(day.rows[0]).toEqual({ n: all, m: 450 })
  await page.goto('/'); await expect(page.locator('.tm-stats')).toBeVisible(); await expect(page.locator('.day-ask')).toHaveCount(0)
})

test('not now means not today', async ({ page }) => {
  const t = await seedTeam('later'), me = t.owner.me
  await evening(me.workspaceId)
  const p = await t.owner.call('POST', '/projects', { name: 'Shop app', memberIds: [] })
  await t.owner.call('POST', '/tasks', { projectId: p.id, title: 'UPI payment page', assigneeMemberId: me.memberId, status: 'InProgress' })
  await signInUI(page, t.emails.owner)
  await page.getByRole('button', { name: 'Not now' }).click()
  await expect(page.locator('.day-ask')).toHaveCount(0)
  await page.goto('/my-work'); await expect(page.getByRole('heading', { name: 'My week' })).toBeVisible(); await expect(page.locator('.day-ask')).toHaveCount(0)
})

test('a button under a notification does it, and says so in the same place', async ({ page, context, baseURL }) => {
  const t = await seedTeam('press'), me = t.owner.me
  const p = await t.owner.call('POST', '/projects', { name: 'Shop app', memberIds: [] })
  const task = await t.owner.call('POST', '/tasks', { projectId: p.id, title: 'UPI payment page', assigneeMemberId: me.memberId })
  await context.grantPermissions(['notifications'], { origin: baseURL })
  await signInUI(page, t.emails.owner)
  await page.evaluate(async () => { await navigator.serviceWorker.register('/sw.js'); await navigator.serviceWorker.ready })
  const sw = context.serviceWorkers()[0] ?? await context.waitForEvent('serviceworker')
  const press = (note: object, action: string, reply?: string) => sw.evaluate(async ([n, action, reply]) => {
    const w = self as any
    await w.show(n); const [it] = await w.registration.getNotifications({ tag: n.tag })
    const buttons = it.actions.map((a: any) => [a.action, a.title, a.type])
    w.dispatchEvent(new w.NotificationEvent('notificationclick', { notification: it, action, ...(reply === undefined ? {} : { reply }) }))
    for (let i = 0; i < 60; i++) { await new Promise(r => setTimeout(r, 100)); const [x] = await w.registration.getNotifications({ tag: n.tag }); if (x && x.title !== n.title) return { buttons, title: x.title, body: x.body } }
    return { buttons }
  }, [note, action, reply] as [any, string, string | undefined])
  expect(await press({ title: 'You have a new task: UPI payment page', body: 'Shop app', tag: 'a', link: `/tasks/${task.id}`, acts: [{ a: 'done', t: 'Mark done', d: 3, o: task.id }] }, 'done'))
    .toMatchObject({ title: 'Marked done', body: 'You have a new task: UPI payment page' })
  expect((await t.owner.call('GET', `/tasks/${task.id}`)).task.status).toBe('Done')
  // A key that isn't good (any more) changes nothing and says what to do.
  expect(await press({ title: 'Bala sent their timesheet', tag: 'b', link: '/time', acts: [{ a: 'approve', t: 'Approve', d: 1, o: task.id, k: 'A'.repeat(71) }] }, 'approve'))
    .toMatchObject({ title: "That didn't work", body: 'Open Project Tracker to do this.' })
})

test('giving work to someone who has not joined says so, and invites them again', async ({ page }) => {
  const t = await seedTeam('joined'), email = uniqueEmail('new')
  const p = await t.owner.call('POST', '/projects', { name: 'Shop app', memberIds: [] })
  await t.owner.call('POST', '/members/invite', { emails: [email], role: 'Member' })
  const who = (await t.owner.call<{ id: string; email: string }[]>('GET', '/members')).find(m => m.email === email)!
  await sql(`update "Members" set "InvitedAt" = now() - interval '2 days' where "Id" = $1`, [who.id])
  await signInUI(page, t.emails.owner, undefined, `/tasks?project=${p.id}`)
  await page.getByRole('button', { name: 'Create', exact: true }).click(); await page.getByRole('menuitem', { name: 'Task', exact: true }).click()
  const box = page.getByRole('dialog')
  await box.getByLabel('What needs doing?').fill('Write the release notes')
  await box.getByLabel("Who's doing it").click(); await page.getByRole('option', { name: email }).click()
  await expect(box.locator('.not-joined')).toContainText("hasn't joined yet")
  await shot(page, 'joined-d')
  await box.getByRole('button', { name: 'Send the invitation again' }).click()
  await expect(box.locator('.not-joined')).toContainText('Invitation sent')
  expect((await sql(`select count(*)::int as n from "OutboxEmails" where "To" = $1 and "Kind" = 'invite'`, [email])).rows[0].n).toBe(2)
  await box.getByRole('button', { name: 'Create task' }).click()
  await page.locator('.toast').getByRole('link', { name: 'Open' }).click()
  await expect(page.locator('.props .not-joined')).toBeVisible()
  await shot(page, 'joined-task-d')
  // Too soon: said in plain words.
  await page.locator('.props').getByRole('button', { name: 'Send the invitation again' }).click()
  await expect(page.locator('.toast.error')).toContainText('less than an hour ago')
  await page.setViewportSize({ width: 390, height: 844 }); await wide(page)
})

test('a second project with the same name is asked about', async ({ page }) => {
  const t = await seedTeam('names')
  await t.owner.call('POST', '/projects', { name: 'Phone Pay api', memberIds: [] })
  await signInUI(page, t.emails.owner, undefined, '/projects')
  await page.getByRole('button', { name: 'Create', exact: true }).click(); await page.getByRole('menuitem', { name: 'Project', exact: true }).click()
  const box = page.getByRole('dialog', { name: 'New project' })
  await box.getByLabel('Project name').fill('PhonePay API')
  await expect(box.locator('.same-name')).toContainText('There is already a project called Phone Pay api')
  await shot(page, 'name-d')
  await box.getByRole('button', { name: 'Create project' }).click()
  const ask = page.getByRole('dialog', { name: 'Two projects with this name?' })
  await shot(page, 'name-ask-d')
  await ask.getByRole('button', { name: 'Go back' }).click()
  await expect(box.getByLabel('Project name')).toHaveValue('PhonePay API')
  await box.getByLabel('Project name').fill('PhonePay API 2027'); await expect(box.locator('.same-name')).toHaveCount(0)
  await box.getByLabel('Project name').fill('PhonePay API')
  await box.getByRole('button', { name: 'Create project' }).click(); await ask.getByRole('button', { name: 'Use this name anyway' }).click()
  await expect(page).toHaveURL(/\/tasks\?project=/)
  expect((await t.owner.call<{ name: string }[]>("GET", "/projects")).filter(p => /^phone/i.test(p.name)).length).toBe(2)
})

test('reporting a message, blocking the person, and the admin removing it', async ({ page, browser }) => {
  const t = await seedTeam('safe')
  const chat = (await t.dev.call('POST', '/conversations/direct', { memberId: t.owner.me.memberId })).id as string
  const group = (await t.owner.call('POST', '/conversations/group', { title: 'Launch', memberIds: [t.dev.me.memberId, t.lead.me.memberId] })).id as string
  await t.dev.call('POST', `/conversations/${group}/messages`, { body: 'Something rude in the group' })
  await t.dev.call('POST', `/conversations/${chat}/messages`, { body: 'Something rude' })
  const name = t.dev.me.name
  await signInUI(page, t.emails.lead, undefined, `/messages?c=${group}`)
  const msg = page.getByRole('article', { name: new RegExp(name) }).last()
  await msg.focus(); await page.keyboard.press('Enter')
  await page.getByRole('menuitem', { name: 'Report' }).click()
  const box = page.getByRole('dialog', { name: 'Report this message' })
  await expect(box.getByRole('button', { name: 'Send report' })).toBeDisabled()
  await box.getByText('Harassment or bullying').click(); await box.getByLabel('Anything to add?').fill('Third time this week')
  await shot(page, 'report-d')
  await box.getByText(`Also block ${name}`).click(); await box.getByRole('button', { name: 'Send report' }).click()
  await expect(page.locator('.toast')).toContainText('Thank you')
  await expect(page.locator('.msg-folded')).toBeVisible(); await expect(page.getByRole('log').getByText('Something rude in the group')).toHaveCount(0)
  await shot(page, 'folded-d')
  await page.locator('.msg-folded').getByRole('button', { name: 'Show' }).click(); await expect(page.getByText('Something rude in the group').last()).toBeVisible()
  await page.goto('/settings/privacy'); await expect(page.getByRole('heading', { name: 'People you blocked' })).toBeVisible()

  const admin = await (await browser.newContext()).newPage()
  await signInUI(admin, t.emails.owner, undefined, '/settings/reports')
  const card = admin.getByRole('article', { name: new RegExp(`about ${name}`) })
  await expect(card).toContainText('Something rude in the group'); await expect(card).toContainText('Third time this week')
  await shot(admin, 'reports-d'); await admin.setViewportSize({ width: 390, height: 844 }); await wide(admin); await shot(admin, 'reports-p'); await admin.setViewportSize({ width: 1280, height: 800 })
  await card.getByRole('button', { name: 'Remove the message' }).click(); await admin.getByRole('dialog').getByRole('button', { name: 'Remove', exact: true }).click()
  await expect(admin.getByRole('heading', { name: 'Earlier' })).toBeVisible()

  // Blocking from a private chat, and taking it back
  await admin.goto(`/messages?c=${chat}`)
  await admin.getByRole('button', { name: /details/i }).first().click()
  await shot(admin, 'details-d')
  await admin.getByRole('dialog').getByRole('button', { name: 'Block' }).click(); await admin.getByRole('dialog', { name: `Block ${name}?` }).getByRole('button', { name: 'Block' }).click()
  await admin.keyboard.press('Escape')
  await expect(admin.locator('.blocked-line')).toBeVisible(); await expect(admin.locator('.composer textarea, textarea[placeholder^="Message"]')).toHaveCount(0)
  await shot(admin, 'blocked-d')
  await expect(t.dev.call('POST', `/conversations/${chat}/messages`, { body: 'Hello?' })).rejects.toThrow('403')
  await admin.locator('.blocked-line').getByRole('button', { name: 'Unblock' }).click()
  await expect(admin.locator('textarea[placeholder^="Message"]')).toBeVisible()
  await t.dev.call('POST', `/conversations/${chat}/messages`, { body: 'Sorry about that' })
  await expect(admin.getByRole('log').getByText('Sorry about that')).toBeVisible()
})

test('the bell: its button stands clear of the list, and notifications can be cleared and brought back', async ({ page }) => {
  const t = await seedTeam('bell')
  for (let i = 1; i <= 12; i++) await t.lead.call('POST', '/tasks', { projectId: t.project.id, title: `Task ${i} with a rather long name that needs a second line in this small panel`, assigneeMemberId: t.qa.me.memberId })
  await signInUI(page, t.emails.qa)
  for (const [w, h, n] of [[1280, 800, 'd'], [1280, 560, 'low'], [390, 780, 'p']] as const) {
    await page.setViewportSize({ width: w, height: h })
    await page.getByRole('button', { name: /^Notifications/ }).first().click()
    const bell = page.getByRole('dialog', { name: 'Notifications' })
    await expect(bell.locator('.bell-item')).toHaveCount(8)
    const list = (await bell.locator('.bell-list').boundingBox())!, foot = (await bell.locator('footer').boundingBox())!
    expect(foot.y).toBeGreaterThanOrEqual(list.y + list.height); expect(foot.y + foot.height).toBeLessThanOrEqual(h)
    await expect(bell.getByRole('link', { name: 'See all notifications' })).toBeInViewport({ ratio: 1 })
    await shot(page, 'bell-' + n)
    await page.keyboard.press('Escape')
  }
  await page.setViewportSize({ width: 1280, height: 800 })
  await page.getByRole('button', { name: /^Notifications/ }).first().click()
  const bell = page.getByRole('dialog', { name: 'Notifications' })
  await bell.locator('.bell-item').first().hover(); await bell.getByRole('button', { name: /^Clear: You have a new task: Task 12/ }).click()
  await expect(bell.getByText(/^You have a new task: Task 12/)).toHaveCount(0)
  await bell.getByRole('button', { name: 'Clear all' }).click()
  await expect(bell.getByText('Nothing here yet')).toBeVisible(); await expect(page.locator('.bell-n')).toHaveCount(0)
  await page.locator('.toast').getByRole('button', { name: 'Undo' }).click()
  await expect(bell.locator('.bell-item')).toHaveCount(8); await expect(bell.getByText(/^You have a new task: Task 12/)).toHaveCount(0)
  await page.goto('/notifications'); await expect(page.locator('.tm-alert').first()).toBeVisible(); await shot(page, 'notes-d')
  await page.setViewportSize({ width: 390, height: 780 }); await wide(page); await shot(page, 'notes-p'); await page.setViewportSize({ width: 1280, height: 800 })
  await page.getByRole('button', { name: 'Clear all' }).click(); await expect(page.getByText('Nothing here yet')).toBeVisible()
})
