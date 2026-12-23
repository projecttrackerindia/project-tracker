import { expect, test } from '@playwright/test'
import fs from 'node:fs'
import { Api, newPerson, seedTeam, signInUI } from './helpers'

async function twoPeople(page: any, browser: any, name: string) {
  const t = await seedTeam(name)
  const chat = (await t.lead.call<any[]>('GET', '/conversations')).find(c => c.title === 'Mobile app')
  await signInUI(page, t.emails.lead); await page.goto(`/messages?c=${chat.id}`)
  const other = await newPerson(browser)
  await signInUI(other, t.emails.dev); await other.goto(`/messages?c=${chat.id}`)
  await expect(other.getByText('Say hello')).toBeVisible(); await expect(page.getByText('Say hello')).toBeVisible()
  await page.waitForTimeout(800) // both live connections up
  return { t, other, box: page.getByPlaceholder('Message Mobile app') }
}

test('chat: pasted JSON becomes a file, and a teammate opens it', async ({ page, browser }) => {
  const { other, box } = await twoPeople(page, browser, 'json')
  await box.fill('{"order":{"id":4182,"items":["chai","samosa"],"city":"Pune"}}')
  await expect(page.getByText('This looks like JSON.')).toBeVisible()
  await page.getByRole('button', { name: 'Send as .json file' }).click()
  await expect(box).toHaveValue('')
  await expect(page.locator('.draft', { hasText: 'data.json' })).toBeVisible()
  await page.getByRole('button', { name: 'Send', exact: true }).click()
  await other.getByRole('button', { name: 'Open data.json' }).click()
  await expect(other.getByRole('dialog').locator('pre')).toContainText('"samosa"')
  await page.screenshot({ path: 'sweep/x-chat-json.png' })
  const down = other.waitForEvent('download')
  await other.getByRole('dialog').getByRole('button', { name: 'Save', exact: true }).click()
  const file = await (await down).path()
  expect(JSON.parse(fs.readFileSync(file, 'utf8')).order.id).toBe(4182)
})

test('chat: a secret is caught, locked with a password, and the server never sees it', async ({ page, browser }) => {
  const { other, box } = await twoPeople(page, browser, 'lock')
  const sent: string[] = []
  page.on('request', r => { if (r.url().includes('/attachments') || r.url().includes('/messages')) sent.push((r.postDataBuffer() ?? Buffer.from('')).toString('latin1') + r.url()) })
  await box.fill('DB_HOST=10.0.0.4\npassword=hunter2-very-secret')
  await expect(page.getByText(/looks like it contains a password or key/)).toBeVisible()
  await expect(page.getByRole('button', { name: 'Send', exact: true })).toBeDisabled()
  await page.screenshot({ path: 'sweep/x-chat-secret.png' })
  await page.getByRole('button', { name: 'Lock with a password' }).click()
  await page.getByRole('dialog').getByLabel('Password').fill('correct horse 42')
  await page.getByRole('button', { name: 'Lock file' }).click()
  await page.getByRole('button', { name: 'Send', exact: true }).click()
  await expect(page.locator('.msg').getByRole('button', { name: 'Unlock snippet.txt' })).toBeVisible()
  expect(sent.join()).not.toContain('hunter2'); expect(sent.join()).not.toContain('correct horse')

  await other.getByRole('button', { name: 'Unlock snippet.txt' }).click()
  await other.getByLabel('Password').fill('wrong password'); await other.getByRole('button', { name: 'Unlock', exact: true }).click()
  await expect(other.getByText('That password doesn’t open this file.')).toBeVisible()
  await other.getByLabel('Password').fill('correct horse 42'); await other.getByRole('button', { name: 'Unlock', exact: true }).click()
  await expect(other.getByRole('dialog').locator('pre')).toContainText('hunter2-very-secret')
})

test('chat: emoji, stickers, reactions, edits, typing and pictures arrive live', async ({ page, browser }) => {
  const { other, box } = await twoPeople(page, browser, 'fun')
  await box.pressSequentially('Relese is out ')
  await expect(other.getByText('Karan is typing…')).toBeVisible()
  await page.getByRole('button', { name: 'Emoji and stickers' }).click()
  await page.getByRole('button', { name: '🚀' }).click()
  await page.keyboard.press('Escape')
  await page.getByRole('button', { name: 'Send', exact: true }).click()
  const row = other.locator('.msg', { hasText: 'Relese is out 🚀' })
  await row.hover()
  await row.getByRole('button', { name: 'React', exact: true }).click()
  await other.getByRole('button', { name: 'React 🎉' }).click()
  await expect(page.locator('.reactions').getByRole('button', { name: /🎉 1, Arjun/ })).toBeVisible()
  await page.locator('.msg').first().hover()
  await page.locator('.msg').getByRole('button', { name: 'Edit' }).click()
  await page.getByLabel('Edit message').fill('Release is out 🚀'); await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(other.getByText('Release is out 🚀')).toBeVisible(); await expect(other.getByText(/edited/)).toBeVisible()

  await page.getByRole('button', { name: 'Emoji and stickers' }).click()
  await page.getByRole('button', { name: "Today's stickers" }).click()
  await expect(page.locator('.sticker-grid button')).toHaveCount(8)
  await page.screenshot({ path: 'sweep/x-chat-stickers.png' })
  await page.locator('.sticker-grid button').first().click()
  await expect(other.locator('.msg svg.sticker')).toBeVisible()
  await page.getByRole('button', { name: 'Emoji and stickers' }).click()
  await page.getByRole('button', { name: 'All stickers' }).click(); await page.screenshot({ path: 'sweep/x-chat-all.png' })
  await page.getByRole('button', { name: 'Festivals' }).click(); await page.waitForTimeout(500); await page.screenshot({ path: 'sweep/x-chat-fest.png' })
  await page.getByRole('button', { name: 'Send sticker: Happy Diwali' }).click()
  await expect(other.locator('.msg .sticker.fest')).toBeVisible()

  const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64')
  await page.getByLabel('Choose files').setInputFiles([{ name: 'screen.png', mimeType: 'image/png', buffer: png }, { name: 'virus.exe', mimeType: 'application/x-msdownload', buffer: Buffer.from('MZ') }])
  await page.getByRole('button', { name: 'Send', exact: true }).click()
  await expect(page.getByRole('status').filter({ hasText: "Programs can't be sent" })).toBeVisible()
  await page.getByRole('button', { name: 'Remove virus.exe' }).click()
  await page.getByRole('button', { name: 'Send', exact: true }).click()
  await expect(other.getByRole('img', { name: 'screen.png' })).toBeVisible()
})

test('chat: without Google set up, a pasted Meet link still reaches everyone', async ({ page, browser }) => {
  const { t, other } = await twoPeople(page, browser, 'call')
  await page.route('**/api/meet', r => (r.request().method() === 'GET' ? r.fulfill({ json: { configured: false, connected: false, ready: false } }) : r.continue()))
  await page.goto(`/tasks?project=${t.project.id}`)
  await page.getByRole('link', { name: 'Call team' }).click()
  const dialog = page.getByRole('dialog', { name: 'Call Mobile app' })
  await expect(dialog.getByRole('link', { name: 'Start in Google Meet' })).toHaveAttribute('href', 'https://meet.new')
  await page.screenshot({ path: 'sweep/x-chat-call.png' })
  await dialog.getByLabel('Google Meet link').fill('https://evil.test/abc-defg-hij'); await dialog.getByRole('button', { name: 'Send' }).click()
  await expect(page.locator('.toast')).toContainText('Paste a Google Meet link')
  await dialog.getByLabel('Google Meet link').fill('meet.google.com/abc-defg-hij'); await dialog.getByRole('button', { name: 'Send' }).click()
  await expect(dialog).toBeHidden()
  await expect(other.locator('.call-card').getByRole('link', { name: 'Join' })).toHaveAttribute('href', 'https://meet.google.com/abc-defg-hij')
  await other.goto('/notifications')
  await other.getByText(/started a call in Mobile app/).click()
  await expect(other).toHaveURL(/\/messages\?c=/)
  await expect(other.locator('.call-card').getByRole('link', { name: 'Join' })).toBeVisible()
})

test('chat: the owner connects Google once, then one press on Call rings everyone on any page', async ({ page, browser, context }) => {
  test.setTimeout(150_000) // three people and an extra tab
  const boss = await newPerson(browser), { t, other } = await twoPeople(page, browser, 'ring')
  await Api.signUp('boss@e2e.test', 'Boss', 'Product owners').catch(() => {})
  await signInUI(boss, 'boss@e2e.test', undefined, '/admin/controls')
  const card = boss.getByRole('region', { name: 'Google Meet calls' }).or(boss.locator('section', { has: boss.getByRole('heading', { name: 'Google Meet calls' }) })).first()
  await card.getByRole('button', { name: /Connect Google|Reconnect/ }).click()
  await expect(boss.locator('.toast')).toContainText('Google connected'); await expect(boss).toHaveURL(/\/admin\/controls$/)
  await expect(card.getByText('Connected', { exact: true })).toBeVisible()
  await card.getByRole('button', { name: 'Test' }).click()
  await expect(boss.locator('.toast')).toContainText('It works')
  await boss.screenshot({ path: 'sweep/x-meet-admin.png' })

  try {
    // A teammate is somewhere else in the app; the caller starts from the project page.
    await context.route('https://meet.google.com/**', r => r.fulfill({ contentType: 'text/html', body: '<h1>Meet</h1>' }))
    await other.goto('/time'); await other.waitForTimeout(1500)
    await page.goto(`/tasks?project=${t.project.id}`); await page.waitForTimeout(1000)
    const opened = context.waitForEvent('page')
    await page.getByRole('link', { name: 'Call team' }).click()
    const tab = await opened
    await expect(tab).toHaveURL(/^https:\/\/meet\.google\.com\/[a-z]{3}-[a-z]{4}-[a-z]{3}$/)
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(page.locator('.call-card')).toContainText('Call started')
    await expect(page.locator('.ring')).toHaveCount(0)
    const ring = other.locator('.ring')
    await expect(ring).toContainText('Karan Mehta is calling'); await expect(ring).toContainText('Mobile app')
    expect(await ring.getByRole('link', { name: 'Join' }).getAttribute('href')).toBe(tab.url())
    await page.screenshot({ path: 'sweep/x-meet-caller.png' }); await other.screenshot({ path: 'sweep/x-meet-ring.png' })
    await other.setViewportSize({ width: 390, height: 780 }); await other.screenshot({ path: 'sweep/x-meet-ring-phone.png' }); await other.setViewportSize({ width: 1440, height: 900 })
    await ring.getByRole('button', { name: 'Dismiss' }).click(); await expect(ring).toHaveCount(0)
    // Pressing Call in the chat straight after joins the same call instead of starting a second one.
    const again = context.waitForEvent('page')
    await page.getByRole('button', { name: 'Call Mobile app' }).click()
    await expect(await again).toHaveURL(tab.url()); await expect(page.locator('.call-card')).toHaveCount(1)
    // An address alone never starts a call.
    await page.goto(`/messages?p=${t.project.id}&call=1`)
    await expect(page.getByRole('dialog').getByRole('button', { name: 'Start call' })).toBeVisible()
  } finally {
    await card.getByRole('button', { name: 'Disconnect' }).click()
    await boss.getByRole('dialog').getByRole('button', { name: 'Disconnect' }).click()
    await expect(card.getByText('Not connected')).toBeVisible()
  }
})

test('chat: the page fits the window, stays at the newest message, and never jumps while reading', async ({ page }) => {
  const t = await seedTeam('scroll')
  const chat = (await t.lead.call<any[]>('GET', '/conversations')).find(c => c.title === 'Mobile app')
  for (let i = 1; i <= 60; i++) await t.lead.call('POST', `/conversations/${chat.id}/messages`, { body: `Update number ${i}` })
  await signInUI(page, t.emails.dev)
  await page.goto('/messages')
  const log = page.getByRole('log', { name: 'Chat history' }), newest = page.locator('.msg', { hasText: /Update number 60/ })
  await expect(newest).toBeInViewport()
  await expect(page.locator('.msg.joined').first()).toBeAttached() // one person in a row is grouped
  await expect(page.locator('.new-sep')).toHaveCount(1)
  await expect(page.getByPlaceholder('Message Mobile app')).toBeInViewport({ ratio: 1 })
  expect(await page.evaluate(() => document.documentElement.scrollHeight - innerHeight)).toBeLessThanOrEqual(0)

  // At the bottom, a reaction or a new message keeps it at the bottom.
  const gap = () => log.evaluate(e => Math.round(e.scrollHeight - e.scrollTop - e.clientHeight))
  await newest.hover(); await newest.getByRole('button', { name: 'React', exact: true }).click()
  await page.getByRole('button', { name: 'React 👍' }).click()
  await expect(newest.getByRole('button', { name: /👍 1/ })).toBeVisible()
  await expect.poll(gap).toBeLessThanOrEqual(1)
  await page.waitForTimeout(800) // the live connection is up
  await t.qa.call('POST', `/conversations/${chat.id}/messages`, { body: 'Update number 61' })
  await expect(page.locator('.msg', { hasText: 'Update number 61' })).toBeInViewport()

  // Reading further up: older messages load above, and nothing moves.
  await log.evaluate(e => { e.scrollTop = 200 })
  await expect(page.getByText('Update number 1', { exact: true })).toBeAttached()
  await log.evaluate(e => { e.scrollTop = 500 })
  await page.waitForTimeout(100)
  const top = await log.evaluate(e => e.scrollTop)
  await t.qa.call('POST', `/conversations/${chat.id}/messages`, { body: 'Update number 62' })
  await expect(page.getByRole('button', { name: '1 new message' })).toBeVisible()
  expect(await log.evaluate(e => e.scrollTop)).toBe(top)
  await page.getByRole('button', { name: '1 new message' }).click()
  await expect(page.locator('.msg', { hasText: 'Update number 62' })).toBeInViewport()
  await expect(page.getByRole('button', { name: '1 new message' })).toHaveCount(0)
})

test('chat: finding chats and people, threads with back, and deleting', async ({ page }) => {
  const t = await seedTeam('find')
  const chat = (await t.lead.call<any[]>('GET', '/conversations')).find(c => c.title === 'Mobile app')
  await t.lead.call('POST', `/conversations/${chat.id}/messages`, { body: 'Ship on Friday?' })
  await signInUI(page, t.emails.lead)
  await page.goto('/messages')
  const find = page.getByLabel('Search chats and people')
  await find.fill('meera')
  await page.getByRole('navigation', { name: 'Conversations' }).getByRole('button', { name: /Meera Iyer/ }).click()
  await expect(page.getByPlaceholder('Message Meera Iyer')).toBeVisible()
  await find.focus(); await page.keyboard.press('ArrowDown'); await page.keyboard.press('Enter')
  await expect(page).toHaveURL(new RegExp(`c=${chat.id}`))

  const row = page.locator('.msg', { hasText: 'Ship on Friday?' }).first()
  await row.focus(); await page.keyboard.press('Enter')
  await page.getByRole('menuitem', { name: 'Reply in thread' }).click()
  const thread = page.getByRole('region', { name: 'Thread' })
  await thread.getByLabel('Reply in thread').fill('Yes'); await page.keyboard.press('Enter')
  await expect(page.getByRole('button', { name: '1 reply' })).toBeVisible()
  await page.goBack(); await expect(thread).toHaveCount(0)

  await row.hover(); await row.getByRole('button', { name: 'Delete' }).click()
  await page.getByRole('dialog', { name: 'Delete this message?' }).getByRole('button', { name: 'Delete' }).click()
  await expect(page.getByText('Message deleted')).toBeVisible()
})
