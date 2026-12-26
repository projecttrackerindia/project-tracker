import { expect, type Browser, type Page } from '@playwright/test'
import { createHash, randomBytes } from 'node:crypto'
import pg from 'pg'

const DB = process.env.E2E_DATABASE ?? 'Host=localhost;Port=5432;Database=project_tracker_e2e;Username=postgres;Password=postgres'
const cs = Object.fromEntries(DB.split(';').filter(Boolean).map(kv => kv.split('=').map(x => x.trim())).map(([k, v]) => [k.toLowerCase(), v]))
const pool = new pg.Pool({ host: cs.host, port: Number(cs.port ?? 5432), database: cs.database, user: cs.username, password: cs.password, max: 2 })
export const API = (process.env.API_URL ?? 'http://localhost:5081') + '/api'

/** For what can't be waited for in a test, such as a week going by. */
export const sql = (text: string, values: unknown[]) => pool.query(text, values)

let n = 0
/** A unique email for this run, so tests never collide. */
export const uniqueEmail = (who: string) => `${who}.${Date.now().toString(36)}${(n++).toString(36)}@e2e.test`

/** The time of the newest sign-in email so far, to wait for a newer one after asking for a code. */
export async function lastCodeAt(email: string): Promise<number> {
  const r = await pool.query(`select max("CreatedAt") as t from "OutboxEmails" where "To" = $1 and "Subject" like '%code%'`, [email])
  return r.rows[0]?.t ? new Date(r.rows[0].t).getTime() : 0
}

/** Reads the newest sign-in code from the email outbox (emails are not sent in tests; workers are off). */
export async function codeFor(email: string, after = 0): Promise<string> {
  for (let i = 0; i < 50; i++) {
    const r = await pool.query(`select "HtmlBody", "CreatedAt" from "OutboxEmails" where "To" = $1 and "Subject" like '%code%' order by "CreatedAt" desc limit 1`, [email])
    const row = r.rows[0]
    if (row && new Date(row.CreatedAt).getTime() > after) {
      const m = /letter-spacing:8px">([A-Z0-9-]{6,11})</.exec(row.HtmlBody)
      if (m) return m[1]
    }
    await new Promise(res => setTimeout(res, 200))
  }
  throw new Error('No sign-in code for ' + email)
}

/** The "Stop emails about…" page linked at the foot of the newest email a person can turn off. */
export async function unsubscribeLink(email: string): Promise<string> {
  const r = await pool.query(`select "HtmlBody" from "OutboxEmails" where "To" = $1 and "UnsubscribeUrl" <> '' order by "CreatedAt" desc limit 1`, [email])
  const m = /href="[^"]*(\/unsubscribe\?t=[^"]+)"/.exec(r.rows[0]?.HtmlBody ?? '')
  if (!m) throw new Error('No unsubscribe link for ' + email)
  return m[1]
}

export async function signUpUI(page: Page, opts: { name: string; email: string; team: string }) {
  await page.goto('/sign-up')
  await page.getByLabel('Your name').fill(opts.name)
  await page.getByLabel('Work email').fill(opts.email)
  await page.getByLabel('Team or company name').fill(opts.team)
  await page.getByRole('checkbox').check()
  const t = await lastCodeAt(opts.email)
  await page.getByRole('button', { name: 'Email me a code' }).click()
  await page.getByLabel('6-digit code').fill(await codeFor(opts.email, t))
  await page.getByRole('button', { name: 'Create my workspace' }).click()
  await expect(page).toHaveURL(/\/welcome$/)
}

export async function signInUI(page: Page, email: string, name?: string, next = '/') {
  await page.goto('/sign-in' + (next !== '/' ? `?next=${encodeURIComponent(next)}` : ''))
  await page.getByLabel('Work email').fill(email)
  const t = await lastCodeAt(email)
  await page.getByRole('button', { name: 'Email me a code' }).click()
  await page.getByLabel('6-digit code').fill(await codeFor(email, t))
  await page.getByRole('button', { name: 'Sign in' }).click()
  // Someone who was invited and isn't anywhere yet says yes first.
  const join = page.getByRole('button', { name: 'Join', exact: true })
  await expect(join.or(page.locator('header.hdr')).first()).toBeVisible()
  if (await join.isVisible()) {
    if (await page.getByLabel('Your name').isVisible()) await page.getByLabel('Your name').fill(name ?? 'New Person')
    await join.click()
  }
  await expect(page.locator('header.hdr')).toBeVisible()
}

/** API session for fast setup (same endpoints the app uses). */
export class Api {
  constructor(public token: string, public me: { memberId: string; workspaceId: string; name: string }) {}
  static async login(email: string, extra: Record<string, unknown> = {}) {
    const t = await lastCodeAt(email)
    // A browser of its own each time: a code works only where it was asked for.
    const headers = { 'content-type': 'application/json', cookie: `pt_browser=${randomBytes(32).toString('base64url')}` }
    const send = async (path: string, body: unknown) => { const r = await fetch(`${API}/auth/${path}`, { method: 'POST', headers, body: JSON.stringify(body) }); if (!r.ok) throw new Error(`${path} ${r.status} ${await r.text()}`); return r }
    await send('start', { email })
    let s = await (await send('verify', { email, code: await codeFor(email, t), ...extra })).json()
    // Someone who was invited and isn't anywhere yet says yes.
    if (s.ticket && !s.secondStep) s = await (await send('join', { ticket: s.ticket, id: s.invitations[0].id, name: extra.name })).json()
    return new Api(s.accessToken, s.me)
  }
  static signUp(email: string, name: string, team: string) { return Api.login(email, { name, workspaceName: team, acceptTerms: true }) }
  async call<T = any>(method: string, path: string, body?: unknown): Promise<T> {
    const r = await fetch(API + path, { method, headers: { authorization: `Bearer ${this.token}`, ...(body !== undefined ? { 'content-type': 'application/json' } : {}) }, body: body !== undefined ? JSON.stringify(body) : undefined })
    if (!r.ok) throw new Error(`${method} ${path} → ${r.status} ${await r.text()}`)
    const text = await r.text()
    return (text ? JSON.parse(text) : undefined) as T
  }
}

/** A small company: owner, a lead and two members, with a project and tasks. Returns API sessions and ids. */
export async function seedTeam(tag = 'acme') {
  const ownerEmail = uniqueEmail(`${tag}-owner`)
  const owner = await Api.signUp(ownerEmail, 'Ananya Rao', `Team ${tag}`)
  const emails = { lead: uniqueEmail(`${tag}-lead`), dev: uniqueEmail(`${tag}-dev`), qa: uniqueEmail(`${tag}-qa`) }
  await owner.call('POST', '/members/invite', { emails: [emails.lead], role: 'Lead', reportsToMemberId: owner.me.memberId })
  const lead = await Api.login(emails.lead, { name: 'Karan Mehta' })
  await owner.call('POST', '/members/invite', { emails: [emails.dev, emails.qa], role: 'Member', reportsToMemberId: lead.me.memberId })
  const dev = await Api.login(emails.dev, { name: 'Arjun Singh' })
  const qa = await Api.login(emails.qa, { name: 'Meera Iyer' })
  const project = await lead.call('POST', '/projects', { name: 'Mobile app', memberIds: [dev.me.memberId, qa.me.memberId], hoursBudget: 100 })
  const task = await lead.call('POST', '/tasks', { projectId: project.id, title: 'Offline cart sync', assigneeMemberId: dev.me.memberId, priority: 'High', estimateHours: 8 })
  // Nobody joined this week: that week has a smaller target.
  await sql(`update "Members" set "CreatedAt" = "CreatedAt" - interval '60 days' where "WorkspaceId" = $1`, [owner.me.workspaceId])
  return { owner, lead, dev, qa, emails: { owner: ownerEmail, ...emails }, project, task }
}

/** Opens a second, separate browser session (another person). */
export async function newPerson(browser: Browser) {
  const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 } })
  return ctx.newPage()
}

export function today() {
  const d = new Date(); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}
export function mondayOf(dateIso = today()) {
  const d = new Date(dateIso + 'T00:00:00'); d.setDate(d.getDate() - ((d.getDay() + 6) % 7))
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}

const OWNER = 'boss@e2e.test' // Platform__Admins in playwright.config.ts
/** A one-time key for the owner's sign-in, as deploy/side-by-side/owner-key.sh makes it. Earlier passkeys are forgotten: each test brings its own. */
export async function ownerKey(): Promise<string> {
  const key = 'ABCD' + randomBytes(8).toString('hex').toUpperCase()
  await sql('delete from "OwnerPasskey"', []); await sql('delete from "OwnerRecoveryCode"', [])
  await sql(`insert into "PlatformSettings" ("Key", "Value") values ('owner.setup', $1) on conflict ("Key") do update set "Value" = $1`,
    [`${createHash('sha256').update(key).digest('hex').toUpperCase()}|${Math.floor(Date.now() / 1000) + 900}`])
  return key.match(/.{4}/g)!.join('-')
}
/** A passkey in this browser that says yes by itself, like Windows Hello with a finger on it. */
export async function softPasskey(page: Page) {
  const cdp = await page.context().newCDPSession(page)
  await cdp.send('WebAuthn.enable')
  const { authenticatorId } = await cdp.send('WebAuthn.addVirtualAuthenticator', { options: { protocol: 'ctap2', transport: 'internal', hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true } })
  return { deny: (no: boolean) => cdp.send('WebAuthn.setUserVerified', { authenticatorId, isUserVerified: !no }) }
}
/** The emailed code only, as the owner. */
export async function ownerCode(page: Page) {
  await page.goto('/owner')
  await page.getByLabel('Work email').fill(OWNER)
  const t = await lastCodeAt(OWNER)
  await page.getByRole('button', { name: 'Email me a code' }).click()
  await page.getByLabel('6-digit code').fill(await codeFor(OWNER, t))
  await page.getByRole('button', { name: 'Sign in' }).click()
}
/** Into the owner's console, all the way. */
export async function ownerIn(page: Page, path = '/admin') {
  await softPasskey(page); const key = await ownerKey()
  await ownerCode(page)
  await page.getByLabel('The key it prints').fill(key); await page.getByRole('button', { name: 'Go on' }).click()
  await page.getByRole('button', { name: 'Add a passkey' }).click()
  await page.getByRole('button', { name: 'I have saved them' }).click()
  await expect(page.getByRole('navigation', { name: 'Owner console' }).or(page.getByRole('combobox', { name: 'Section' })).first()).toBeVisible()
  if (path !== '/admin') await page.goto(path)
}
