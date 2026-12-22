import { expect, test } from '@playwright/test'
import { seedTeam, signInUI } from './helpers'

test('phone: tab bar, my work, log time and board status menu', async ({ page }) => {
  const t = await seedTeam('phone')
  await signInUI(page, t.emails.dev)
  const tabbar = page.getByRole('navigation', { name: 'Main' }).last()
  await tabbar.getByRole('link', { name: 'My work' }).click()
  await expect(page.getByText('Offline cart sync')).toBeVisible()
  await page.getByRole('button', { name: 'Log time' }).click()
  await page.getByRole('button', { name: '1h', exact: true }).click()
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByRole('status')).toContainText('logged')

  await page.goto(`/board?project=${t.project.id}`)
  await page.getByLabel('Move Offline cart sync').selectOption('Done')
  await expect(page.getByRole('region', { name: 'Done' }).getByText('Offline cart sync')).toBeVisible()
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth)
  expect(overflow).toBeLessThanOrEqual(1)
})
