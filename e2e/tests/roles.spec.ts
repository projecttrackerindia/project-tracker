import { expect, test } from '@playwright/test'
import { Api, newPerson, seedTeam, signInUI, uniqueEmail, today } from './helpers'

test('roles and permissions: switches, sets, team-only projects, and what a member then sees', async ({ page, browser }) => {
  test.setTimeout(180_000)
  const t = await seedTeam('roles')
  await signInUI(page, t.emails.owner, undefined, '/settings/roles')
  const table = page.getByRole('table', { name: 'Permissions by role' })
  await expect(table.getByRole('columnheader', { name: /^Member/ })).toContainText('2 people')
  await expect(page.getByRole('radio', { name: /^Balanced/ })).toBeChecked()

  // A single switch, saved, and written down. Locked ones say why.
  await expect(table.getByRole('img', { name: 'Member: no. Always owners and admins, because it spends money.' })).toBeVisible()
  const make = table.getByRole('switch', { name: 'Member: Create projects' })
  await expect(make).toHaveAttribute('aria-checked', 'false')
  await make.click()
  await expect(page.getByRole('radio', { name: /^Balanced/ })).not.toBeChecked()
  await page.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByText('Member: can now create projects')).toBeVisible()
  await page.reload()
  await expect(make).toHaveAttribute('aria-checked', 'true')

  // The strict set, and the preview of what it means.
  await page.getByRole('radio', { name: /^Strict/ }).check()
  await expect(make).toHaveAttribute('aria-checked', 'false')
  await expect(page.getByRole('heading', { name: 'See the app as a member' })).toBeVisible()
  await expect(page.locator('.role-as > div').nth(1)).toContainText('Open the weekly report')
  await page.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByRole('region', { name: 'Unsaved changes' })).toHaveCount(0)

  // Every project at once.
  await page.getByRole('button', { name: 'Make all team-only' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Make team-only' }).click()
  await expect(page.getByText('0 for everyone, 1 for only their team')).toBeVisible()

  // A person's card says what they can do and why.
  await page.goto('/settings/team')
  await page.getByRole('button', { name: 'Edit Karan Mehta' }).click()
  await expect(page.getByRole('region', { name: 'What they can do' })).toContainText('Manages Arjun and Meera.')

  // The member: no report, no export, no new project, and a clear word on whom to ask.
  const dev = await newPerson(browser)
  await signInUI(dev, t.emails.dev, undefined, '/projects')
  await expect(dev.getByRole('heading', { name: 'Mobile app' })).toBeVisible()
  await expect(dev.getByText('Team only')).toBeVisible()
  await expect(dev.getByRole('button', { name: 'New project' })).toHaveCount(0)
  await dev.goto('/report')
  await expect(dev.getByText('Ask Ananya if you need this.')).toBeVisible()
  await dev.goto('/time')
  await expect(dev.getByRole('button', { name: 'Log time' })).toBeVisible()
  await expect(dev.getByRole('button', { name: 'Export' })).toHaveCount(0)
  await dev.goto('/settings/roles')
  await expect(dev.getByRole('heading', { name: "This isn't part of your role" })).toBeVisible()
  await dev.goto('/tasks/new')
  await dev.getByRole('dialog').getByRole('combobox', { name: "Who's doing it" }).click()
  await expect(dev.getByRole('option')).toHaveCount(2) // no one yet, and you
  await dev.context().close()
})

test('a guest sees only their project, and a colleague outside the team sees nothing of it', async ({ browser }) => {
  test.setTimeout(120_000)
  const t = await seedTeam('guest')
  const guestEmail = uniqueEmail('guest') // the free plan holds five people, so Meera is the colleague outside the team
  await t.owner.call('POST', '/members/invite', { emails: [guestEmail], role: 'Guest' })
  const guest = await Api.login(guestEmail, { name: 'Gita Client' })
  await t.lead.call('PUT', `/projects/${t.project.id}`, { name: 'Mobile app', memberIds: [t.dev.me.memberId, guest.me.memberId], visibility: 'Team' })
  await t.lead.call('POST', '/projects', { name: 'Internal tools' })

  const g = await newPerson(browser)
  await signInUI(g, guestEmail, undefined, '/projects')
  await expect(g.getByRole('heading', { name: 'Mobile app' })).toBeVisible()
  await expect(g.getByRole('heading', { name: 'Internal tools' })).toHaveCount(0)
  await g.getByRole('button', { name: 'Your menu' }).click()
  await expect(g.getByRole('menuitem', { name: 'Settings' })).toBeVisible()
  await expect(g.getByRole('menuitem', { name: 'Org chart' })).toHaveCount(0)
  await g.context().close()

  const p = await newPerson(browser)
  await signInUI(p, t.emails.qa, undefined, '/projects')
  await expect(p.getByRole('heading', { name: 'Internal tools' })).toBeVisible()
  await expect(p.getByRole('heading', { name: 'Mobile app' })).toHaveCount(0)
  await p.goto(`/tasks/${t.task.id}`)
  await expect(p.getByText('Offline cart sync')).toHaveCount(0)

  // Its lead opens it up from the edit popup.
  const l = await newPerson(browser)
  await signInUI(l, t.emails.lead, undefined, `/tasks?project=${t.project.id}`)
  await l.getByRole('button', { name: /^More/ }).first().click()
  await l.getByRole('menuitem', { name: 'Edit project' }).click()
  await expect(l.getByRole('radio', { name: /^Only its team/ })).toBeChecked()
  await l.getByRole('radio', { name: /^Everyone in the workspace/ }).check()
  await l.getByRole('button', { name: 'Save' }).click()
  await expect(l.getByRole('dialog')).toHaveCount(0)
  await p.goto('/projects')
  await expect(p.getByRole('heading', { name: 'Mobile app' })).toBeVisible()
})

test('hours, blockers and invited people: only what each may know', async ({ browser }) => {
  test.setTimeout(120_000)
  const t = await seedTeam('quiet')
  await t.dev.call('POST', '/time', { taskId: t.task.id, date: today(), hours: 3 })
  // Another team-only project holds what this task waits for.
  const secret = await t.owner.call('POST', '/projects', { name: 'Quiet deal', visibility: 'Team' })
  const waits = await t.owner.call('POST', '/tasks', { projectId: secret.id, title: 'Sign the deal' })
  await t.owner.call('POST', `/tasks/${t.task.id}/dependencies/${waits.id}`)
  const invited = uniqueEmail('later')
  await t.owner.call('POST', '/members/invite', { emails: [invited], reportsToMemberId: t.owner.me.memberId })

  // A colleague: no hours of Arjun's anywhere, not even as 0h, and nothing about what it waits for.
  const p = await newPerson(browser)
  await signInUI(p, t.emails.qa, undefined, `/tasks/${t.task.id}`)
  await expect(p.getByRole('heading', { name: 'Offline cart sync' }).first()).toBeVisible()
  await expect(p.getByText('Blocked', { exact: true })).toBeVisible()
  await expect(p.getByText(/Sign the deal|Quiet deal|can't see/)).toHaveCount(0)
  await expect(p.locator('.prop-time')).not.toContainText(/logged|\dh/)
  await p.goto(`/tasks?project=${t.project.id}`)
  await expect(p.getByText('Offline cart sync').first()).toBeVisible()
  await expect(p.getByText(/3h/)).toHaveCount(0)
  await p.context().close()

  // His manager sees them. The owner sees who was invited by address.
  const l = await newPerson(browser)
  await signInUI(l, t.emails.lead, undefined, `/tasks/${t.task.id}`)
  await expect(l.locator('.prop-time')).toContainText('3h logged')
  await l.context().close()
  const o = await newPerson(browser)
  await signInUI(o, t.emails.owner, undefined, '/settings/team?show=invited')
  await expect(o.getByRole('link', { name: invited })).toHaveCount(1)
  await o.context().close()
})
