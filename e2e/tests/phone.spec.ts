import { createDecipheriv, randomBytes } from 'node:crypto'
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

test('phone: a chat far down the list opens on its messages, and Back returns to the same place', async ({ page }) => {
  const t = await seedTeam('phonelong')
  for (let i = 1; i <= 25; i++) await t.owner.call('POST', '/projects', { name: `Client work ${String(i).padStart(2, '0')}`, memberIds: [] })
  const first = (await t.owner.call<any[]>('GET', '/conversations')).find(c => c.title === 'Client work 01')
  for (let i = 1; i <= 15; i++) await t.owner.call('POST', `/conversations/${first.id}/messages`, { body: `Note ${i} about the release` })
  await signInUI(page, t.emails.owner)
  await page.goto('/messages')
  const row = page.locator('button.convo', { hasText: 'Client work' }).last()
  const onTop = async () => {
    await expect.poll(() => page.evaluate(() => scrollY)).toBe(0)
    await expect(page.getByPlaceholder(/^Message /)).toBeInViewport()
    await expect(page.locator('.pane-head').first()).toBeInViewport({ ratio: 1 })
    expect(await page.evaluate(() => document.documentElement.scrollHeight - innerHeight)).toBeLessThanOrEqual(1) // nothing below the chat to get lost in
  }
  await page.evaluate(() => { // every painted frame counts: an open chat is never shown partway down, not even for a moment
    const w = window as any; w.lost = 0
    const look = () => { if (document.querySelector('.msgr.fit') && scrollY > 0) w.lost++; requestAnimationFrame(look) }; look()
  })
  await row.scrollIntoViewIfNeeded(); await page.waitForTimeout(200)
  const y = await page.evaluate(() => scrollY); expect(y).toBeGreaterThan(300)
  await row.click(); await onTop()
  await page.getByRole('button', { name: /All chats/ }).click()
  await expect(row).toBeInViewport(); expect(Math.abs(await page.evaluate(() => scrollY) - y)).toBeLessThan(3)
  await row.click(); await onTop()
  await page.goBack(); await expect(row).toBeInViewport()
  await page.goForward(); await onTop()
  expect(await page.evaluate(() => (window as any).lost)).toBe(0)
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
  await expect(page.locator('[data-festival] svg').first()).toBeVisible(); await fits('festival')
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

test('phone app: a download goes to the phone, Back closes and goes back, and nothing is for sale', async ({ page }) => {
  // Stands in for the native shell (mobile/), which puts the same object into the page.
  await page.addInitScript(() => {
    const w = window as any, parts: Record<string, string[]> = {}
    w.did = []
    w.Capacitor = { isNativePlatform: () => true, Plugins: {
      App: { addListener: async (_: string, fn: any) => { w.pressBack = () => fn({ canGoBack: history.length > 1 }) }, minimizeApp: async () => { w.did.push('left') } },
      Filesystem: { rmdir: async () => { throw new Error('no folder yet') }, writeFile: async (o: any) => { parts[o.path] = [o.data] }, appendFile: async (o: any) => { parts[o.path].push(o.data) }, getUri: async (o: any) => ({ uri: 'file:///cache/' + o.path }) },
      Share: { share: async (o: any) => { const u = o.files[0]; w.did.push(u); w.text = parts[u.replace('file:///cache/', '')].map((p: string) => atob(p)).join(''); throw new Error('Share canceled') } },
    } }
  })
  const t = await seedTeam('phoneapp')
  await signInUI(page, t.emails.owner)
  const did = () => page.evaluate(() => (window as any).did as string[]), back = () => page.evaluate(() => (window as any).pressBack())

  await page.goto(`/board?project=${t.project.id}`)
  await page.getByRole('button', { name: 'More for this project' }).click()
  await page.getByRole('menuitem', { name: 'Download tasks' }).click()
  await expect(page.getByRole('dialog')).toBeVisible()
  await back()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  expect(new URL(page.url()).pathname).toBe('/board')
  await page.evaluate(async () => { const m = await import('/src/phone.ts' as string); await m.handOver(new Blob(['a'.repeat(4_000_000) + 'end']), 'plan: v1.txt') })
  expect(await did()).toEqual(['file:///cache/shared/plan_ v1.txt'])
  expect(await page.evaluate(() => { const s = (window as any).text as string; return [s.length, s.slice(-3)] })).toEqual([4_000_003, 'end'])

  await page.goto('/settings/billing')
  await expect(page.getByText('4 people', { exact: true })).toBeVisible()
  await expect(page.getByText("Plans can't be changed in this app.")).toBeVisible()
  await expect(page.locator('.plan-price')).toHaveCount(0)
  await expect(page.getByRole('link', { name: 'Email support' })).toHaveCount(0)

  await page.goto('/')
  await expect(page.getByRole('navigation', { name: 'Main' }).last()).toBeVisible()
  await back()
  await expect.poll(did).toContain('left')
})

test('phone app: notifications are asked for, arrive sealed, and a press opens the chat', async ({ page }) => {
  const token = 'e2e' + randomBytes(12).toString('hex'), key = randomBytes(32)
  await page.addInitScript(([token, key]) => {
    const w = window as any, hears: Record<string, any> = {}
    w.may = sessionStorage.may ?? 'default'; w.cleared = []; w.press = (link: string) => hears.open({ link }); w.came = () => hears.came({})
    const may = async () => ({ permission: w.may })
    w.Capacitor = { isNativePlatform: () => true, Plugins: { App: { addListener: async () => {} }, Alerts: {
      state: may, ask: () => { w.may = sessionStorage.may = 'granted'; return may() }, register: async (o: any) => { if (!o.appId || !o.sender) throw new Error('No Firebase'); return { token, key } }, forget: async () => { w.forgot = true },
      clear: async (o: any) => { w.cleared.push(o.link ?? 'all') }, openSettings: async () => {}, addListener: (e: string, fn: any) => { hears[e] = fn },
    } } }
  }, [token, key.toString('base64url')])
  const t = await seedTeam('phonealerts')
  const got = async () => (await (await fetch('http://localhost:5083/phones')).json() as any[]).filter(m => m.token === token)
  const read = (m: any) => { const b = Buffer.from(m.data.e, 'base64url'), d = createDecipheriv('aes-256-gcm', key, b.subarray(0, 12)); d.setAAD(Buffer.from('pt-phone-1')); d.setAuthTag(b.subarray(-16)); return JSON.parse(Buffer.concat([d.update(b.subarray(12, -16)), d.final()]).toString()) }
  await signInUI(page, t.emails.dev)
  await page.goto('/settings/emails')
  const row = page.getByRole('switch', { name: /Notifications on this phone/ })
  await expect(row).not.toBeChecked(); await row.click(); await expect(row).toBeChecked()
  await expect(page.getByText('Desktop', { exact: true })).toHaveCount(0)
  await page.getByRole('switch', { name: /Let direct messages and mentions through/ }).click() // tests also run at night and on holidays
  await page.getByRole('button', { name: 'Send a test' }).click()
  await expect.poll(async () => (await got()).length).toBe(1); expect(read((await got())[0]).kind).toBe('test')
  await page.evaluate(() => (window as any).came())
  await expect(page.getByText('It works. It also reaches you when the app is closed.')).toBeVisible()

  const chat = await t.lead.call('POST', '/conversations/direct', { memberId: t.dev.me.memberId })
  await t.lead.call('POST', `/conversations/${chat.id}/messages`, { body: 'The secret launch date is Friday' })
  await expect.poll(async () => (await got()).length).toBe(2)
  const [, sent] = await got(), note = read(sent)
  expect(note.group).toBe('messages'); expect(note.link).toBe(`/messages?c=${chat.id}`); expect(JSON.stringify(note)).not.toContain('Friday') // not on a locked screen either
  expect(Object.keys(sent).sort()).toEqual(['android', 'data', 'token']); expect(Object.keys(sent.data)).toEqual(['e'])

  await page.evaluate(() => (window as any).press('//evil.example/x')); expect(new URL(page.url()).pathname).toBe('/settings/emails')
  await page.evaluate(l => (window as any).press(l), note.link)
  await expect(page.getByText('The secret launch date is Friday')).toBeVisible()
  await expect.poll(() => page.evaluate(() => (window as any).cleared as string[])).toContain(note.link)

  // Switched off: nothing is sent to this phone any more.
  await page.goto('/settings/emails'); await expect(row).toBeChecked(); await row.click(); await expect(row).not.toBeChecked()
  await expect.poll(() => page.evaluate(() => (window as any).forgot)).toBe(true)
  await t.lead.call('POST', `/conversations/${chat.id}/messages`, { body: 'One more' }); await page.waitForTimeout(1500)
  expect((await got()).length).toBe(2)
})

test('phone: on the home screen nothing hides behind the clock, and no gap opens under the header', async ({ page }) => {
  test.setTimeout(180_000)
  const t = await seedTeam('phoneclock')
  const clock = 59 // an iPhone with the Dynamic Island
  const cdp = await page.context().newCDPSession(page)
  await cdp.send('Emulation.setSafeAreaInsetsOverride' as any, { insets: { top: clock, topMax: clock, bottom: 34, bottomMax: 34 } } as any)
  await signInUI(page, t.emails.lead)
  const chat = (await t.lead.call<any[]>('GET', '/conversations'))[0].id
  const wrong: string[] = []
  for (const path of ['/', '/my-work', '/tasks', '/projects', '/calendar', '/time', '/messages', '/report', '/assistant', '/leave', '/org', '/holidays', '/help', '/plan', '/settings', '/late', '/files', '/notifications', `/tasks/${t.task.id}`, `/tasks?project=${t.project.id}`, `/messages?c=${chat}`]) {
    await page.goto(path); await page.waitForLoadState('networkidle'); await page.waitForTimeout(250)
    const seen = await page.evaluate(clock => {
      const shown = (e: Element) => { const r = e.getBoundingClientRect(), c = getComputedStyle(e); return r.width > 0 && r.height > 0 && c.visibility !== 'hidden' && c.opacity !== '0' }
      const hidden = [...document.querySelectorAll('a, button, input, h1, h2')].filter(e => shown(e) && !e.closest('.sr-only, .skip') && !e.matches('.skip') && e.getBoundingClientRect().bottom > 0 && e.getBoundingClientRect().top < clock).map(e => (e.getAttribute('aria-label') || e.textContent || e.tagName).slice(0, 30))
      const hdr = document.querySelector('.hdr'), main = document.querySelector('.main')
      const gap = hdr && main && shown(hdr) ? Math.round(parseFloat(getComputedStyle(main).paddingTop)) : 0
      return { hidden, gap }
    }, clock)
    await expect(page.getByText("This page doesn't exist")).toHaveCount(0)
    if (seen.hidden.length) wrong.push(`${path}: behind the clock: ${seen.hidden.join(', ')}`)
    if (seen.gap > 24) wrong.push(`${path}: a ${seen.gap}px gap under the header`)
    if (process.env.LOOK) await page.screenshot({ path: `/tmp/look/clock${path.replace(/\W+/g, '-').slice(0, 14)}.png` })
  }
  // Scrolled: what goes up disappears under a plain strip, not behind the time.
  await page.goto('/'); await page.waitForLoadState('networkidle'); await page.evaluate(() => window.scrollTo(0, 260))
  expect(await page.evaluate(() => { const c = getComputedStyle(document.body, '::before'); return [c.position, c.height] })).toEqual(['fixed', `${clock}px`])
  if (process.env.LOOK) await page.screenshot({ path: '/tmp/look/clock-scrolled.png' })
  // The tallest form, with everything open, stops below the clock too.
  await page.goto('/tasks'); await page.locator('.tabbar').getByRole('button').first().click()
  const form = page.locator('.modal, .popover.sheet').first(); await expect(form).toBeVisible(); await page.waitForTimeout(300)
  await form.evaluate(e => { (e as HTMLElement).style.height = '2000px' })
  expect((await form.boundingBox())!.y).toBeGreaterThanOrEqual(clock)
  expect(wrong.join('\n')).toBe('')
})
