import { expect, test, type Page } from '@playwright/test'
import { seedTeam, signInUI, uniqueEmail } from './helpers'

/* Own statuses, Urgent, phases and templates. */
void uniqueEmail
const shot = async (page: Page, name: string) => { if (process.env.LOOK) { await page.waitForTimeout(600); await page.screenshot({ path: `/tmp/look/${name}.png` }) } }
const wide = async (page: Page) => expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(0)
const day = (n: number) => new Date(Date.now() + 19800000 + n * 86400000).toISOString().slice(0, 10)
const phone = { width: 390, height: 844 }, desk = { width: 1280, height: 800 }

test('own statuses: named, added, used on the board and taken away', async ({ page }) => {
  const t = await seedTeam('status'), me = t.owner.me
  const p = await t.owner.call('POST', '/projects', { name: 'Payments API', memberIds: [] })
  for (const [title, status] of [['Refund API', 'ToDo'], ['Payment webhook', 'InProgress'], ['Error codes', 'InReview']]) await t.owner.call('POST', '/tasks', { projectId: p.id, title, status, assigneeMemberId: me.memberId, dueDate: day(-2) })
  await signInUI(page, t.emails.owner, undefined, '/settings/statuses')
  const todo = page.getByRole('region', { name: 'To do', exact: true }), review = page.getByRole('region', { name: 'In review', exact: true })
  await todo.getByRole('textbox', { name: 'Name of To do' }).fill('Backlog'); await page.keyboard.press('Enter')
  await expect(page.locator('.st-board')).toContainText('Backlog'); await expect(page.locator('.toast')).toContainText('Saved.')
  await review.getByRole('button', { name: 'Add a status' }).click()
  await expect(review.getByRole('textbox', { name: 'Name of New status' })).toBeFocused()
  await page.keyboard.type('UAT'); await page.keyboard.press('Enter')
  await expect(page.locator('.st-board')).toContainText('UAT')
  await review.getByRole('button', { name: 'Colour of UAT' }).click(); await page.getByRole('button', { name: 'Pink' }).click()
  await expect(page.getByText('6 of 8 board columns used')).toBeVisible()
  await expect(todo.getByRole('button', { name: 'Remove Backlog' })).toBeDisabled()
  await shot(page, 'st-d'); await page.setViewportSize(phone); await wide(page); await shot(page, 'st-p'); await page.setViewportSize(desk)

  // The list and the board speak the same words at once. With six columns the first and the last start folded.
  await page.goto(`/board?project=${p.id}`)
  const uat = page.getByRole('region', { name: 'UAT' }), codes = page.locator('.task-card', { hasText: 'Error codes' })
  await expect(page.getByRole('button', { name: 'Open Backlog, 1' })).toBeVisible()
  await codes.dragTo(uat); await expect(uat.getByText('Error codes')).toBeVisible()
  await page.getByRole('button', { name: 'Move Payment webhook' }).click(); await page.getByRole('menuitem', { name: 'Waiting' }).click()
  await expect(page.getByRole('region', { name: 'Waiting' })).toContainText('Paused')
  await page.getByRole('button', { name: 'Open Backlog, 1' }).click(); await expect(page.locator('.task-card', { hasText: 'Refund API' })).toBeVisible()
  await shot(page, 'board-d')
  await page.reload(); await expect(uat.getByText('Error codes')).toBeVisible(); await expect(page.locator('.task-card', { hasText: 'Refund API' })).toBeVisible()
  await page.setViewportSize(phone); await wide(page); await shot(page, 'board-p'); await page.setViewportSize(desk)
  await page.locator('.task-card', { hasText: 'Error codes' }).getByRole('link').click()
  await expect(page.getByText(/· UAT ·/)).toBeVisible(); await page.locator('.panel, section').filter({ has: page.getByRole('heading', { name: 'History' }) }).last().getByRole('button', { name: 'Show' }).click(); await expect(page.locator('.hist')).toContainText('from In review to UAT')

  // Taking it away asks where its task goes.
  await page.goto('/settings/statuses')
  await review.getByRole('button', { name: 'Remove UAT' }).click()
  await shot(page, 'st-remove')
  await page.getByRole('dialog').getByRole('button', { name: 'Move and remove' }).click()
  await expect(page.locator('.toast')).toContainText('its tasks are in In review'); await expect(review.getByRole('listitem')).toHaveCount(1)
  await page.getByRole('radio', { name: 'P1 to P4' }).click(); await expect(page.getByRole('textbox', { name: 'Name for Urgent' })).toHaveValue('P1')
  await page.goto(`/tasks?project=${p.id}`)
  await page.getByRole('link', { name: /Error codes/ }).click()
  await page.getByRole('combobox', { name: 'Priority' }).click(); await page.getByRole('option', { name: 'P1' }).click(); await expect(page.locator('.saved')).toContainText('Saved')
  await page.goto(`/tasks?project=${p.id}`); await expect(page.locator('.tl-row', { hasText: 'Error codes' }).locator('.pill.urgent')).toHaveText('P1')
  await shot(page, 'list-d')
})

test('phases: a plan over time, tasks in them, and the next project from it', async ({ page }) => {
  const t = await seedTeam('phase'), me = t.owner.me
  const p = await t.owner.call('POST', '/projects', { name: 'Payments API', goal: 'Take payments from partner apps', memberIds: [], startDate: day(-25), endDate: day(21) })
  await signInUI(page, t.emails.owner, undefined, `/plan?project=${p.id}`)
  await expect(page.getByRole('heading', { name: 'No phases yet' })).toBeVisible(); await shot(page, 'plan-none')
  await page.getByRole('button', { name: 'Add phases' }).click()
  await expect(page.getByRole('textbox', { name: 'Name of phase 1' })).toHaveValue('Requirements'); await shot(page, 'phases-d')
  await page.setViewportSize(phone); await wide(page); await shot(page, 'phases-p'); await page.setViewportSize(desk)
  await page.getByRole('button', { name: 'Remove Go live' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Save' }).click(); await expect(page.locator('.plan-line')).toHaveCount(5)

  const dates = [[-25, -22], [-22, -15], [-17, 7], [-4, 12], [13, 18]], names = ['Requirements', 'Design', 'Development', 'Testing', 'UAT']
  const { phases } = await t.owner.call('PUT', `/projects/${p.id}/phases`, { phases: [...names.map((name, i) => ({ name, startDate: day(dates[i][0]), endDate: day(dates[i][1]), finished: i === 0 })), { name: 'Security check', startDate: day(-12), endDate: day(-2) }] })
  const add = (title: string, phase: number, more = {}) => t.owner.call('POST', '/tasks', { projectId: p.id, title, phaseId: phases[phase].id, assigneeMemberId: me.memberId, ...more })
  await add('Screens', 1, { status: 'Done' }); await add('Payment status webhook', 2, { status: 'InProgress', priority: 'Urgent', dueDate: day(0) }); await add('Refund API', 2, { priority: 'High', dueDate: day(4) }); await add('Database tables', 2, { status: 'Done' }); await add('Bank test account', 5, { status: 'Waiting', dueDate: day(-3) })
  await page.reload()
  await expect(page.getByRole('heading', { name: /^Now in Development/ })).toBeVisible(); await expect(page.locator('.plan-say')).toContainText('Security check is 2 days late.')
  const tasks = page.getByRole('region', { name: 'Tasks in Development' })
  await expect(tasks.getByRole('listitem')).toHaveCount(3); await shot(page, 'plan-d')
  await page.getByRole('button', { name: /^Security check/ }).click(); await expect(page.getByRole('region', { name: 'Tasks in Security check' })).toContainText('Bank test account')
  await page.setViewportSize(phone); await wide(page); await shot(page, 'plan-p'); await page.setViewportSize(desk)

  // The board by phase: moving a card changes the phase and nothing else.
  await page.goto(`/board?project=${p.id}`); await page.getByRole('radio', { name: 'Phase' }).click()
  await page.locator('.task-card', { hasText: 'Refund API' }).dragTo(page.getByRole('region', { name: 'Testing' }))
  await expect(page.getByRole('region', { name: 'Testing' }).getByText('Refund API')).toBeVisible(); await shot(page, 'board-phase'); await page.setViewportSize(phone); await wide(page); await expect(page.getByRole('radio', { name: 'Phase' })).toBeVisible(); await shot(page, 'phase-p'); await page.setViewportSize(desk)
  await expect.poll(async () => (await t.owner.call('GET', `/projects/${p.id}/phases`)).phases[3].total).toBe(1)
  await page.goto(`/tasks?project=${p.id}&by=phase`); await expect(page.getByRole('region', { name: 'Testing' })).toContainText('Refund API')

  // Kept as a template, and used.
  await page.goto(`/plan?project=${p.id}`); await page.getByRole('button', { name: 'Save as a template' }).click()
  await page.getByRole('textbox', { name: 'Template name' }).fill('API project'); await shot(page, 'template'); await page.getByRole('button', { name: 'Save template' }).click()
  await expect(page.locator('.toast')).toContainText('Template saved')
  await page.goto('/projects/new')
  await page.getByRole('combobox', { name: 'Start from' }).click(); await page.getByRole('option', { name: /API project/ }).click()
  await expect(page.getByRole('dialog')).toContainText('6 phases, 5 tasks'); await page.getByRole('textbox', { name: 'Project name' }).fill('Refunds API'); await shot(page, 'new-project')
  await page.getByRole('button', { name: 'Create project' }).click()
  await expect(page).toHaveURL(/\/plan\?project=/); await expect(page.locator('.plan-line')).toHaveCount(6); await expect(page.locator('.plan-say')).toContainText('0 of 5 tasks done')
})
