import { expect, test, type Page } from '@playwright/test'
import { seedTeam, signInUI, sql } from './helpers'

const shot = async (page: Page, name: string) => { if (process.env.LOOK) { await page.waitForTimeout(600); await page.screenshot({ path: `/tmp/look/${name}.png` }) } }
const wide = async (page: Page) => expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(0)
const day = (n: number) => new Date(Date.now() + 19800000 + n * 86400000).toISOString().slice(0, 10)

test('late work is settled line by line, and every answer can be undone', async ({ page }) => {
  const t = await seedTeam('late'), me = t.owner.me
  for (const p of await t.owner.call('GET', '/projects')) await t.owner.call('POST', `/projects/${p.id}/archive`)
  const p = await t.owner.call('POST', '/projects', { name: 'Payments API', goal: 'Take payments', memberIds: [], startDate: day(-40), endDate: day(-5), hoursBudget: 90 })
  const add = (title: string, n: number, more = {}) => t.owner.call('POST', '/tasks', { projectId: p.id, title, dueDate: day(n), assigneeMemberId: me.memberId, ...more })
  const a = await add('Refund API', -9, { status: 'InProgress' }); await add('Bank test account', -7, { priority: 'Urgent' }); await add('Old logo', -3); await add('Order emails for customers who paid but got nothing back from the bank', -2, { assigneeMemberId: null }); await add('Not late', 3)
  await signInUI(page, t.emails.owner); await page.getByRole('link', { name: 'Settle late work' }).click()
  const row = (name: string) => page.getByRole('listitem').filter({ hasText: name }), tasks = page.getByRole('region', { name: 'Late tasks' })
  await expect(tasks.getByRole('listitem')).toHaveCount(4); await expect(tasks.getByRole('listitem').first()).toContainText('Refund API'); await shot(page, 'late-1')
  await row('Refund API').getByRole('button', { name: 'Done' }).click(); await expect(row('Refund API')).toContainText('Moved to Done')
  await row('Bank test').getByRole('button', { name: 'Waiting' }).click(); await expect(row('Bank test')).toContainText('Moved to Waiting')
  await row('Old logo').getByRole('button', { name: 'Cancel it' }).click(); await expect(row('Old logo')).toContainText('Moved to Cancelled')
  await row('Order emails').getByRole('button', { name: /^New date/ }).click(); await page.getByRole('button', { name: 'In two weeks' }).click(); await expect(row('Order emails')).toContainText('Now due')
  const project = page.getByRole('region', { name: 'Late projects' }).getByRole('listitem')
  await project.getByRole('button', { name: /^New date/ }).click(); await page.getByRole('button', { name: 'In two weeks' }).click(); await expect(project).toContainText('Now finishes')
  await expect(page.getByText('All 5 settled')).toBeVisible(); await expect(tasks.getByRole('listitem')).toHaveCount(4); await shot(page, 'late-2')
  const kept = (await t.owner.call('GET', '/projects')).find((x: { id: string }) => x.id === p.id); expect([kept.endDate, kept.hoursBudget, kept.goal, kept.startDate]).toEqual([day(14), 90, 'Take payments', day(-40)])

  await page.getByRole('button', { name: 'Undo for Refund API' }).click(); await expect(row('Refund API').getByRole('button', { name: 'Done' })).toBeVisible()
  const back = await sql('select "Status", "DueDate"::text as due from "Tasks" where "Id" = $1', [a.id]); expect(back.rows[0]).toEqual({ Status: 1, due: day(-9) })
  await project.getByRole('button', { name: /^Undo/ }).click(); await project.getByRole('button', { name: 'Archive' }).click(); await expect(project).toContainText('Archived')
  await project.getByRole('button', { name: /^Undo/ }).click(); await expect(project.getByRole('button', { name: 'Archive' })).toBeVisible()
  await page.setViewportSize({ width: 390, height: 844 }); await wide(page); await shot(page, 'late-p'); await page.setViewportSize({ width: 1280, height: 800 })
  await page.reload(); await expect(tasks.getByRole('listitem')).toHaveCount(1); await expect(tasks).toContainText('Refund API')
})
