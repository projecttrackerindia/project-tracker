import { expect, test, type Page } from '@playwright/test'
import { mondayOf, newPerson, seedTeam, signInUI, today } from './helpers'

const nice = (d = today()) => { const x = new Date(d + 'T00:00:00'); return `${x.toLocaleDateString('en-US', { weekday: 'long' })}, ${x.getDate()} ${x.toLocaleDateString('en-US', { month: 'short' })}` }
const cell = (page: Page, task: string, day = today()) => page.getByRole('textbox', { name: `${task}, ${nice(day)}` })
const saved = async (page: Page, what: () => Promise<void>) => { const done = page.waitForResponse(r => /\/api\/time(\/[0-9a-f-]{36})?$/.test(r.url()) && r.request().method() !== 'GET'); await what(); expect((await done).ok()).toBe(true) }
const send = async (page: Page) => { await page.getByRole('button', { name: 'Send for approval' }).click(); await page.getByRole('dialog').getByRole('button', { name: 'Send now' }).click() }

test('timer, typed hours, timesheet sent, sent back, fixed and approved', async ({ page, browser }) => {
  const t = await seedTeam('time')
  await signInUI(page, t.emails.dev)

  // timer from My work, stopped on the Time page
  await page.goto('/my-work')
  await page.getByRole('button', { name: 'Start timer on Offline cart sync' }).click()
  await expect(page.getByRole('region', { name: 'Running timer' })).toContainText('Offline cart sync')
  await page.goto('/time')
  await expect(page.getByText('Timer running on Offline cart sync.')).toBeVisible()
  await page.getByRole('button', { name: /Stop timer/ }).click()
  await expect(page.getByRole('button', { name: /Stop timer/ })).toBeHidden()

  // hours typed straight into the week; the started task is already a row
  await saved(page, async () => { await cell(page, 'Offline cart sync').fill('1:30'); await cell(page, 'Offline cart sync').press('Enter') })
  await expect(cell(page, 'Offline cart sync')).toHaveValue('1.5')
  await expect(page.getByRole('heading', { level: 1, name: /1\.5h of/ })).toBeVisible()

  await send(page)
  await expect(page.getByText('Waiting for approval')).toBeVisible()
  await expect(page.getByText('This week is locked while it is reviewed.')).toBeVisible()
  await expect(cell(page, 'Offline cart sync')).toHaveCount(0)

  // the manager opens the link from the email and sends it back with a note
  const lead = await newPerson(browser)
  await signInUI(lead, t.emails.lead)
  const link = (await t.lead.call<{ items: { kind: string; link: string }[] }>('GET', '/notifications')).items.find(n => n.kind === 'approve-timesheet')!.link
  await lead.goto(link)
  await expect(lead.getByRole('heading', { name: /1 timesheet to approve/ })).toBeVisible()
  await expect(lead.getByRole('button', { name: 'Send back' })).toBeDisabled()
  await lead.getByLabel('Note').fill('Please add notes to the 2h entry')
  await lead.getByRole('button', { name: 'Send back' }).click()
  await expect(lead.getByText("You're all caught up")).toBeVisible()

  // the person sees the note, sends again, the manager approves
  await page.reload()
  await expect(page.getByText('Sent back')).toBeVisible()
  await expect(page.getByText(/Please add notes/)).toBeVisible()
  await send(page)
  await expect(page.getByText('Waiting for approval')).toBeVisible()
  await lead.goto('/time?tab=approve')
  await lead.getByRole('button', { name: 'Approve', exact: true }).click()
  await expect(lead.getByText("You're all caught up")).toBeVisible()
  await page.reload()
  await expect(page.getByText('Approved').first()).toBeVisible()
})

test('hours in the week can be raised, lowered and cleared, and notes are kept', async ({ page }) => {
  const t = await seedTeam('cells')
  await t.dev.call('POST', '/time', { taskId: t.task.id, date: today(), hours: 3, note: 'Sync queue' })
  const logged = async () => (await t.dev.call<{ timeLog: { hours: number; note: string }[] }>('GET', `/tasks/${t.task.id}`)).timeLog
  await signInUI(page, t.emails.dev)
  await page.goto('/time')
  const c = cell(page, 'Offline cart sync')
  await expect(c).toHaveValue('3')

  await saved(page, async () => { await c.fill('4.25'); await c.press('Enter') })
  await expect.poll(async () => (await logged()).reduce((a, e) => a + e.hours, 0)).toBe(4.25)

  await c.fill('2'); await c.press('Enter')
  await expect.poll(async () => (await logged()).map(e => [e.hours, e.note])).toEqual([[2, 'Sync queue']])
  await expect(c).toHaveValue('2')

  await c.fill('lots'); await c.press('Enter')
  await expect(page.getByText('Type hours like 2, 1.5 or 1:30.')).toBeVisible()
  await expect(c).toHaveValue('2')
  await c.fill('7'); await c.press('Escape')
  await expect(c).toHaveValue('2')

  await c.fill(''); await c.press('Enter')
  await expect.poll(async () => (await logged()).length).toBe(0)
  await expect(c).toBeVisible() // the emptied row stays

  // another task becomes a row, and other weeks are one click away
  await t.lead.call('POST', '/tasks', { projectId: t.project.id, title: 'Fix login', assigneeMemberId: t.dev.me.memberId })
  await page.reload()
  await page.getByRole('combobox', { name: 'Add a task to the timesheet' }).click()
  await page.getByRole('option', { name: /Fix login/ }).click()
  await saved(page, async () => { await cell(page, 'Fix login', mondayOf()).fill('2'); await cell(page, 'Fix login', mondayOf()).press('Enter') })
  await page.getByRole('button', { name: 'Previous week' }).click()
  await expect(page).toHaveURL(/week=/)
  await expect(page.getByText('No rows yet.')).toBeVisible()
  await page.getByRole('button', { name: /Choose a week/ }).click()
  await page.getByRole('button', { name: 'This week', exact: true }).click()
  await expect(cell(page, 'Fix login', mondayOf())).toHaveValue('2')
})

test('team hours, one person and CSV export for a lead', async ({ page }) => {
  const t = await seedTeam('team')
  await t.dev.call('POST', '/time', { taskId: t.task.id, date: today(), hours: 3 })
  await signInUI(page, t.emails.lead)
  await page.goto('/time?tab=team')
  await page.getByRole('button', { name: 'Arjun Singh' }).click()
  await expect(page.getByRole('dialog')).toContainText('Offline cart sync')
  await page.keyboard.press('Escape')
  await page.getByRole('button', { name: 'Export' }).click()
  await page.getByRole('button', { name: 'Last month' }).click()
  await page.getByRole('button', { name: 'This month' }).click()
  await expect(page.getByLabel('From')).toHaveValue(new RegExp('^1 '))
  const [download] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: /Download CSV/ }).click()])
  expect(download.suggestedFilename()).toMatch(/^hours-.*\.csv$/)

  await page.goto('/report')
  await page.getByRole('button', { name: 'Person' }).click()
  await expect(page.getByRole('rowheader').first()).toContainText('Ananya Rao').catch(() => expect(page.getByRole('rowheader').first()).toContainText('Arjun Singh'))
  await page.getByRole('link', { name: 'Arjun Singh' }).click()
  await expect(page).toHaveURL(new RegExp(`assignee=${t.dev.me.memberId}`))
})

test('my work: tick a task, undo it, and change its date', async ({ page }) => {
  const t = await seedTeam('mine')
  await signInUI(page, t.emails.dev)
  await page.goto('/my-work')
  const tick = page.getByRole('checkbox', { name: 'Done: Offline cart sync' })
  await tick.click()
  await expect(tick).toBeChecked()
  await expect(page.getByRole('status').filter({ hasText: 'Task done.' })).toBeVisible()
  await tick.click()
  await expect(tick).not.toBeChecked()
  await expect(page.getByRole('status').filter({ hasText: 'open again' })).toBeVisible()
  await page.getByRole('button', { name: /Change the due date of Offline cart sync/ }).click()
  await page.getByRole('button', { name: 'Today', exact: true }).click()
  await expect(page.getByRole('heading', { name: /^Today/ })).toBeVisible()
  await expect(page.getByRole('button', { name: /^Due today\. Change/ })).toBeVisible()
})

test('notifications: filter, mark one read, and the filter is in the address', async ({ page }) => {
  const t = await seedTeam('notes')
  await signInUI(page, t.emails.dev)
  await page.goto('/notifications')
  await page.getByRole('radio', { name: 'Tasks' }).click()
  await expect(page).toHaveURL(/show=tasks/)
  await page.getByRole('button', { name: /Mark as read: You have a new task/ }).click()
  await expect(page.getByRole('heading', { name: '1 new' })).toBeVisible() // being added to the project
  await page.getByRole('button', { name: /Mark as read: .* added you to/ }).click()
  await expect(page.getByRole('heading', { name: 'All caught up' })).toBeVisible()
  await page.getByRole('radio', { name: 'Unread' }).click()
  await expect(page.getByText("You've read everything.")).toBeVisible()
})

test('a mistaken time entry can be removed until the week is sent', async ({ page }) => {
  const t = await seedTeam('remove')
  await t.dev.call('POST', '/time', { taskId: t.task.id, date: today(), hours: 5, note: 'oops' })
  await signInUI(page, t.emails.dev)
  await page.goto(`/tasks/${t.task.id}`)
  await page.getByRole('button', { name: /Remove 5h/ }).click()
  await page.getByRole('dialog').getByRole('button', { name: /Remove/ }).click()
  await expect(page.getByRole('status').filter({ hasText: 'Time removed.' })).toBeVisible()
})
