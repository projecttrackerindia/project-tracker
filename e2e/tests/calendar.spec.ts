import { expect, test, type Page } from '@playwright/test'
import { seedTeam, signInUI } from './helpers'

const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
const now = new Date()
/** A day of next month, so nothing here is late or half off the grid whatever day the tests run. */
const next = (day: number) => iso(new Date(now.getFullYear(), now.getMonth() + 1, day))
const month = new Date(now.getFullYear(), now.getMonth() + 1, 1).toLocaleDateString('en-IN', { month: 'long', year: 'numeric' })
const cell = (page: Page, d: string) => page.locator(`button[data-day="${d}"]`)

async function seed(tag: string) {
  const t = await seedTeam(tag)
  const other = await t.lead.call('POST', '/projects', { name: 'Website', memberIds: [t.qa.me.memberId] })
  const single = await t.lead.call('POST', '/tasks', { projectId: t.project.id, title: 'Write release notes', assigneeMemberId: t.dev.me.memberId, dueDate: next(12) })
  const long = await t.lead.call('POST', '/tasks', { projectId: other.id, title: 'Redesign pricing', assigneeMemberId: t.qa.me.memberId, startDate: next(8), dueDate: next(19) })
  return { ...t, other, single, long }
}
const drag = async (page: Page, from: { x: number; y: number }, to: string) => {
  const b = (await cell(page, to).boundingBox())!
  await page.mouse.move(from.x, from.y); await page.mouse.down()
  await page.mouse.move(from.x + 12, from.y + 8, { steps: 3 }); await page.mouse.move(b.x + b.width / 2, b.y + b.height - 6, { steps: 5 }); await page.mouse.up()
}

test('month, week and agenda show the same work, and moving never changes the height', async ({ page }) => {
  const t = await seed('calviews')
  await signInUI(page, t.emails.lead, undefined, '/calendar')
  await page.getByRole('button', { name: 'Next month' }).click()
  const grid = page.getByRole('group', { name: month })
  await expect(grid.getByRole('button', { name: /^Write release notes/ })).toBeVisible()
  // Twelve days always cross a weekend, so the bar carries on into the next week.
  expect(await grid.getByRole('button', { name: /^Redesign pricing/ }).count()).toBeGreaterThan(1)
  const tall = (await grid.boundingBox())!.height
  await page.getByRole('button', { name: 'Next month' }).click()
  expect((await page.locator('.cal-month').boundingBox())!.height).toBe(tall)

  await page.goto(`/calendar?date=${next(12)}`)
  await page.getByRole('radio', { name: 'Week' }).click()
  await expect(page).toHaveURL(/view=week/)
  await expect(page.getByRole('button', { name: /^Write release notes/ })).toBeVisible()
  await page.keyboard.press('a')
  await expect(page).toHaveURL(/view=agenda/)
  await expect(page.getByRole('button', { name: /Write release notes/ })).toBeVisible()
  await page.keyboard.press('m')
  await expect(page.getByRole('radio', { name: 'Month' })).toBeChecked()
  await page.keyboard.press('t')
  await expect(cell(page, iso(now))).toHaveAttribute('aria-current', 'date')
  // Arrow keys walk through the days.
  await cell(page, iso(now)).focus(); await page.keyboard.press('ArrowRight')
  await expect(cell(page, iso(new Date(now.getFullYear(), now.getMonth(), now.getDate() + 1)))).toBeFocused()
})

test('create a task from a day, then change its status and date in its card', async ({ page }) => {
  const t = await seed('calcreate')
  await signInUI(page, t.emails.lead, undefined, `/calendar?date=${next(1)}`)
  await cell(page, next(16)).click()
  await page.getByRole('dialog').getByRole('button', { name: 'New task' }).click()
  const form = page.getByRole('dialog', { name: 'New task' })
  await expect(form.getByLabel('Due', { exact: true })).toHaveValue(new RegExp(`^16 .* ${next(16).slice(0, 4)}$`))
  await form.getByLabel('What needs doing?').fill('Book the venue')
  await form.getByRole('button', { name: 'Create task' }).click()
  const chip = page.locator('.cal-month').getByRole('button', { name: /^Book the venue/ })
  await expect(chip).toBeVisible()

  await chip.click()
  const card = page.getByRole('dialog', { name: 'Book the venue' })
  await card.getByRole('combobox', { name: 'Status' }).click()
  await page.getByRole('option', { name: 'In progress' }).click()
  await expect(page.locator('.cal-month').getByRole('button', { name: /^Book the venue, .*in progress/ })).toBeVisible()
  await card.getByLabel('Due date').fill(next(17))
  await card.getByRole('button', { name: /^Move to 17/ }).click()
  await expect(page.getByRole('status')).toContainText('now due 17')
  await expect(cell(page, next(17))).toHaveAttribute('aria-label', /1 item|2 items/)
})

test('drag a task to another day, keep its length, stretch it, and undo', async ({ page }) => {
  const t = await seed('caldrag')
  const read = async (id: string) => (await t.lead.call('GET', `/tasks/${id}`)).task
  await signInUI(page, t.emails.lead, undefined, `/calendar?date=${next(1)}`)
  const chip = page.getByRole('button', { name: /^Write release notes/ })
  let b = (await chip.boundingBox())!
  await drag(page, { x: b.x + 20, y: b.y + b.height / 2 }, next(14))
  await expect(page.getByRole('status')).toContainText('now due 14')
  await expect.poll(async () => (await read(t.single.id)).dueDate).toBe(next(14))
  await page.getByRole('button', { name: 'Undo' }).click()
  await expect.poll(async () => (await read(t.single.id)).dueDate).toBe(next(12))

  // Held by its first day and dropped a day later: both dates move.
  b = (await page.getByRole('button', { name: /^Redesign pricing/ }).first().boundingBox())!
  await drag(page, { x: b.x + 20, y: b.y + b.height / 2 }, next(9))
  await expect.poll(async () => { const x = await read(t.long.id); return [x.startDate, x.dueDate] }).toEqual([next(9), next(20)])
  // Its right edge moves only the due date.
  const edge = (await page.locator('.cal-edge').last().boundingBox())!
  await drag(page, { x: edge.x + 4, y: edge.y + 8 }, next(22))
  await expect.poll(async () => { const x = await read(t.long.id); return [x.startDate, x.dueDate] }).toEqual([next(9), next(22)])

  // A failed save puts the task back.
  await page.route('**/api/tasks/*', r => (r.request().method() === 'PATCH' ? r.fulfill({ status: 500, body: '{}' }) : r.continue()))
  b = (await chip.boundingBox())!
  await drag(page, { x: b.x + 20, y: b.y + b.height / 2 }, next(14))
  await expect(page.getByRole('status')).toContainText('Something went wrong')
  await expect(cell(page, next(14))).toHaveAttribute('aria-label', /, 1 item$/)
})

test('people can only move work they may edit', async ({ page }) => {
  const t = await seed('calrights')
  await signInUI(page, t.emails.dev, undefined, `/calendar?date=${next(1)}`)
  const theirs = page.getByRole('button', { name: /^Redesign pricing/ }).first()
  const b = (await theirs.boundingBox())!
  await drag(page, { x: b.x + 20, y: b.y + b.height / 2 }, next(26))
  await expect(page.locator('.toast')).toHaveCount(0)
  await theirs.click()
  const card = page.getByRole('dialog', { name: 'Redesign pricing' })
  await expect(card.getByText('Meera Iyer')).toBeVisible()
  await expect(card.getByRole('combobox', { name: 'Status' })).toHaveCount(0)
})

test('filters live in the address', async ({ page }) => {
  const t = await seed('calfilter')
  await signInUI(page, t.emails.dev, undefined, `/calendar?date=${next(1)}`)
  const mine = page.getByRole('button', { name: /^Write release notes/ }), other = page.getByRole('button', { name: /^Redesign pricing/ })
  await expect(other.first()).toBeVisible()
  await page.getByRole('combobox', { name: 'Person' }).click()
  await page.getByRole('option', { name: 'Only mine' }).click()
  await expect(other).toHaveCount(0); await expect(mine).toBeVisible()
  await expect(page).toHaveURL(/who=me/)
  await page.getByRole('combobox', { name: 'Person' }).click()
  await page.getByRole('option', { name: 'Everyone' }).click()
  await page.getByRole('combobox', { name: 'Project' }).click()
  await page.getByRole('option', { name: /Website/ }).click()
  await expect(mine).toHaveCount(0); await expect(other.first()).toBeVisible()
  await page.getByRole('button', { name: 'Filter', exact: true }).click()
  await page.getByRole('checkbox', { name: 'Tasks', exact: true }).uncheck()
  await expect(other).toHaveCount(0)
  await page.reload()
  await expect(page.getByRole('button', { name: 'Filter, 1 set' })).toBeVisible()
  await page.getByRole('button', { name: 'Filter, 1 set' }).click()
  await page.getByRole('button', { name: 'Clear filters' }).click()
  await expect(mine).toBeVisible()
})

test('phone: agenda first, month with a day sheet, nothing wider than the screen', async ({ page }) => {
  const t = await seed('calphone')
  await page.setViewportSize({ width: 360, height: 760 })
  await signInUI(page, t.emails.lead, undefined, `/calendar?date=${next(1)}`)
  const fits = async () => expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360)
  await expect(page.getByRole('radio', { name: 'Agenda' })).toBeChecked()
  await expect(page.getByRole('button', { name: /Write release notes/ })).toBeVisible(); await fits()
  await page.getByRole('radio', { name: 'Month' }).click()
  await cell(page, next(12)).click()
  const sheet = page.getByRole('dialog')
  await expect(sheet.getByText('Redesign pricing')).toBeVisible(); await fits()
  await sheet.getByRole('button', { name: /Write release notes/ }).click()
  await expect(page.getByRole('dialog', { name: 'Write release notes' }).getByRole('link', { name: 'Open task' })).toBeVisible()
  await page.getByRole('button', { name: 'Back to the day' }).click()
  await page.getByRole('button', { name: 'Close' }).click()
  await page.getByRole('radio', { name: 'Week' }).click(); await fits()
})

test('work that runs for weeks shows on its first and last day, and waits in one list', async ({ page }) => {
  const t = await seed('callong')
  // The same title in two projects: each says whose it is.
  for (const p of [t.project, t.other]) await t.lead.call('POST', '/tasks', { projectId: p.id, title: 'Project stages', startDate: next(2), dueDate: next(26) })
  await signInUI(page, t.emails.lead, undefined, `/calendar?view=month&date=${next(1)}`)
  const grid = page.getByRole('group', { name: month })
  await expect(grid.getByRole('button', { name: /^Project stages, Website, starts/ })).toBeVisible()
  await expect(grid.getByRole('button', { name: /^Project stages, Website/ })).toHaveCount(2)
  await expect(cell(page, next(14))).toHaveAttribute('aria-label', /1 item$/) // only the short bar passes through
  await page.getByRole('button', { name: /^2 long tasks running/ }).click()
  const list = page.getByRole('dialog', { name: '2 long tasks running' })
  await expect(list.getByRole('link', { name: /Website/ })).toBeVisible()
  await list.getByRole('link', { name: /Website/ }).click()
  await expect(page).toHaveURL(/\/tasks\//)
})
