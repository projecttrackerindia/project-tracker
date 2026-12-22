import { expect, test } from '@playwright/test'
import { newPerson, seedTeam, signInUI } from './helpers'

function nextWeekday(days = 7) {
  const d = new Date(); d.setDate(d.getDate() + days); while ([0, 6].includes(d.getDay())) d.setDate(d.getDate() + 1)
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}

test('leave request goes to the manager and shows on the calendar', async ({ page, browser }) => {
  const t = await seedTeam('leave')
  await signInUI(page, t.emails.qa)
  await page.goto('/leave')
  await page.getByRole('button', { name: 'Request time off' }).click()
  const day = nextWeekday(2)
  await page.getByLabel('From').fill(day)
  await page.getByLabel('To').fill(day)
  await page.getByLabel('Reason').fill('Family function')
  await page.getByRole('button', { name: 'Send request' }).click()
  await expect(page.getByText(/Waiting for Karan Mehta/)).toBeVisible()

  const lead = await newPerson(browser)
  await signInUI(lead, t.emails.lead)
  await lead.goto('/leave')
  await expect(lead.getByText('Family function')).toBeVisible()
  await lead.getByRole('button', { name: 'Approve' }).click()
  await page.reload()
  await expect(page.locator('.pill', { hasText: 'Approved' }).first()).toBeVisible()
})

test('project chat with a thread updates live for the other person', async ({ page, browser }) => {
  const t = await seedTeam('chat')
  await signInUI(page, t.emails.dev)
  const qa = await newPerson(browser)
  await signInUI(qa, t.emails.qa)
  await page.goto('/messages')
  await qa.goto('/messages')
  await page.locator('button.convo', { hasText: 'Mobile app' }).click()
  await qa.locator('button.convo', { hasText: 'Mobile app' }).click()
  await page.getByLabel(/Message Mobile app/).fill('Build is ready for testing')
  await page.getByLabel(/Message Mobile app/).press('Enter')
  await expect(qa.locator('.msg-body', { hasText: 'Build is ready for testing' })).toBeVisible({ timeout: 15000 })

  await qa.getByRole('button', { name: 'Reply in thread' }).first().click()
  await qa.getByLabel('Reply in thread').fill('Testing now')
  await qa.getByLabel('Reply in thread').press('Enter')
  await expect(page.getByRole('button', { name: '1 reply' })).toBeVisible({ timeout: 15000 })
})

test('direct message and notifications', async ({ page, browser }) => {
  const t = await seedTeam('dm')
  await signInUI(page, t.emails.lead)
  await page.goto('/messages')
  await page.getByRole('button', { name: 'New message' }).click()
  await page.getByRole('dialog').getByRole('button', { name: /Arjun Singh/ }).click()
  await page.getByLabel(/Message Arjun Singh/).fill('Can you demo offline mode on Thursday?')
  await page.getByLabel(/Message Arjun Singh/).press('Enter')

  const dev = await newPerson(browser)
  await signInUI(dev, t.emails.dev)
  await dev.goto('/notifications')
  await expect(dev.getByText(/You have a new task: Offline cart sync/)).toBeVisible()
  await dev.getByRole('button', { name: 'Mark all read' }).click()
  await expect(dev.getByRole('heading', { name: 'All caught up' })).toBeVisible()
})

test('unread badge on Messages clears after reading', async ({ page }) => {
  const t = await seedTeam('badge')
  const conv = (await t.dev.call<any[]>('GET', '/conversations')).find(c => c.title === 'Mobile app')
  await t.dev.call('POST', `/conversations/${conv.id}/messages`, { body: 'Ping for QA' })
  await signInUI(page, t.emails.qa)
  const nav = page.getByRole('navigation', { name: 'Main' }).first()
  await expect(nav.getByLabel('1 unread')).toBeVisible()
  await nav.getByRole('link', { name: /Messages/ }).click()
  await page.locator('button.convo', { hasText: 'Mobile app' }).click()
  await expect(nav.getByLabel('1 unread')).toBeHidden()
})
