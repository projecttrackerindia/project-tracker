import { expect, test, type Locator } from '@playwright/test'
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
  await expect(other.locator('.pane-head').getByText('Karan is typing…')).toBeVisible()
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

const ticks = (row: Locator) => row.locator('.msg-state .ticks')

test('chat: sent, delivered and seen, live, and only when it was really on the screen', async ({ page, browser }) => {
  const t = await seedTeam('ticks')
  const direct = await t.lead.call<any>('POST', '/conversations/direct', { memberId: t.dev.me.memberId })
  await signInUI(page, t.emails.lead); await page.goto(`/messages?c=${direct.id}`)
  const box = page.getByPlaceholder('Message Arjun Singh')
  await box.fill('Can you look at the build?'); await page.keyboard.press('Enter')
  const row = page.locator('.msg', { hasText: 'Can you look at the build?' })
  await expect(ticks(row)).toHaveAttribute('data-status', 'sent') // his app is closed

  // Open on another page: it has reached him, no more than that.
  const other = await newPerson(browser)
  await signInUI(other, t.emails.dev, undefined, '/time')
  await expect(ticks(row)).toHaveAttribute('data-status', 'delivered')
  // The chat is open, but the window isn't the one he is using.
  await other.addInitScript(() => { const w = window as any; w.inUse = false; document.hasFocus = () => w.inUse })
  await other.goto(`/messages?c=${direct.id}`)
  await expect(other.locator('.msg', { hasText: 'Can you look at the build?' })).toBeVisible(); await other.waitForTimeout(1200)
  await expect(ticks(row)).toHaveAttribute('data-status', 'delivered')
  await expect(other.locator('.new-sep')).toHaveCount(1)
  await other.evaluate(() => { (window as any).inUse = true; dispatchEvent(new Event('focus')) })
  await expect(ticks(row)).toHaveAttribute('data-status', 'seen'); await expect(ticks(row)).toHaveAttribute('aria-label', 'Seen')
  await page.screenshot({ path: 'sweep/x-chat-ticks.png' })

  // One mark for a run of messages, at its end, and the tick changes without moving anything.
  await box.fill('No hurry'); await page.keyboard.press('Enter')
  await expect(page.locator('.msg', { hasText: 'No hurry' }).locator('.msg-state')).toHaveCount(1); await expect(row.locator('.msg-state')).toHaveCount(0)
  await expect(ticks(page.locator('.msg', { hasText: 'No hurry' }))).toHaveAttribute('data-status', 'seen')

  // Message info says when.
  await row.focus(); await page.keyboard.press('Enter')
  await page.getByRole('menuitem', { name: 'Message info' }).click()
  await expect(page.getByRole('dialog', { name: 'Message info' }).getByRole('region', { name: 'Seen' })).toContainText(/Arjun Singh(Before )?\d+:\d\d/)
})

test('chat: groups say who has seen it, and not sharing works both ways', async ({ page, browser }) => {
  const { t, other, box } = await twoPeople(page, browser, 'seenby')
  await t.qa.call('PUT', '/me/receipts', { on: false })
  await box.fill('Release at 5?'); await page.keyboard.press('Enter')
  const line = page.locator('.msg-seen')
  await expect(line).toContainText('Seen by 1'); await expect(ticks(page.locator('.msg'))).not.toHaveAttribute('data-status', 'seen') // not everyone
  const chat = (await t.lead.call<any[]>('GET', '/conversations')).find(c => c.title === 'Mobile app')
  await t.qa.call('POST', `/conversations/${chat.id}/read`, {})
  await line.click()
  const info = page.getByRole('dialog', { name: 'Message info' })
  await expect(info.getByRole('region', { name: 'Seen by' })).toContainText('Arjun Singh')
  await expect(info.getByRole('region', { name: 'Delivered to' })).toContainText('Meera Iyer') // she read it, and keeps that to herself
  await page.screenshot({ path: 'sweep/x-chat-info.png' }); await page.keyboard.press('Escape')
  await page.setViewportSize({ width: 390, height: 780 }); await page.screenshot({ path: 'sweep/x-chat-seen-phone.png' }); await page.setViewportSize({ width: 1440, height: 900 })

  // The other way round, chosen in Settings: from then on Arjun's screens show delivered at most.
  await other.goto('/settings/emails')
  const share = other.getByRole('switch', { name: /Let others see when I've read messages/ })
  await expect(share).toBeChecked(); await share.click(); await expect(share).not.toBeChecked()
  await other.goto(`/messages?c=${chat.id}`)
  await other.getByPlaceholder('Message Mobile app').fill('Yes, 5 is fine'); await other.keyboard.press('Enter')
  await expect(page.locator('.msg', { hasText: 'Yes, 5 is fine' })).toBeVisible(); await page.waitForTimeout(1200)
  await expect(other.locator('.msg-seen')).toHaveText(/^(Sent|Delivered)/)
  await box.fill('Good'); await page.keyboard.press('Enter'); await page.waitForTimeout(1200)
  await expect(line).toHaveText(/^(Sent|Delivered)/)
})

test('chat: a message that fails keeps its words, goes out with Try again, and never twice', async ({ page, browser }) => {
  const { other, box } = await twoPeople(page, browser, 'retry')
  // The first try reaches the server, but its answer gets lost.
  let tries = 0
  await page.route('**/api/conversations/*/messages', async r => { if (r.request().method() !== 'POST') return r.continue(); if (tries++ === 0) { await r.fetch(); return r.abort() } return tries === 2 ? r.abort() : r.continue() })
  await box.fill('Pay the invoice'); await page.keyboard.press('Enter')
  await expect(box).toHaveValue('')
  await expect(other.locator('.msg', { hasText: 'Pay the invoice' })).toHaveCount(1)
  // The live connection brought it back by its id, so nothing asks to be sent again.
  await expect(page.locator('.msg', { hasText: 'Pay the invoice' })).toHaveCount(1); await expect(page.locator('.msg-failed')).toHaveCount(0)

  await box.fill('And the second one'); await page.keyboard.press('Enter')
  const row = page.locator('.msg', { hasText: 'And the second one' })
  await expect(row.getByText('Not sent')).toBeVisible(); await expect(other.locator('.msg', { hasText: 'And the second one' })).toHaveCount(0)
  await page.screenshot({ path: 'sweep/x-chat-failed.png' })
  // It is still there after going elsewhere and after a reload.
  await page.goto('/time'); await page.goBack(); await expect(row.getByText('Not sent')).toBeVisible()
  await page.reload(); await expect(row.getByText('Not sent')).toBeVisible()
  await row.getByRole('button', { name: 'Try again' }).click()
  await expect(other.locator('.msg', { hasText: 'And the second one' })).toHaveCount(1)
  await expect(row).toHaveCount(1); await expect(row.getByText('Not sent')).toHaveCount(0); await expect(ticks(row)).toHaveAttribute('data-status', /sent|delivered|seen/)
})

test('chat: mark as unread, the exact New line, and jumping to the first unread', async ({ page }) => {
  const t = await seedTeam('unread')
  const chat = (await t.lead.call<any[]>('GET', '/conversations')).find(c => c.title === 'Mobile app')
  const say = (who: Api, body: string) => who.call('POST', `/conversations/${chat.id}/messages`, { body })
  for (let i = 1; i <= 3; i++) await say(t.lead, `Old ${i}`)
  await t.dev.call('POST', `/conversations/${chat.id}/read`, {})
  for (let i = 1; i <= 230; i++) await say(i === 5 ? t.dev : t.lead, `Line ${i}`) // one of them is their own, from another device
  await signInUI(page, t.emails.dev); await page.goto(`/messages?c=${chat.id}`)
  await expect(page.locator('.msg', { hasText: /Line 230/ })).toBeInViewport()
  const jump = page.getByRole('button', { name: 'Jump to first unread' })
  await jump.click()
  const line = page.locator('.new-sep')
  await expect(line).toBeInViewport(); await expect(jump).toHaveCount(0)
  await expect(page.locator('[data-mid]', { has: line })).toContainText(/Line 1(?!\d)/)

  // Marked unread it stays so while the chat is open, and after a reload "New" is exactly there.
  await page.getByRole('button', { name: 'Go to the latest message' }).click()
  const row = page.locator('.msg', { hasText: /Line 229/ })
  await expect(row).toBeInViewport(); await page.waitForTimeout(600)
  await row.focus(); await page.keyboard.press('Enter'); await page.getByRole('menuitem', { name: 'Mark as unread' }).click()
  const count = page.getByRole('navigation', { name: 'Conversations' }).getByRole('button', { name: /Mobile app/ }).locator('.count')
  await expect(count).toHaveText('2')
  await page.waitForTimeout(1000); await expect(count).toHaveText('2')
  await page.reload()
  await expect(page.locator('[data-mid]', { has: line })).toContainText('Line 229')
  await expect(count).toHaveCount(0) // on the screen again, so read again
})
