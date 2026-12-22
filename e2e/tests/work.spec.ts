import { expect, test } from '@playwright/test'
import { seedTeam, signInUI, signUpUI, uniqueEmail } from './helpers'

test('create a project and a task from the screens, then work the task', async ({ page }) => {
  await signUpUI(page, { name: 'Sneha Kulkarni', email: uniqueEmail('pm'), team: 'Team Work' })
  await page.goto('/projects/new')
  await page.getByLabel('Project name').fill('Website redesign')
  await page.getByLabel('Goal').fill('A new site with a clear pricing page')
  await page.getByLabel('Hours budget').fill('120')
  await page.getByRole('button', { name: 'Create project' }).click()
  await expect(page).toHaveURL(/\/tasks\?project=/)
  await expect(page.getByRole('heading', { name: 'Website redesign' })).toBeVisible()

  await page.getByRole('link', { name: 'New task' }).first().click()
  await page.getByLabel('What needs doing?').fill('Pricing page copy')
  await page.getByLabel('Estimate (hours)').fill('4')
  await page.getByLabel('Priority').selectOption('High')
  await page.getByRole('button', { name: 'Create task' }).click()
  await expect(page.getByRole('heading', { name: 'Pricing page copy' })).toBeVisible()

  // checklist
  await page.getByLabel('Add a checklist step').fill('Write the headline')
  await page.getByRole('button', { name: 'Add', exact: true }).first().click()
  await expect(page.getByText('Write the headline')).toBeVisible()
  await page.getByRole('checkbox').first().check()
  await expect(page.getByRole('heading', { name: /Checklist 1\/1/ })).toBeVisible()

  // comment
  await page.getByLabel('Write a comment').fill('First draft is in the doc')
  await page.getByRole('button', { name: 'Send' }).click()
  await expect(page.getByText('First draft is in the doc')).toBeVisible()

  // status
  await page.getByRole('button', { name: 'In review' }).click()
  await expect(page.getByText(/In review ·/)).toBeVisible()

  // edit
  await page.getByRole('button', { name: 'Edit' }).click()
  await page.getByLabel('What needs doing?').fill('Pricing page copy v2')
  await page.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByRole('heading', { name: 'Pricing page copy v2' })).toBeVisible()
})

test('task list filters, search and the board', async ({ page }) => {
  const t = await seedTeam('filters')
  await t.lead.call('POST', '/tasks', { projectId: t.project.id, title: 'Push notification settings', assigneeMemberId: t.qa.me.memberId })
  await signInUI(page, t.emails.dev)

  await page.goto('/tasks')
  await expect(page.getByText('Offline cart sync')).toBeVisible()
  await expect(page.getByText('Push notification settings')).toBeVisible()
  await page.getByRole('button', { name: 'Only my tasks' }).click()
  await expect(page.getByText('Push notification settings')).toBeHidden()
  await expect(page.getByText('Offline cart sync')).toBeVisible()

  // search from the top bar
  await page.getByLabel('Search tasks, projects and people').fill('push')
  await page.getByRole('option', { name: /Push notification settings/ }).click()
  await expect(page.getByRole('heading', { name: 'Push notification settings' })).toBeVisible()

  // board: drag a card to In progress
  await page.goto(`/board?project=${t.project.id}`)
  const card = page.locator('.task-card', { hasText: 'Offline cart sync' })
  await card.dragTo(page.getByRole('region', { name: 'In progress' }))
  await expect(page.getByRole('region', { name: 'In progress' }).getByText('Offline cart sync')).toBeVisible()
  await page.reload()
  await expect(page.getByRole('region', { name: 'In progress' }).getByText('Offline cart sync')).toBeVisible()
})

test('a task waiting on another cannot start until that one is done', async ({ page }) => {
  const t = await seedTeam('deps')
  const first = await t.lead.call('POST', '/tasks', { projectId: t.project.id, title: 'Design the API', assigneeMemberId: t.dev.me.memberId })
  await t.lead.call('POST', `/tasks/${t.task.id}/dependencies/${first.id}`)
  await signInUI(page, t.emails.dev)
  await page.goto(`/tasks/${t.task.id}`)
  await expect(page.getByText('Needs first')).toBeVisible()
  await page.getByRole('button', { name: 'In progress' }).click()
  await expect(page.getByRole('status')).toContainText(/Finish “Design the API” first/)
})

test('sample project gives a new workspace something to explore', async ({ page }) => {
  await signUpUI(page, { name: 'Sample User', email: uniqueEmail('sample'), team: 'Team Sample' })
  await page.getByRole('button', { name: 'Open a sample' }).click()
  await expect(page).toHaveURL(/\/board\?project=/)
  await expect(page.locator('.task-card')).toHaveCount(6)
})

test('quick add, assign to me, due date, then edit and archive the project', async ({ page }) => {
  const t = await seedTeam('quick')
  await signInUI(page, t.emails.lead)
  await page.goto(`/tasks?project=${t.project.id}`)
  await page.getByLabel('Quick add a task').fill('Write release notes')
  await page.getByLabel('Quick add a task').press('Enter')
  await expect(page.getByRole('link', { name: /Write release notes/ })).toBeVisible()

  await page.getByRole('link', { name: /Write release notes/ }).click()
  await page.getByRole('button', { name: 'Assign to me' }).click()
  await expect(page.getByLabel('Assignee')).toHaveValue(t.lead.me.memberId)
  await page.getByLabel('Due date').fill('2030-01-15')
  await expect(page.getByRole('status')).toHaveText('Due date saved.')

  await page.goto(`/tasks?project=${t.project.id}`)
  await page.getByRole('button', { name: 'Edit project' }).click()
  await page.getByLabel('Project name').fill('Mobile app v2')
  await page.getByRole('dialog').getByRole('button', { name: 'Save' }).click()
  await expect(page.getByRole('heading', { name: 'Mobile app v2' })).toBeVisible()

  page.once('dialog', d => d.accept())
  await page.getByRole('button', { name: 'Edit project' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Archive' }).click()
  await expect(page).toHaveURL(/\/tasks$/)
  await page.getByRole('button', { name: 'Archived' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Restore' }).click()
  await expect(page.getByRole('status')).toHaveText('Mobile app v2 is back.')
  await page.keyboard.press('Escape')
})
