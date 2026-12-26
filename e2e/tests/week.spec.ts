import { expect, test, type Page } from '@playwright/test'
import { seedTeam, signInUI, sql } from './helpers'

const shot = async (page: Page, name: string) => { if (process.env.LOOK) { await page.waitForTimeout(600); await page.screenshot({ path: `/tmp/look/${name}.png` }) } }
const wide = async (page: Page) => expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(0)

test('the week is checked on one card and sent in one press', async ({ page }) => {
  const t = await seedTeam('week'), me = t.owner.me
  // Every day is a work day, timesheets are due on Sunday at 23:59, so only last week is asked about.
  await sql(`update "Workspaces" set "WorkDays" = 127, "TimesheetDueDay" = 0, "TimesheetDueTime" = '23:59' where "Id" = $1`, [me.workspaceId])
  await sql(`update "Members" set "WeeklyHours" = 56 where "WorkspaceId" = $1`, [me.workspaceId])
  await sql('delete from "TimeEntries" where "MemberId" = $1', [me.memberId])
  const now = new Date(Date.now() + 19800000), monday = new Date(now); monday.setUTCDate(now.getUTCDate() - ((now.getUTCDay() + 6) % 7) - 7)
  const day = (n: number) => { const d = new Date(monday); d.setUTCDate(d.getUTCDate() + n); return d.toISOString().slice(0, 10) }
  const p = await t.owner.call('POST', '/projects', { name: 'Shop app', memberIds: [] })
  const q = await t.owner.call('POST', '/projects', { name: 'Razor pay', memberIds: [] })
  const [a, b] = [await t.owner.call('POST', '/tasks', { projectId: p.id, title: 'UPI payment page', assigneeMemberId: me.memberId }), await t.owner.call('POST', '/tasks', { projectId: q.id, title: 'UPI payment page', assigneeMemberId: me.memberId })]
  for (const n of [0, 1, 3, 4, 6]) await t.owner.call('POST', '/time', { taskId: a.id, date: day(n), hours: 8 })
  for (const x of [a, b]) await sql(`insert into "TaskEvents" ("WorkspaceId", "TaskId", "MemberId", "Field", "Old", "New", "At") values ($1, $2, $3, 'status', 'ToDo', 'ToDo', $4::date + interval '6 hours')`, [me.workspaceId, x.id, me.memberId, day(2)])
  await signInUI(page, t.emails.owner)
  const card = page.getByRole('region', { name: /Last week is nearly ready/ })
  await expect(card).toContainText('2 days are empty'); await expect(card.getByRole('button', { name: 'Send 40h as it is' })).toBeVisible(); await expect(page.locator('.day-ask')).toHaveCount(1); await expect(card.locator('.week-did li')).toHaveText([/UPI payment page.*(Shop app|Razor pay).*4h/, /UPI payment page.*(Shop app|Razor pay).*4h/]); await shot(page, 'week-did'); await card.getByRole('button', { name: 'Add 8h' }).click(); await shot(page, 'week-1')
  await page.setViewportSize({ width: 390, height: 844 }); await wide(page); await shot(page, 'week-p'); await page.setViewportSize({ width: 1280, height: 800 })
  await expect(card.getByRole('link', { name: 'Fill it in' })).toBeVisible() // Saturday: nothing to go by
  const all = page.locator('.week-ask')
  await all.getByRole('button', { name: /^Less time on UPI payment page/ }).first().click(); await expect(all.getByRole('button', { name: 'Send 47.5h as it is' })).toBeVisible()
  await all.getByRole('button', { name: 'I was off' }).click(); await expect(page.getByRole('dialog')).toBeVisible(); await page.keyboard.press('Escape')
  await sql(`insert into "LeaveRequests" ("Id", "WorkspaceId", "MemberId", "Type", "StartDate", "EndDate", "Status", "DecisionNote", "CreatedAt") values (gen_random_uuid(), $1, $2, 0, $3, $3, 0, '', now())`, [me.workspaceId, me.memberId, day(5)])
  await page.reload(); await expect(page.getByRole('region', { name: /One day is empty/ })).toBeVisible()
  await all.getByRole('button', { name: 'Add 8h' }).click(); await expect(page.getByRole('region', { name: 'Last week is ready. Send it?' })).toBeVisible(); await shot(page, 'week-2')
  await all.getByRole('button', { name: 'Send 48h' }).click()
  await expect(page.locator('.toast')).toContainText('48h'); await expect(all).toHaveCount(0)
  const got = await sql('select sum("Minutes")::int as m, (select count(*)::int from "Timesheets" where "MemberId" = $1) as s from "TimeEntries" where "MemberId" = $1', [me.memberId]); expect(got.rows[0]).toEqual({ m: 2880, s: 1 })
  await page.reload(); await expect(page.locator('.tm-stats')).toBeVisible(); await expect(all).toHaveCount(0)
})
