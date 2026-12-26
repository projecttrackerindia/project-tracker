import { expect, test, type Page } from '@playwright/test'
import { seedTeam, signInUI } from './helpers'

/* Sub-tasks, repeats, labels, history, undo, comments, choosing many, moving and downloading. */
const choose = async (page: Page, label: string, option: string | RegExp) => { await page.getByRole('combobox', { name: label, exact: true }).click(); await page.getByRole('option', { name: option }).click() }
const more = async (page: Page, item: string | RegExp) => { await page.getByRole('button', { name: 'More for this task' }).click(); await page.getByRole('menuitem', { name: item }).click() }

test('sub-tasks, labels, a fixed comment, and what happened', async ({ page }) => {
  const t = await seedTeam('parts')
  await t.lead.call('POST', `/tasks/${t.task.id}/checklist`, { text: 'Test on slow networks' })
  await signInUI(page, t.emails.lead)
  await page.goto(`/tasks/${t.task.id}`)
  await page.getByRole('button', { name: 'Make “Test on slow networks” a sub-task' }).click()
  await page.getByLabel('Add a sub-task').fill('Write the sync rules'); await page.getByLabel('Add a sub-task').press('Enter')
  await expect(page.getByRole('heading', { name: 'Sub-tasks 0/2' })).toBeVisible()
  await choose(page, 'Assignee of Write the sync rules', /Meera/)
  await page.getByRole('checkbox', { name: 'Mark Test on slow networks done' }).click()
  await expect(page.getByRole('heading', { name: 'Sub-tasks 1/2' })).toBeVisible()

  await page.getByRole('button', { name: 'Labels', exact: true }).click()
  await page.getByLabel('Find or add a label').fill('Client A'); await page.getByRole('button', { name: 'Add “Client A”' }).click()
  await expect(page.locator('.props .label')).toHaveText('Client A'); await page.keyboard.press('Escape')

  await page.getByLabel('Write a comment').fill('Tpyo'); await page.getByRole('button', { name: 'Send' }).click()
  await page.getByRole('button', { name: 'More for this comment' }).click(); await page.getByRole('menuitem', { name: 'Edit' }).click()
  await page.getByLabel('Change your comment').fill('Typo'); await page.locator('.fix').getByRole('button', { name: 'Save' }).click()
  await expect(page.locator('.said')).toContainText('edited'); await expect(page.locator('.said')).toContainText('Typo')

  // Finishing it with one open asks first.
  await page.getByRole('button', { name: 'Mark done' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click(); await expect(page.getByRole('combobox', { name: 'Status' })).toContainText('To do')
  await page.getByRole('button', { name: 'Mark done' }).click(); await page.getByRole('dialog').getByRole('button', { name: 'Mark done' }).click()
  await expect(page.getByRole('combobox', { name: 'Status' })).toContainText('Done')
  await page.getByRole('region', { name: 'History' }).or(page.locator('.panel', { hasText: 'History' }).last()).getByRole('button', { name: 'Show', exact: true }).click()
  await expect(page.locator('.hist')).toContainText('Karan Mehta moved it from To do to Done'); await expect(page.locator('.hist')).toContainText('added the label Client A')

  await page.getByRole('link', { name: /Write the sync rules/ }).click()
  await expect(page.getByRole('link', { name: 'Offline cart sync' })).toBeVisible()
  await page.goto('/tasks'); await choose(page, 'Label', 'Client A')
  await expect(page.locator('.tl-row')).toHaveCount(1); await expect(page.locator('.tl-row')).toContainText('Offline cart sync')
})

test('a task repeats, is copied, moved, deleted and brought back', async ({ page }) => {
  const t = await seedTeam('again')
  await t.lead.call('POST', '/projects', { name: 'Website refresh' }); await t.lead.call('PATCH', `/tasks/${t.task.id}`, { dueDate: '2030-01-20' })
  await signInUI(page, t.emails.lead)
  await page.goto(`/tasks/${t.task.id}`)
  await page.getByRole('button', { name: 'Repeat', exact: true }).click()
  await page.getByRole('radio', { name: 'Every month' }).click()
  await expect(page.getByRole('dialog')).toContainText('Every month on the 20th.')
  await page.getByRole('dialog').getByRole('button', { name: 'Save' }).click()
  await expect(page.getByRole('button', { name: 'Repeat', exact: true })).toContainText('Every month on the 20th')
  await page.getByRole('radio', { name: 'Low' }).click(); await page.getByRole('dialog').getByRole('button', { name: 'Only this one' }).click()
  await expect(page.getByText('Saved', { exact: true })).toBeVisible()

  await more(page, 'Move to another project'); await choose(page, 'Project', /Website refresh/); await page.getByRole('dialog').getByRole('button', { name: 'Move' }).click()
  await expect(page.locator('.toast')).toContainText('Moved to Website refresh')
  await more(page, 'Duplicate'); await page.locator('.toast').getByRole('link', { name: 'Open the copy' }).click()
  await expect(page.getByRole('heading', { name: 'Offline cart sync (copy)' })).toBeVisible()
  await more(page, 'Delete task'); await expect(page).toHaveURL(/\/tasks\?project=/)
  await page.locator('.toast').getByRole('button', { name: 'Undo' }).click()
  await expect(page.getByRole('link', { name: /\(copy\)/ })).toBeVisible()
  await page.getByRole('link', { name: /\(copy\)/ }).click(); await more(page, 'Delete task'); await expect(page).toHaveURL(/\/tasks\?project=/)
  await page.getByRole('button', { name: 'More for this project' }).click(); await page.getByRole('menuitem', { name: /Deleted tasks/ }).click()
  await page.getByRole('button', { name: /Bring back Offline cart sync/ }).click(); await expect(page.getByText('Nothing here')).toBeVisible()
})

test('choose many: shift, change, undo, and download what is on screen', async ({ page }) => {
  const t = await seedTeam('many')
  for (const title of ['One', 'Two', 'Three', 'Four']) await t.lead.call('POST', '/tasks', { projectId: t.project.id, title })
  const blocked = await t.lead.call('POST', '/tasks', { projectId: t.project.id, title: 'Waits' }); await t.lead.call('POST', `/tasks/${blocked.id}/dependencies/${t.task.id}`)
  await signInUI(page, t.emails.lead)
  await page.goto(`/tasks?project=${t.project.id}`)
  const at = async () => page.locator('.tl-row').evaluateAll(x => x.map(e => { const r = e.getBoundingClientRect(); return [r.y, r.height] }))
  await expect(page.locator('.tl-row')).toHaveCount(6); await expect(page.locator('.tl-row').first()).toBeVisible(); const before = await at()
  await page.locator('.work-bar').getByRole('button', { name: 'Select', exact: true }).click()
  expect(await at()).toEqual(before) // nothing moves
  const bar = page.getByRole('toolbar', { name: 'Change the chosen tasks' })
  await page.locator('.tl-row').nth(1).locator('.pick-box').click(); await page.locator('.tl-row').nth(5).locator('.tl-title').click({ modifiers: ['Shift'] })
  await expect(bar).toContainText('5 chosen')
  await bar.getByRole('button', { name: 'Priority' }).click(); await page.getByRole('menuitem', { name: 'High' }).click()
  await expect(page.locator('.toast')).toContainText('5 tasks changed.')
  await bar.getByRole('button', { name: 'Status' }).click(); await page.getByRole('menuitem', { name: 'In progress' }).click()
  await expect(page.getByRole('dialog', { name: /1 task left as it was/ })).toContainText('Finish “Offline cart sync” first'); await page.getByRole('dialog').getByRole('button', { name: 'Close' }).last().click()
  await expect(page.getByRole('region', { name: 'In progress' }).locator('.tl-row')).toHaveCount(4)
  await bar.getByRole('button', { name: 'More' }).click(); await page.getByRole('menuitem', { name: 'Delete' }).click(); await page.getByRole('dialog').getByRole('button', { name: 'Delete' }).click()
  await expect(page.locator('.tl-row')).toHaveCount(1); await page.locator('.toast').getByRole('button', { name: 'Undo' }).click(); await expect(page.locator('.tl-row')).toHaveCount(6)
  await bar.getByRole('button', { name: 'Stop choosing' }).click(); await expect(bar).toBeHidden()
  await page.getByRole('button', { name: 'More for this project' }).click()
  await page.getByRole('menuitem', { name: 'Download tasks' }).click()
  const [file] = await Promise.all([page.waitForEvent('download'), page.getByRole('dialog').getByRole('button', { name: 'Excel' }).click()])
  expect(file.suggestedFilename()).toMatch(/^tasks-\d{4}-\d\d-\d\d\.xlsx$/)
})
