import { expect, test } from '@playwright/test'
import { newPerson, seedTeam, signInUI } from './helpers'

test('timer, typed hours, timesheet sent, sent back, fixed and approved', async ({ page, browser }) => {
  const t = await seedTeam('time')
  await signInUI(page, t.emails.dev)

  // timer on the task
  await page.goto(`/tasks/${t.task.id}`)
  await page.getByRole('button', { name: 'Start timer' }).click()
  await expect(page.getByRole('button', { name: /Stop timer/ })).toBeVisible()
  await page.goto('/time')
  await expect(page.getByText(/Timer running/)).toBeVisible()
  await page.getByRole('button', { name: /Stop/ }).first().click()
  await expect(page.getByText(/Timer running/)).toBeHidden()

  // typed hours
  await page.getByRole('button', { name: 'Log time' }).click()
  const opt = await page.getByLabel('Task', { exact: true }).locator('option', { hasText: 'Offline cart sync' }).getAttribute('value')
  await page.getByLabel('Task', { exact: true }).selectOption(opt!)
  await page.getByRole('button', { name: '2h', exact: true }).click()
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByRole('table')).toContainText('Offline cart sync')

  // send timesheet
  await page.getByRole('button', { name: 'Send timesheet' }).click()
  await expect(page.getByText('Waiting for approval')).toBeVisible()
  await expect(page.getByText('This week is locked while it is reviewed.')).toBeVisible()

  // manager sends it back with a note
  const lead = await newPerson(browser)
  await signInUI(lead, t.emails.lead)
  await lead.goto('/time/review')
  await expect(lead.getByRole('heading', { name: /1 timesheet to approve/ })).toBeVisible()
  await expect(lead.getByRole('button', { name: 'Send back' })).toBeDisabled()
  await lead.getByLabel('Note').fill('Please add notes to the 2h entry')
  await lead.getByRole('button', { name: 'Send back' }).click()
  await expect(lead.getByText("You're all caught up")).toBeVisible()

  // person sees the note, sends again, manager approves
  await page.reload()
  await expect(page.getByText('Sent back')).toBeVisible()
  await expect(page.getByText(/Please add notes/)).toBeVisible()
  await page.getByRole('button', { name: 'Send timesheet' }).click()
  await lead.goto('/time/review')
  await lead.getByRole('button', { name: 'Approve' }).click()
  await page.reload()
  await expect(page.getByText('Approved').first()).toBeVisible()
})

test('team hours and CSV export for a lead', async ({ page }) => {
  const t = await seedTeam('team')
  await t.dev.call('POST', '/time', { taskId: t.task.id, date: new Date().toISOString().slice(0, 10), hours: 3 })
  await signInUI(page, t.emails.lead)
  await page.goto('/time?tab=team')
  await expect(page.getByRole('table')).toContainText('Arjun Singh')
  await page.getByRole('button', { name: /Export CSV/ }).click()
  const [download] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: /Download CSV/ }).click()])
  expect(download.suggestedFilename()).toMatch(/^hours-.*\.csv$/)
})

test('a mistaken time entry can be removed until the week is sent', async ({ page }) => {
  const t = await seedTeam('remove')
  await t.dev.call('POST', '/time', { taskId: t.task.id, date: new Date().toISOString().slice(0, 10), hours: 5, note: 'oops' })
  await signInUI(page, t.emails.dev)
  await page.goto(`/tasks/${t.task.id}`)
  page.once('dialog', d => d.accept())
  await page.getByRole('button', { name: /Remove 5h/ }).click()
  await expect(page.getByRole('status')).toHaveText('Time removed.')
  await expect(page.getByText('No time yet.')).toBeVisible()
})
