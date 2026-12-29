import { expect, test } from '@playwright/test'
import { Api, signInUI, sql, uniqueEmail } from './helpers'

/** 12 projects, 12 people and 300 tasks: enough for every list to need its search box and its "Show more". */
async function seedMany() {
  const owner = await Api.signUp(uniqueEmail('many'), 'Ananya Rao', 'Many Things'), email = (await owner.call('GET', '/me')).email
  // The free plan stops at five people, so the product's owner gives this workspace a bigger one.
  await sql(`update "Workspaces" set "GrantedPlan" = 'business' where "Id" = $1`, [owner.me.workspaceId])
  const names = ['Asha', 'Bala', 'Chitra', 'Dev', 'Esha', 'Farhan', 'Gita', 'Hari', 'Isha', 'Jai', 'Kabir']
  const people = await owner.call<{ id: string }[]>('POST', '/members/invite', { emails: names.map(n => uniqueEmail(n.toLowerCase())), role: 'Member', reportsToMemberId: owner.me.memberId })
  const projects: { id: string }[] = []
  for (let i = 1; i <= 12; i++) projects.push(await owner.call('POST', '/projects', { name: `Project ${String(i).padStart(2, '0')} ${i === 12 ? 'Lighthouse' : 'work'}`, memberIds: people.slice(0, 3).map(p => p.id) }))
  // 80 in the first project, 20 in each of the others.
  for (const [i, p] of projects.entries()) for (let from = 1, n = i ? 20 : 80; from <= n; from += 40)
    await owner.call('POST', '/tasks/batch', { projectId: p.id, tasks: Array.from({ length: Math.min(40, n - from + 1) }, (_, k) => ({ title: `Piece ${i + 1}.${from + k}`, assigneeMemberId: people[k % people.length].id })) })
  return { owner, email, people, projects }
}

test('many projects, people and tasks: search in pickers, short lists that go on, and finding things', async ({ page }) => {
  test.setTimeout(120_000)
  const { email, projects } = await seedMany()
  await signInUI(page, email)

  // The list counts everything but starts with the first 50.
  await page.goto('/tasks')
  const todo = page.getByRole('region', { name: 'To do' })
  await expect(todo.getByRole('button', { name: /^To do/ })).toContainText('300')
  await expect(todo.getByRole('listitem')).toHaveCount(50)
  await todo.getByRole('button', { name: 'Show 100 more in To do' }).click()
  await expect(todo.getByRole('listitem')).toHaveCount(150)

  // A project picker with 12 projects can be searched as soon as it opens.
  await page.getByRole('combobox', { name: 'Project', exact: true }).click()
  const box = page.getByRole('textbox', { name: 'Search Project' })
  await expect(box).toBeFocused()
  await box.pressSequentially('light')
  await expect(page.getByRole('option')).toHaveCount(1)
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(new RegExp('project=' + projects[11].id))
  await expect(todo.getByRole('listitem')).toHaveCount(20)

  // What was picked lately comes first next time, and you are first among people.
  await page.getByRole('combobox', { name: 'Project', exact: true }).click()
  await expect(page.getByRole('option').nth(1)).toContainText('Lighthouse')
  await page.keyboard.press('Escape')
  await page.getByRole('combobox', { name: 'Person', exact: true }).click()
  await expect(page.getByRole('textbox', { name: 'Search Person' })).toBeFocused()
  await expect(page.getByRole('option').nth(1)).toContainText('Ananya Rao')
  await page.keyboard.press('Escape')

  // Finding a task in the list keeps the words in the address.
  await page.goto('/tasks')
  await page.getByRole('textbox', { name: 'Find a task' }).fill('piece 12.7')
  await expect(todo.getByRole('listitem')).toHaveCount(1)
  await expect(page).toHaveURL(/q=piece/)

  // Marking it done moves it and its count without asking for the list again.
  const kept = page.waitForResponse(r => r.request().method() === 'PATCH' && r.url().includes('/api/tasks/'))
  await todo.getByRole('checkbox').click()
  await kept
  await expect(page.getByRole('region', { name: 'Done', exact: true }).getByRole('button', { name: /^Done/ })).toContainText('1')

  // The board shows part of a full column too.
  await page.goto('/board')
  const column = page.locator('section[data-status=ToDo]')
  await expect(column.locator('.group-n')).toHaveText('299')
  await expect(column.locator('article')).toHaveCount(30)
  await column.getByRole('button', { name: /^Show 50 more/ }).click()
  await expect(column.locator('article')).toHaveCount(80)

  // The header search leads to the full list.
  await page.getByLabel('Search tasks, projects and people').fill('piece 3')
  await page.getByRole('option', { name: /See all \d+ tasks/ }).click()
  await expect(page).toHaveURL(/\/tasks\?q=piece(\+|%20)3/)
  await expect(page.getByRole('textbox', { name: 'Find a task' })).toHaveValue('piece 3')
})

test('choosing a team for a project: search, and who is in stays first', async ({ page }) => {
  test.setTimeout(120_000)
  const { email, people } = await seedMany()
  await signInUI(page, email)
  await page.goto('/projects/new')
  const dialog = page.getByRole('dialog', { name: 'New project' }), all = dialog.getByRole('checkbox')
  await expect(all).toHaveCount(people.length)
  const last = (await all.last().getAttribute('aria-label'))!
  await dialog.getByLabel('Find a person').fill(last.slice(0, 6))
  await all.first().click()
  await expect(all.first()).toHaveAttribute('aria-checked', 'true')
  await dialog.getByLabel('Find a person').fill('')
  await expect(all).toHaveCount(people.length)
  await expect(all.first()).toHaveAttribute('aria-label', last)
})
