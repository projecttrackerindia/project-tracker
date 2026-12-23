import { expect, test } from '@playwright/test'
import { seedTeam, signInUI } from './helpers'

test('phone: tab bar, my work, log time and board status menu', async ({ page }) => {
  const t = await seedTeam('phone')
  await signInUI(page, t.emails.dev)
  const tabbar = page.getByRole('navigation', { name: 'Main' }).last()
  await tabbar.getByRole('button', { name: 'More' }).click(); await page.getByRole('menuitem', { name: 'My work' }).click()
  await expect(page.getByText('Offline cart sync')).toBeVisible()
  await page.getByRole('button', { name: 'Log time' }).click()
  await page.getByRole('button', { name: '1h', exact: true }).click()
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByRole('status')).toContainText('logged')

  await page.goto(`/board?project=${t.project.id}`)
  await page.getByRole('button', { name: 'Move Offline cart sync' }).click(); await page.getByRole('menuitem', { name: 'Done' }).click()
  await expect(page.getByRole('region', { name: 'Done' }).getByText('Offline cart sync')).toBeVisible()
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth)
  expect(overflow).toBeLessThanOrEqual(1)
})

test('phone: chats open one at a time and the message box is on screen', async ({ page }) => {
  const t = await seedTeam('phonechat')
  const chat = (await t.lead.call<any[]>('GET', '/conversations')).find(c => c.title === 'Mobile app')
  for (let i = 1; i <= 15; i++) await t.lead.call('POST', `/conversations/${chat.id}/messages`, { body: `Update number ${i} for the whole team` })
  await signInUI(page, t.emails.dev)
  await page.goto('/messages')
  await expect(page.getByPlaceholder('Message Mobile app')).toHaveCount(0)
  await page.locator('button.convo', { hasText: 'Mobile app' }).click()
  await expect(page.getByText('Update number 15')).toBeInViewport()
  const box = page.getByPlaceholder('Message Mobile app')
  const tabbar = page.getByRole('navigation', { name: 'Main' }).last()
  const [b, bar] = [await box.boundingBox(), await tabbar.boundingBox()]
  expect(b!.y + b!.height).toBeLessThanOrEqual(bar!.y)
  await box.fill('On it')
  await page.getByRole('button', { name: 'Send' }).click()
  await expect(page.locator('.msg', { hasText: 'On it' })).toBeInViewport()
  await page.screenshot({ path: 'sweep/x-phone_chat.png' })
  await page.getByRole('button', { name: /All chats/ }).click()
  await expect(page.locator('button.convo', { hasText: 'Mobile app' })).toBeVisible()
})

test('phone: dialogs, search and festival header fit the screen', async ({ page }) => {
  const t = await seedTeam('phonedialogs')
  const today = new Date(Date.now() + 5.5 * 3600_000).toISOString().slice(0, 10)
  await t.owner.call('POST', '/holidays', { name: 'Diwali', date: today, officeId: null, isDayOff: true, festivalKey: 'diwali' })
  await signInUI(page, t.emails.lead)
  const width = page.viewportSize()!.width
  const fits = async (name: string) => {
    await page.waitForTimeout(400)
    await page.screenshot({ path: `sweep/x-phone_${name}.png` })
    expect(await page.evaluate(() => Math.max(document.documentElement.scrollWidth, innerWidth)), name).toBeLessThanOrEqual(width + 1)
  }
  await expect(page.locator('[data-festival="diwali"] svg')).toBeVisible(); await fits('festival')
  await page.goto('/time'); await page.getByRole('button', { name: 'Log time' }).click(); await fits('logtime')
  await page.goto('/leave'); await page.getByRole('button', { name: 'Request time off' }).first().click(); await fits('leave')
  await page.goto('/messages'); await page.getByRole('button', { name: 'New message' }).click(); await fits('newmessage')
  await page.goto(`/tasks?project=${t.project.id}`); await page.getByRole('button', { name: 'More for this project' }).click(); await page.getByRole('menuitem', { name: 'Edit project' }).click()
  const dialog = page.getByRole('dialog', { name: 'Edit project' })
  await dialog.getByLabel('Goal').click(); await page.keyboard.press('ControlOrMeta+a'); await page.keyboard.type('Ship it by March', { delay: 15 })
  await expect(dialog.getByLabel('Goal')).toHaveValue('Ship it by March')
  await expect(dialog.getByLabel('Project name')).toHaveValue('Mobile app')
  expect(await dialog.getByRole('heading').evaluate(h => getComputedStyle(h).color)).toBe('rgb(17, 17, 17)')
  await fits('editproject')
  await page.goto('/messages'); await page.locator('button.convo').first().click(); await page.getByRole('button', { name: 'Emoji and stickers' }).click(); await page.getByRole('button', { name: "Today's stickers" }).click(); await fits('stickers')
  await page.goto('/'); await page.locator('.search').click(); await page.getByRole('searchbox').or(page.locator('.search input')).first().fill('Offline')
  await expect(page.locator('.search-results')).toBeVisible(); await fits('search')
})
