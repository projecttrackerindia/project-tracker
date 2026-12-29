import { expect, test, type Page } from '@playwright/test'
import { newPerson, seedTeam, signInUI, today } from './helpers'

// Presence, the bell, desktop notifications and sounds, with real browsers for two people.

const NEVER = { quiet: 'Never', quietFrom: '19:00', quietTo: '09:00', callsThrough: false, mentionsThrough: false, appOff: [], desktopOff: [] }
/** Records what the page plays and the notifications it shows. */
const record = (page: Page) => page.addInitScript(() => {
  const w = window as unknown as { heard: string[] }; w.heard = []
  addEventListener('pt:played', e => w.heard.push((e as CustomEvent).detail))
})
const heard = (page: Page) => page.evaluate(() => (window as unknown as { heard: string[] }).heard)
const shown = (page: Page) => page.evaluate(async () => (await (await navigator.serviceWorker.getRegistration())?.getNotifications() ?? []).map(n => n.title))
/** What the browser reports when someone goes to another tab. */
const hide = (page: Page, hidden: boolean) => page.evaluate(h => {
  Object.defineProperty(document, 'hidden', { value: h, configurable: true }); Object.defineProperty(document, 'visibilityState', { value: h ? 'hidden' : 'visible', configurable: true })
  document.dispatchEvent(new Event('visibilitychange'))
}, hidden)

test('people see each other come, focus, take leave and go', async ({ page, browser }) => {
  const t = await seedTeam('pres')
  await t.lead.call('POST', '/conversations/direct', { memberId: t.qa.me.memberId })
  await signInUI(page, t.emails.lead, undefined, '/messages')
  const row = page.getByRole('navigation', { name: 'Conversations' }).getByRole('button', { name: /Meera Iyer/ })
  await expect(row.locator('.pres')).toHaveAttribute('data-state', 'offline')
  await row.click()

  const qa = await newPerson(browser)
  await signInUI(qa, t.emails.qa)
  await expect(row.locator('.pres')).toHaveAttribute('data-state', 'available')
  await expect(row.getByRole('img', { name: 'Available' })).toBeVisible() // said in words too, not only by colour
  await expect(page.locator('.away-line')).toBeHidden()

  // Her own status, from her menu.
  await qa.getByRole('button', { name: 'Your menu' }).click()
  await qa.getByRole('menuitem', { name: /Set your status/ }).click()
  const box = qa.getByRole('dialog', { name: 'Your status' })
  await box.getByRole('button', { name: /Deep work/ }).click()
  await box.getByRole('radio', { name: /Focus/ }).check()
  await box.getByRole('button', { name: 'Save' }).click()
  await expect(box).toBeHidden()
  await expect(row.locator('.pres')).toHaveAttribute('data-state', 'focus')
  await expect(page.locator('.away-line')).toContainText('Meera is in focus until')
  await page.getByRole('button', { name: "Tell me when they're back" }).click()
  await expect(page.getByRole('button', { name: "We'll tell you" })).toBeVisible()

  await qa.getByRole('button', { name: 'Your menu' }).click()
  await qa.getByRole('menuitem', { name: "I'm back" }).click()
  await expect(row.locator('.pres')).toHaveAttribute('data-state', 'available')
  await expect(page.getByRole('button', { name: /^Notifications, 1 new/ })).toBeVisible()

  // Leave shows by itself, without the kind.
  const leave = await t.qa.call('POST', '/leave', { type: 'Sick', startDate: today(), endDate: today() })
  await t.lead.call('POST', `/leave/${leave.id}/approve`, {})
  await expect(row.locator('.pres')).toHaveAttribute('data-state', 'leave')
  await expect(page.locator('.away-line')).toContainText('Meera is on leave, back')
  await expect(page.locator('.chat-pane')).not.toContainText(/sick/i)
  await t.qa.call('POST', `/leave/${leave.id}/cancel`)

  // Not sharing: no mark at all.
  await t.qa.call('PUT', '/presence/share', { on: false })
  await expect(row.locator('.pres')).toHaveCount(0)
  await qa.context().close()
})

test('a message: one sound, the bell, the tab title, and a desktop notification only when away', async ({ page, context }) => {
  const t = await seedTeam('alert')
  await t.dev.call('PUT', '/alerts', NEVER)
  const chat = (await t.lead.call('POST', '/conversations/direct', { memberId: t.dev.me.memberId })).id
  const say = (body: string) => t.lead.call('POST', `/conversations/${chat}/messages`, { body })
  await context.grantPermissions(['notifications'])
  await record(page)
  await signInUI(page, t.emails.dev)
  await page.getByRole('heading', { level: 1 }).click() // sound needs one press on the page
  await page.waitForTimeout(1500)
  await t.dev.call('POST', '/notifications/read-all')

  await say('the secret price'); await say('and one more')
  await expect(page.getByRole('button', { name: /^Notifications, 2 new/ })).toBeVisible()
  await expect(page).toHaveTitle(/^\(2\) /)
  await expect.poll(() => heard(page)).toEqual(['message'])
  expect(await shown(page)).toEqual([]) // the app is in front

  // The bell: newest first, open one from it.
  await page.getByRole('button', { name: /^Notifications, 2 new/ }).click()
  const bell = page.getByRole('dialog', { name: 'Notifications' })
  await expect(bell.getByRole('link', { name: /Karan Mehta sent you a message/ })).toHaveCount(2)
  await bell.getByRole('link', { name: /Karan Mehta sent you a message/ }).first().click()
  await expect(page).toHaveURL(new RegExp('c=' + chat))
  await expect(page.getByText('and one more').first()).toBeVisible()
  await expect(page).toHaveTitle(/^Messages/) // reading the chat clears the count

  // Looking at that chat: nothing sounds and nothing counts.
  await page.waitForTimeout(2600)
  await say('you are reading this')
  await expect(page.getByText('you are reading this').first()).toBeVisible()
  await page.waitForTimeout(1500)
  expect(await heard(page)).toEqual(['message'])
  await expect(page).toHaveTitle(/^Messages/)

  // In another tab: a desktop notification without the text.
  await hide(page, true)
  await say('the secret price again')
  await expect.poll(() => shown(page), { timeout: 15_000 }).toEqual(['Karan Mehta sent you a message'])
  await expect.poll(() => heard(page)).toEqual(['message', 'message'])

  // In focus: only the count.
  await t.dev.call('PUT', '/presence/mode', { mode: 'Focus', until: new Date(Date.now() + 3_600_000).toISOString() })
  await page.waitForTimeout(2600)
  await t.lead.call('POST', '/tasks', { projectId: t.project.id, title: 'Quiet one', assigneeMemberId: t.dev.me.memberId })
  await expect(page).toHaveTitle(/^\(2\) /)
  expect(await heard(page)).toHaveLength(2)
  expect(await shown(page)).toHaveLength(1)
})

test('two tabs, one sound; and the suggestion waits for a good moment', async ({ page, context }) => {
  const t = await seedTeam('tabs')
  await t.dev.call('PUT', '/alerts', NEVER)
  await record(page)
  await signInUI(page, t.emails.dev)
  await page.getByRole('heading', { level: 1 }).click()
  const second = await context.newPage()
  await record(second); await second.goto('/projects')
  await second.getByRole('heading', { level: 1 }).click()
  await page.waitForTimeout(2000)
  await expect(page.getByText('Know when someone needs you')).toBeHidden()
  await t.lead.call('POST', '/tasks', { projectId: t.project.id, title: 'Only once', assigneeMemberId: t.dev.me.memberId })
  await expect.poll(async () => [...await heard(page), ...await heard(second)]).toEqual(['task'])
  await page.waitForTimeout(1200)
  expect([...await heard(page), ...await heard(second)]).toEqual(['task'])
})

test('settings: choices are kept, work hours are for admins', async ({ page }) => {
  const t = await seedTeam('pset')
  await signInUI(page, t.emails.owner, undefined, '/settings/emails')
  await page.getByRole('radio', { name: 'My own hours' }).click()
  await expect(page.getByRole('combobox', { name: 'Quiet from' })).toBeVisible()
  await page.getByRole('checkbox', { name: 'Tasks on the desktop' }).uncheck()
  await page.getByRole('radio', { name: 'Soft' }).click()
  await page.getByRole('switch', { name: "Show others when I'm available" }).click()
  await expect(page.getByRole('switch', { name: "Show others when I'm available" })).toHaveAttribute('aria-checked', 'false')
  await page.reload()
  await expect(page.getByRole('radio', { name: 'My own hours' })).toHaveAttribute('aria-checked', 'true')
  await expect(page.getByRole('checkbox', { name: 'Tasks on the desktop' })).not.toBeChecked()
  await expect(page.getByRole('checkbox', { name: 'Tasks on the bell' })).toBeChecked()
  await expect(page.getByRole('radio', { name: 'Soft' })).toHaveAttribute('aria-checked', 'true')
  await expect(page.getByRole('switch', { name: "Show others when I'm available" })).toHaveAttribute('aria-checked', 'false')
  await page.goto('/settings/workspace')
  await page.getByRole('combobox', { name: 'Work starts' }).click()
  await page.getByRole('option', { name: /^10:00 am/ }).click()
  await expect(page.getByText('Work hours saved.')).toBeVisible()
  expect((await t.dev.call('GET', '/presence')).hours.start).toBe('10:00:00')
})
