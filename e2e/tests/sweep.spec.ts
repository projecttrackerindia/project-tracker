import AxeBuilder from '@axe-core/playwright'
import { expect, test, type Page } from '@playwright/test'
import fs from 'node:fs'
import { Api, seedTeam, signInUI, uniqueEmail } from './helpers'

// Visits every screen as an admin with data, and as a brand-new empty workspace, at desktop and phone sizes.
// Fails on console errors, sideways scrolling, or serious accessibility problems; saves a screenshot of each.
const ROUTES = ['/', '/welcome', '/my-work', '/projects', '/tasks', '/tasks?mine=1', '/board', '/settings/statuses', '/late', '/calendar', '/calendar?view=week', '/calendar?view=agenda', '/tasks/new', '/projects/new', '/time', '/time?tab=team', '/time/review',
  '/messages', '/report', '/notifications', '/leave', '/org', '/holidays', '/settings', '/settings/team', '/settings/offices',
  '/settings/report', '/settings/profile', '/settings/privacy', '/assistant', '/assistant?do=ask', '/assistant?do=plan', '/assistant?do=notes', '/assistant?do=risks', '/assistant?do=hours', '/help', '/legal/privacy', '/legal/terms', '/does-not-exist']

type Finding = { route: string; size: string; kind: string; detail: string }
const findings: Finding[] = []
fs.mkdirSync('sweep', { recursive: true })

async function visit(page: Page, who: string, route: string, size: string) {
  const errors: string[] = []
  page.removeAllListeners('console'); page.removeAllListeners('pageerror')
  page.on('console', m => { if (m.type() === 'error' && !/negotiation|status of 401/.test(m.text())) errors.push(m.text()) })
  page.on('pageerror', e => errors.push(String(e)))
  await page.goto(route)
  await page.locator('main, #main').first().waitFor({ timeout: 10000 }).catch(() => {})
  await page.waitForFunction(() => !document.querySelector('[aria-busy="true"]'), undefined, { timeout: 8000 }).catch(() => {})
  await page.waitForTimeout(500)
  await page.screenshot({ path: `sweep/${who}-${size}${route.replace(/[/?=&]+/g, '_') || '_home'}.png`, fullPage: true })
  for (const e of errors) findings.push({ route, size, kind: 'console', detail: e.slice(0, 300) })
  // Compare with the real screen width: a phone browser zooms out to fit, which would hide the problem.
  const screen = page.viewportSize()!.width
  const overflow = await page.evaluate(w => Math.max(document.documentElement.scrollWidth, window.innerWidth) - w, screen)
  if (overflow > 1) {
    const culprits = await page.evaluate(w => [...document.querySelectorAll('body *')].filter(el => el.getBoundingClientRect().right > w + 1)
      .slice(0, 3).map(el => `${el.tagName.toLowerCase()}.${(el as HTMLElement).className}`.slice(0, 80)), screen)
    findings.push({ route, size, kind: 'overflow', detail: `${overflow}px wider than the screen: ${culprits.join(', ')}` })
  }
  // Text that spills out of its box, or is squeezed into a sliver: easy to miss, because the page itself still fits.
  const squeezed = await page.evaluate(() => [...document.querySelectorAll<HTMLElement>('main *, header *, nav *')].filter(el => {
    const own = [...el.childNodes].filter(n => n.nodeType === 3).map(n => n.textContent!.trim()).join('')
    if (own.length < 3 || el.closest('svg, option, .sr-only, .hide-phone, .cal')) return false
    const box = el.getBoundingClientRect(), css = getComputedStyle(el)
    if (!box.width || css.display === 'inline') return false
    const spills = css.overflowX === 'visible' && el.scrollWidth > el.clientWidth + 2
    const sliver = own.length > 5 && el.clientWidth < 48 && box.height > parseFloat(css.lineHeight) * 2.5
    return spills || sliver
  }).slice(0, 4).map(el => `${el.tagName.toLowerCase()}.${el.className} “${el.textContent!.trim().slice(0, 40)}”`))
  for (const d of squeezed) findings.push({ route, size, kind: 'text', detail: d })
  const old = await page.evaluate(() => [...document.querySelectorAll('select, details, input[type=date], input[type=time], input[type=number], input[type=month]')].map(e => e.outerHTML.slice(0, 90)))
  for (const d of old.slice(0, 3)) findings.push({ route, size, kind: 'browser control', detail: d })
  const shift = await page.evaluate(() => (window as unknown as { __cls?: number }).__cls ?? 0)
  if (shift > 0.1) findings.push({ route, size, kind: 'jumps', detail: `things moved while loading (score ${shift.toFixed(2)})` })
  const axe = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa']).analyze()
  for (const v of axe.violations.filter(v => v.impact === 'serious' || v.impact === 'critical'))
    findings.push({ route, size, kind: `a11y:${v.id}`, detail: `${v.help} — ${v.nodes.slice(0, 3).map(n => n.target.join(' ')).join(' | ')}` })
}

/** Adds up how much a page moves by itself while it loads. */
const watchShift = (page: Page) => page.addInitScript(() => {
  const w = window as unknown as { __cls: number }; w.__cls = 0
  new PerformanceObserver(l => { for (const e of l.getEntries() as unknown as { value: number; hadRecentInput: boolean }[]) if (!e.hadRecentInput) w.__cls += e.value }).observe({ type: 'layout-shift', buffered: true })
})

test.describe.configure({ mode: 'serial' })

test('sweep: admin with data', async ({ page, browser }) => {
  test.setTimeout(900_000)
  const t = await seedTeam('sweep')
  await t.owner.call('PUT', '/ai/enabled', { enabled: true, understood: true })
  await t.dev.call('POST', '/time', { taskId: t.task.id, date: new Date().toISOString().slice(0, 10), hours: 4, note: 'Sync queue' })
  await t.lead.call('POST', `/tasks/${t.task.id}/comments`, { body: 'Looks good @Arjun' })
  // Long names, as real teams write them.
  await t.lead.call('POST', '/tasks', { projectId: t.project.id, title: 'Reconcile settlement reports with the payment partner before month end', priority: 'High', dueDate: '2020-01-01', assigneeMemberId: t.lead.me.memberId })
  await t.lead.call('POST', '/projects', { name: 'International partner onboarding and compliance', goal: 'Launch with ten partners', color: '#8DE5BE', leadMemberId: t.lead.me.memberId, memberIds: [], createChat: true })
  const chat = (await t.lead.call<any[]>('GET', '/conversations'))[0]
  for (let i = 1; i <= 12; i++) await t.lead.call('POST', `/conversations/${chat.id}/messages`, { body: `Update ${i}: the settlement file from the partner has arrived and I am checking it now.` })
  await watchShift(page)
  await signInUI(page, t.emails.lead)
  for (const r of ROUTES) await visit(page, 'lead', r, 'desktop')
  const phone = await (await browser.newContext({ viewport: { width: 360, height: 740 }, isMobile: true, hasTouch: true, storageState: await page.context().storageState() })).newPage()
  await watchShift(phone); await phone.goto('/'); await phone.locator('header.hdr').waitFor()
  for (const r of [...ROUTES, `/tasks/${t.task.id}`, `/messages?c=${chat.id}`, `/tasks?project=${t.project.id}`]) await visit(phone, 'lead', r, 'phone')
  const guest = await (await browser.newContext({ viewport: { width: 360, height: 740 }, isMobile: true, hasTouch: true })).newPage()
  for (const r of ['/sign-in', '/sign-up']) await visit(guest, 'guest', r, 'phone')
  await page.goto(`/tasks/${t.task.id}`); await visit(page, 'lead', `/tasks/${t.task.id}`, 'desktop')
})

test('sweep: brand-new empty workspace', async ({ page }) => {
  test.setTimeout(300_000)
  const email = uniqueEmail('empty')
  await Api.signUp(email, 'Empty Owner', 'Empty Co')
  await watchShift(page)
  await signInUI(page, email)
  for (const r of ['/', '/my-work', '/projects', '/tasks', '/board', '/calendar', '/time', '/messages', '/report', '/notifications', '/leave', '/org']) await visit(page, 'empty', r, 'desktop')
})

test.afterAll(() => {
  fs.writeFileSync('sweep/findings.json', JSON.stringify(findings, null, 2))
  console.log(`\nSWEEP FINDINGS (${findings.length}):\n` + findings.map(f => `- [${f.size}] ${f.route} ${f.kind}: ${f.detail}`).join('\n'))
})

test('sweep: no findings', () => {
  expect(findings, 'see sweep/findings.json').toEqual([])
})
