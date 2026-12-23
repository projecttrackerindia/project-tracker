import { expect, test } from '@playwright/test'
import { seedTeam, signInUI } from './helpers'

test('admin settings: workspace, people, offices, holidays, org chart', async ({ page }) => {
  const t = await seedTeam('settings')
  await signInUI(page, t.emails.owner)

  await page.goto('/settings')
  await page.getByLabel('Overtime above (hours a week)').fill('48')
  await page.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByRole('status')).toHaveText('Saved.')
  await page.reload()
  await expect(page.getByLabel('Overtime above (hours a week)')).toHaveValue('48')

  await page.goto('/settings/offices')
  await page.getByLabel('City').fill('Kochi')
  await page.getByLabel('State').selectOption('KL')
  await page.getByRole('button', { name: 'Add office' }).click()
  await expect(page.locator('.card', { hasText: 'Kochi' })).toContainText('Kerala')
  await page.getByLabel('New team').fill('Engineering')
  await page.getByRole('button', { name: 'Add team' }).click()
  await expect(page.locator('.card', { hasText: 'Engineering' })).toBeVisible()

  await page.goto('/settings/team')
  await page.locator('tr', { hasText: 'Meera Iyer' }).getByRole('button', { name: 'Edit' }).click()
  await page.getByLabel('Job title').fill('QA engineer')
  await page.getByRole('dialog').getByRole('button', { name: 'Save' }).click()
  await expect(page.locator('tr', { hasText: 'Meera Iyer' })).toContainText('QA engineer')

  // org chart blocks loops
  await page.goto('/org')
  await page.locator('.card', { hasText: 'Ananya Rao' }).getByRole('button', { name: 'Change manager' }).click()
  await page.getByLabel('Reports to').selectOption({ label: 'Arjun Singh' })
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByRole('status')).toContainText(/loop|report/i)

  await page.goto('/holidays')
  await page.getByRole('button', { name: 'Add holiday' }).click()
  await page.getByLabel('Name').fill('Company offsite')
  await page.getByRole('dialog').getByRole('button', { name: 'Add', exact: true }).click()
  await expect(page.getByText('Company offsite', { exact: true })).toBeVisible()
})

test('profile, WhatsApp opt-in and privacy download', async ({ page }) => {
  const t = await seedTeam('profile')
  await signInUI(page, t.emails.dev)
  // A slow connection must not wipe what was typed.
  await page.route('**/api/members', async r => { await new Promise(f => setTimeout(f, 1500)); await r.continue() })
  await page.goto('/settings/profile')
  await page.getByLabel('Mobile number').fill('+91 98765 43210')
  await page.getByRole('switch', { name: 'WhatsApp reminders' }).click()
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByRole('status')).toHaveText('Profile saved.')
  await page.reload()
  await expect(page.getByRole('switch', { name: 'WhatsApp reminders' })).toHaveAttribute('aria-checked', 'true')

  await page.goto('/settings/privacy')
  const [download] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: 'Download my data' }).click()])
  expect(download.suggestedFilename()).toMatch(/\.json$/)
})

test('members cannot open admin-only settings', async ({ page }) => {
  const t = await seedTeam('roles')
  await signInUI(page, t.emails.dev)
  await page.goto('/settings')
  await expect(page.getByLabel('Mobile number')).toBeVisible()
  await expect(page.getByRole('link', { name: 'Offices' })).toHaveCount(0)
  await page.goto('/settings/offices')
  await expect(page.getByText('Only admins can change this')).toBeVisible()
  await page.goto('/projects/new')
  await expect(page.getByText('Only leads and admins can create projects')).toBeVisible()
})

test('a festival brings its animated scene, which can be paused and stays paused', async ({ page }) => {
  const t = await seedTeam('festival')
  const today = new Date(Date.now() + 5.5 * 3600_000).toISOString().slice(0, 10)
  await t.owner.call('POST', '/holidays', { name: 'Diwali', date: today, officeId: null, isDayOff: true, festivalKey: 'diwali' })
  await signInUI(page, t.emails.dev)
  await expect(page.getByText('Happy Diwali')).toBeVisible()
  await expect(page.locator('[data-festival="diwali"] svg')).toBeVisible()
  await page.getByRole('button', { name: 'Pause festival animation' }).click()
  await page.reload()
  await expect(page.getByRole('button', { name: 'Play festival animation' })).toBeVisible()
  await expect(page.locator('.fa.paused')).toHaveCount(1)
})
