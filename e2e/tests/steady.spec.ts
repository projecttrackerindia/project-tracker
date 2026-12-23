import { appendFileSync } from 'node:fs'
import { expect, test, type Page } from '@playwright/test'
import { Api, seedTeam, signInUI, today } from './helpers'

/* Nothing may jump. Real clicks, a slow API (400 ms), every frame measured. For each click:
   - parts that should stay (header row, menus, title, tab bars, toolbars) keep their exact place and size;
   - the page doesn't scroll by itself; the content never goes blank or fades;
   - the second time round, no grey placeholders are shown. */

const SLOW = 400
interface Look { cross?: boolean; /** Only blank content and placeholders count: Back on a phone returns to where you were in the list. */ back?: boolean; /** Messages has a low header, to leave room for the chat. On phones, pages without buttons have a lower one too. */ low?: boolean; warm?: boolean; scrolls?: boolean }

/** Runs in the page: notes the place of everything that should stay, in every frame, until stopped. */
function recorder() {
  const w = window as any
  const near = (a: number, b: number) => Math.abs(a - b) <= 0.6
  const parts = (cross: boolean) => {
    const out: Record<string, number[]> = {}
    const add = (sel: string, what = 'xywh') => document.querySelectorAll<HTMLElement>(sel).forEach((el, i) => {
      if (el.closest('.popover,.modal-back')) return
      const r = el.getBoundingClientRect(); if (!r.width && !r.height) return
      out[`${sel} #${i} ${(el.getAttribute('aria-label') ?? el.dataset.text ?? '').slice(0, 24)}`] = [what.includes('x') ? r.x : 0, what.includes('y') ? r.y : 0, what.includes('w') ? r.width : 0, what.includes('h') ? r.height : 0]
    })
    add('.hdr'); add('.brand'); add('.hdr-row .nav a'); add('.hdr-right > *'); add('.tabbar'); add('.tabbar > *'); add('.set-menu a'); add('.set-title', 'xy'); add('.hero h1, .hero-wait', 'xy'); add('#main', 'xyw')
    if (!cross) { add('.hero-actions > *'); add('.tm-tools, .work-bar, .proj-bar, .cal-bar, .s-tools', 'xyw'); add('#main .segmented button'); add('.views a'); add('.filters > :not(.clear-btn)') ; add('.cal-tools > *') }
    return out
  }
  w.__watch = (cross: boolean) => {
    const start = parts(cross), y0 = scrollY, bad = new Set<string>()
    let run = true, frames = 0, wait = 0, minY = y0, maxY = y0
    const shifts = new PerformanceObserver(l => { for (const e of l.getEntries() as any[]) for (const s of e.sources ?? []) {
      const el = (s.node?.nodeType === 1 ? s.node : s.node?.parentElement) as HTMLElement | null
      if (el?.closest('.popover,.modal-back,.toast') || (s.previousRect.y === s.currentRect.y && s.previousRect.x === s.currentRect.x)) continue
      if (el?.closest('.hdr-row, .tabbar, .set-menu') || (!cross && el?.closest('.hero h1, .tm-tools, .work-bar, .proj-bar, .cal-bar, .s-tools'))) bad.add(`layout shift ${el.className || el.tagName}: ${Math.round(s.previousRect.x)},${Math.round(s.previousRect.y)} to ${Math.round(s.currentRect.x)},${Math.round(s.currentRect.y)}`)
    } })
    shifts.observe({ type: 'layout-shift' })
    const look = () => {
      if (!run) return
      frames++
      const now = parts(cross)
      for (const k of Object.keys(start)) { const a = start[k], b = now[k]
        if (!b) { if (!cross && !/hero-actions|s-tools|filters/.test(k)) bad.add(`${k} went away`); continue }
        if (!a.every((v, i) => near(v, b[i]))) bad.add(`${k} moved ${a.map(Math.round)} to ${b.map(Math.round)}`) }
      minY = Math.min(minY, scrollY); maxY = Math.max(maxY, scrollY)
      const main = document.querySelector<HTMLElement>('#main')
      if (!main || !main.childElementCount || main.getBoundingClientRect().height < 80) bad.add('content went blank')
      else if (Number(getComputedStyle(main).opacity) < 0.98) bad.add('content faded')
      if (document.querySelector('#main .skeleton, #main [aria-busy=true], .hero-wait, #main .wait')) wait++
      requestAnimationFrame(look)
    }
    requestAnimationFrame(look)
    w.__stop = () => { run = false; shifts.disconnect(); return { bad: [...bad], frames, wait, y0, minY, maxY } }
  }
}

function tools(page: Page, tag: string) {
  const problems: string[] = []
  const note = (x: string) => { problems.push(x); if (process.env.STEADY_LOG) appendFileSync(process.env.STEADY_LOG, x + '\n') }
  const measure = async (name: string, act: () => Promise<unknown>, { cross, back, low, warm, scrolls, quick }: Look & { quick?: boolean } = {}) => {
    if (cross && scrolls) await page.evaluate(() => window.scrollTo(0, 0))
    await page.evaluate(c => (window as any).__watch(c), !!cross)
    await act()
    await page.waitForTimeout(120)
    await page.waitForFunction(() => !document.querySelector('#main .skeleton, #main [aria-busy=true], .hero-wait'), undefined, { timeout: 8000 }).catch(() => note(`${tag} ${name}: still waiting after 8 s`))
    await page.waitForTimeout(quick ? 60 : SLOW)
    const r = await page.evaluate(() => (window as any).__stop())
    for (const b of (r.bad as string[]).filter(b => !(back && / moved |layout shift/.test(b)) && !(low && /^(\.hdr #|\.hero h1|#main)/.test(b))).slice(0, 6)) note(`${tag} ${name}: ${b}`)
    if (!scrolls && (Math.abs(r.minY - r.y0) > 1 || Math.abs(r.maxY - r.y0) > 1)) note(`${tag} ${name}: scrolled from ${r.y0} (${r.minY} to ${r.maxY})`)
    if (warm && r.wait) note(`${tag} ${name}: placeholders for ${r.wait} of ${r.frames} frames on a repeat visit`)
  }
  /** Presses every tab, filter, dropdown and menu of the page that's open, and closes what opened. */
  const poke = async (where: string, warm: boolean) => {
    const sel = '#main [role=radio], #main .chip[aria-pressed], .hero-actions [aria-haspopup=menu], #main [aria-haspopup]'
    const seen = new Set<string>()
    for (let i = 0; i < await page.locator(sel).count() && i < 60; i++) {
      const el = page.locator(sel).nth(i)
      const kind = await el.evaluate((e: HTMLElement) => ({ label: (e.getAttribute('aria-label') ?? e.textContent ?? '').trim().slice(0, 40), key: e.getAttribute('role') === 'radio' || e.classList.contains('chip') ? (e.getAttribute('aria-label') ?? '') + e.textContent : e.className + (e.closest('li, tr, .tm-row, .cal-cell') ? '' : e.getAttribute('aria-label')), pop: e.hasAttribute('aria-haspopup') && e.getAttribute('role') !== 'radio', shown: !!e.offsetParent && !(e as HTMLButtonElement).disabled, form: !!e.closest('.card, .set-ctl') && e.getAttribute('role') === 'radio' }))
      if (!kind.shown || kind.form || seen.has(kind.key)) continue
      seen.add(kind.key)
      await el.evaluate(e => { const r = e.getBoundingClientRect(); if (r.top < 60 || r.bottom > innerHeight - 100 || r.left < 0 || r.right > innerWidth) e.scrollIntoView({ block: 'center', inline: 'center' }) })
      await page.waitForTimeout(50)
      await measure(`${where} › ${kind.label}`, () => el.click(), { warm, quick: kind.pop })
      if (kind.pop) await measure(`${where} › close ${kind.label}`, () => page.keyboard.press('Escape'), { warm: true, quick: true })
      else if (await el.getAttribute('aria-pressed') === 'true') await measure(`${where} › ${kind.label} off`, () => el.click(), { warm })
    }
  }
  return { problems, measure, poke }
}

async function slow(page: Page) { await page.route('**/api/**', async r => { await new Promise(f => setTimeout(f, SLOW)); await r.continue().catch(() => {}) }) }

let team: Awaited<ReturnType<typeof seedTeam>>
test.use({ trace: 'off', contextOptions: { reducedMotion: 'no-preference' } })
test.describe.configure({ timeout: 600_000 })
test.beforeAll(async () => {
  team = await seedTeam('steady')
  const { lead, owner, dev, qa, project } = team
  const day = (n: number) => { const d = new Date(today() + 'T12:00:00'); d.setDate(d.getDate() + n); return d.toISOString().slice(0, 10) }
  for (let i = 0; i < 3; i++) await lead.call('POST', '/projects', { name: `Project ${i + 1}`, goal: 'Ship it', startDate: day(-20), endDate: day([20, -3, 60][i]), memberIds: [dev.me.memberId, owner.me.memberId], hoursBudget: 40 })
  for (let i = 0; i < 24; i++) await lead.call('POST', '/tasks', { projectId: project.id, title: `Task number ${i + 1}`, assigneeMemberId: [owner, dev, qa, lead][i % 4].me.memberId, dueDate: day(i - 6) })
  await owner.call('POST', '/offices', { city: 'Chennai', stateCode: 'TN' }).catch(() => {})
  await owner.call('POST', '/teams', { name: 'Engineering' }).catch(() => {})
})

const sizes = [['1440', { width: 1440, height: 900 }], ['390', { width: 390, height: 780 }]] as const
for (const [name, viewport] of sizes) {
  const small = viewport.width < 760
  const open = async (page: Page, label: string) => {
    if (!small) return page.getByRole('navigation', { name: 'Main' }).first().getByRole('link', { name: new RegExp('^' + label) }).click()
    const bar = page.locator('.tabbar')
    if (['Home', 'Tasks', 'Messages'].includes(label)) return bar.getByRole('link', { name: new RegExp('^' + label) }).click()
    await bar.getByRole('button', { name: 'More' }).click(); await page.getByRole('menu', { name: 'More' }).getByRole('menuitem', { name: label, exact: true }).click()
  }
  const place = async (page: Page, label: string) => { await page.getByRole('button', { name: small ? 'More' : 'Your menu', exact: true }).click(); await page.getByRole('menuitem', { name: label }).click() }

  test(`moving around never jumps, ${name}`, async ({ page }) => {
    await page.setViewportSize(viewport); await page.addInitScript(recorder)
    await signInUI(page, team.emails.owner); await page.waitForTimeout(2500); await slow(page)
    const { problems, measure, poke } = tools(page, name)
    for (const warm of [false, true]) {
      const t = warm ? 'again' : 'first'
      for (const l of ['My work', 'Projects', 'Tasks', 'Calendar', 'Time', 'Messages', 'Report', 'Home']) {
        await measure(`${t} ${l}`, () => open(page, l), { cross: true, low: /Messages|Report/.test(l) || (small && warm && l === 'My work'), warm, scrolls: true })
        if (l !== 'Messages' && l !== 'Home') await poke(`${t} ${l}`, warm)
      }
      for (const l of ['Leave & time off', 'Holidays & festivals', 'Org chart', 'Notifications', 'Help & support']) {
        await measure(`${t} ${l}`, () => place(page, l), { cross: true, low: small, warm, scrolls: true })
        await poke(`${t} ${l}`, warm)
      }
    }
    expect(problems.join('\n')).toBe('')
  })

  test(`settings never jump, ${name}`, async ({ page }) => {
    await page.setViewportSize(viewport); await page.addInitScript(recorder)
    await signInUI(page, team.emails.owner); await page.waitForTimeout(2500); await slow(page)
    const { problems, measure, poke } = tools(page, name)
    await place(page, 'Settings'); await expect(page.getByRole('navigation', { name: 'Settings sections' })).toBeVisible(); await page.waitForTimeout(1500)
    const links = page.getByRole('navigation', { name: 'Settings sections' }).getByRole('link')
    const labels = (await links.evaluateAll(a => a.filter(x => /^\/settings\//.test(x.getAttribute('href')!)).map(x => x.getAttribute('href')!)))
    for (const warm of [false, true]) for (const href of labels) {
      const t = warm ? 'again' : 'first'
      if (!small) await page.evaluate(() => window.scrollTo(0, 120))
      // The data was fetched when Settings opened, so even a first visit shows no placeholders.
      await measure(`${t} ${href}`, () => page.locator(`.set-menu a[href="${href}"], .set-list a[href="${href}"]`).click(), { cross: true, back: small, warm: true, scrolls: small })
      await poke(`${t} ${href}`, warm)
      if (small) await measure(`${t} ${href} back`, () => page.locator('.hero .back').click(), { cross: true, back: true, warm: true, scrolls: true })
    }
    expect(problems.join('\n')).toBe('')
  })
}

test('the back button returns to where you were', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 500 })
  await signInUI(page, team.emails.owner); await slow(page)
  await page.getByRole('navigation', { name: 'Main' }).first().getByRole('link', { name: 'Tasks' }).click()
  await page.getByText('Task number 20').first().scrollIntoViewIfNeeded()
  await page.mouse.wheel(0, 200); await page.waitForTimeout(300)
  const y = await page.evaluate(() => scrollY); expect(y).toBeGreaterThan(200)
  await page.getByRole('link', { name: /^Task number 20/ }).click()
  await expect(page.locator('.hero h1')).toHaveText('Task number 20'); expect(await page.evaluate(() => scrollY)).toBe(0)
  await page.goBack()
  await expect(page.getByRole('link', { name: /^Task number 20/ })).toBeVisible(); expect(await page.evaluate(() => scrollY)).toBe(y)
  await page.waitForTimeout(700); expect(await page.evaluate(() => scrollY)).toBe(y)
})

test('the owner admin panel never jumps', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 }); await page.addInitScript(recorder)
  await Api.signUp('boss@e2e.test', 'Boss', 'Head office').catch(() => {})
  await signInUI(page, 'boss@e2e.test'); await slow(page)
  const { problems, measure } = tools(page, 'admin')
  const ready = Promise.all(['settings', 'meet', 'audit', 'payments', 'privacy-requests', 'users?q=', 'workspaces?q='].map(x => page.waitForResponse(r => r.url().includes('/platform/' + x))))
  await page.getByRole('button', { name: 'Your menu' }).click(); await page.getByRole('menuitem', { name: 'Owner admin panel' }).click()
  await expect(page.getByRole('navigation', { name: 'Admin sections' })).toBeVisible(); await ready; await page.waitForTimeout(300)
  for (const warm of [false, true]) for (const l of ['Workspaces', 'People', 'Payments', 'Privacy requests', 'Controls', 'Activity', 'Overview']) {
    await page.evaluate(() => window.scrollTo(0, 120))
    await measure(`${warm ? 'again' : 'first'} ${l}`, () => page.getByRole('navigation', { name: 'Admin sections' }).getByRole('link', { name: l }).click(), { cross: true, warm: true })
  }
  expect(problems.join('\n')).toBe('')
})
