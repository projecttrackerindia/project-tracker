import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { seedTeam, signInUI, signUpUI, uniqueEmail } from './helpers'

/** Our own dropdowns: open by label, then pick the option. */
const choose = async (page: Page, label: string, option: string | RegExp) => {
  await page.getByRole('combobox', { name: label, exact: true }).click()
  await page.getByRole('option', { name: option }).click()
}

test('create a project and a task from the screens, then work the task', async ({ page }) => {
  await signUpUI(page, { name: 'Sneha Kulkarni', email: uniqueEmail('pm'), team: 'Team Work' })
  await page.goto('/projects/new')
  await page.getByLabel('Project name').fill('Website redesign')
  await page.getByLabel('Goal').fill('A new site with a clear pricing page')
  await page.getByLabel('Hours budget').fill('120')
  await page.getByRole('button', { name: 'Create project' }).click()
  await expect(page).toHaveURL(/\/tasks\?project=/)
  await expect(page.getByRole('heading', { name: 'Website redesign' })).toBeVisible()

  await page.getByRole('button', { name: 'Create', exact: true }).click(); await page.getByRole('menuitem', { name: 'Task', exact: true }).click()
  await page.getByLabel('What needs doing?').fill('Pricing page copy')
  await page.getByLabel('Estimate (hours)').fill('4')
  await page.getByRole('dialog').getByRole('combobox', { name: 'Priority' }).click(); await page.getByRole('option', { name: 'High' }).click()
  await page.getByRole('button', { name: 'Create task' }).click()
  await page.getByRole('link', { name: /Pricing page copy/ }).click()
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
  await choose(page, 'Status', 'In review')
  await expect(page.getByText(/In review ·/)).toBeVisible()

  // edit
  await page.getByRole('button', { name: 'Edit', exact: true }).click()
  await page.getByLabel('Title').fill('Pricing page copy v2')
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
  await page.getByRole('button', { name: 'Only mine' }).click()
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
  await choose(page, 'Status', 'In progress')
  await expect(page.locator('.toast')).toContainText(/Finish “Design the API” first/)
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

  // ready for the next one straight away
  await expect(page.getByLabel('Quick add a task')).toBeFocused()

  await page.getByRole('link', { name: /Write release notes/ }).click()
  await choose(page, 'Assignee', /\(you\)/)
  await expect(page.getByRole('combobox', { name: 'Assignee' })).toContainText('Karan Mehta')
  await page.getByLabel('Due date', { exact: true }).fill('2030-01-15')
  await page.getByLabel('Due date', { exact: true }).press('Enter')
  await expect(page.getByText('Saved', { exact: true })).toBeVisible()
  await expect(page.getByText(/due 15 Jan/)).toBeVisible()

  await page.getByRole('link', { name: 'Mobile app' }).first().click()
  await page.getByRole('button', { name: 'More for this project' }).click()
  await page.getByRole('menuitem', { name: 'Edit project' }).click()
  await page.getByLabel('Project name').fill('Mobile app v2')
  await page.getByLabel('Hours budget').fill('')
  await page.getByRole('dialog').getByRole('button', { name: 'Save' }).click()
  await expect(page.getByRole('heading', { name: 'Mobile app v2' })).toBeVisible()
  await expect(page.getByLabel('Project summary').getByText(/of \d+h/)).toHaveCount(0)

  await page.getByRole('button', { name: 'More for this project' }).click()
  await page.getByRole('menuitem', { name: 'Archive' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Archive' }).click()
  await expect(page).toHaveURL(/\/projects$/)
  await page.getByRole('radio', { name: 'Archived' }).click()
  await page.getByRole('button', { name: 'Restore' }).click()
  await expect(page.getByRole('status')).toHaveText('Mobile app v2 is back.')
  await page.getByRole('radio', { name: 'All' }).click()
  await expect(page.getByRole('link', { name: 'Mobile app v2' })).toBeVisible()
})

test('change a task from the list, and keep filters between list and board', async ({ page }) => {
  const t = await seedTeam('inline')
  await signInUI(page, t.emails.lead)
  await page.goto('/tasks')
  await choose(page, 'Status of Offline cart sync', 'In review')
  await expect(page.getByRole('region', { name: 'In review' }).getByText('Offline cart sync')).toBeVisible()
  await choose(page, 'Assignee of Offline cart sync', /Meera Iyer/)
  await page.getByRole('button', { name: /Due date of Offline cart sync/ }).click()
  await page.getByRole('button', { name: 'Tomorrow' }).click()
  await expect(page.getByRole('button', { name: 'Due date of Offline cart sync: Due tomorrow' })).toBeVisible()
  await expect.poll(async () => { const x = (await t.lead.call('GET', `/tasks/${t.task.id}`)).task; return [x.status, x.assigneeMemberId, !!x.dueDate] }).toEqual(['InReview', t.qa.me.memberId, true])

  await choose(page, 'Person', /Arjun Singh/)
  await expect(page.getByText('No tasks match')).toBeVisible()
  await page.getByRole('navigation', { name: 'Views' }).getByRole('link', { name: 'Board' }).click()
  await expect(page).toHaveURL(/\/board\?assignee=/)
  await page.getByRole('button', { name: 'Clear filters' }).click()
  await expect(page.locator('.task-card')).toHaveCount(1)

  await page.getByRole('button', { name: 'Add a task to In progress' }).click()
  await page.getByLabel('What needs doing?').fill('Check the logs')
  await page.getByRole('button', { name: 'Create task' }).click()
  await expect(page.getByRole('region', { name: 'In progress' }).getByText('Check the logs')).toBeVisible()
  await page.getByRole('button', { name: 'Move Check the logs' }).click()
  await page.getByRole('menuitem', { name: 'Done' }).click()
  await expect(page.getByRole('region', { name: 'Done' }).getByText('Check the logs')).toBeVisible()
})

test('board: a card lands where it is dropped, Esc puts it back, and the order is kept', async ({ page }) => {
  const t = await seedTeam('order')
  // Two cards that share one place, as an import can leave them.
  for (const title of ['Second', 'Third']) await t.lead.call('POST', '/tasks', { projectId: t.project.id, title, sortOrder: 5 })
  await t.lead.call('POST', '/tasks', { projectId: t.project.id, title: 'Mover', status: 'InReview' })
  await signInUI(page, t.emails.lead)
  await page.goto(`/board?project=${t.project.id}`)
  const todo = page.getByRole('region', { name: 'To do' }), mover = page.locator('.task-card', { hasText: 'Mover' })
  const names = async () => todo.locator('.card-title').allTextContents()
  await expect(mover).toBeVisible()
  const before = await names()
  const hold = async () => {
    const a = (await mover.boundingBox())!, b = (await todo.locator('.task-card').nth(2).boundingBox())!
    await page.mouse.move(a.x + 60, a.y + 20); await page.mouse.down(); await page.mouse.move(a.x + 80, a.y + 30); await page.mouse.move(b.x + 80, b.y + 6, { steps: 8 })
    await expect(todo.locator('.landing')).toBeVisible()
  }
  await hold(); await page.keyboard.press('Escape'); await page.mouse.up()
  await expect(page.getByRole('region', { name: 'In review' }).getByText('Mover')).toBeVisible()
  await hold(); await page.mouse.up()
  const want = [before[0], before[1], 'Mover', before[2]]
  await expect.poll(names).toEqual(want)
  await page.waitForLoadState('networkidle'); await page.reload()
  await expect(mover).toBeVisible(); expect(await names()).toEqual(want)
})

test('import tasks from a CSV file, from the project menu', async ({ page }) => {
  const t = await seedTeam('import')
  await signInUI(page, t.emails.lead)
  await page.goto('/projects')
  await page.getByRole('button', { name: 'More for Mobile app' }).click()
  await page.getByRole('menuitem', { name: 'Import tasks' }).click()
  await page.getByLabel('CSV file').setInputFiles({ name: 'tasks.csv', mimeType: 'text/csv', buffer: Buffer.from('Title,Assignee email,Due date\nPrint posters,,31/12/2030\nBook the hall,nobody@else.test,\n') })
  await page.getByRole('button', { name: 'Import 2 tasks' }).click()
  await expect(page.getByText('2 tasks added.')).toBeVisible()
  await expect(page.getByText(/no one in the team has the email nobody@else.test/)).toBeVisible()
  await page.getByRole('button', { name: 'Done' }).click()
  await page.getByRole('link', { name: 'Mobile app' }).click()
  await expect(page.getByText('Print posters')).toBeVisible()
})
