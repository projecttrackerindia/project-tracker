// A lived-in workspace shaped like a real imported one: 4 people (three invited), 30 projects, long stage plans that share a title, no hours, no budgets.
// Next to it an empty one. Usage: UI_DIR=… API_URL=… APP_URL=… DB=… node lived.mjs → real.json, empty.json
import { chromium } from '@playwright/test'
import pg from 'pg'
import fs from 'node:fs'
const OUT = process.env.UI_DIR ?? '/tmp/ui'; fs.mkdirSync(OUT, { recursive: true })
const API = (process.env.API_URL ?? 'http://localhost:5081') + '/api', APP = process.env.APP_URL ?? 'http://localhost:5174'
const pool = new pg.Pool({ host: 'localhost', port: 5432, database: process.env.DB ?? 'project_tracker_e2e', user: 'postgres', password: 'postgres', max: 2 })
const tag = Date.now().toString(36)
const post = async (path, body, token) => { const r = await fetch(API + path, { method: 'POST', headers: { 'content-type': 'application/json', ...(token ? { authorization: 'Bearer ' + token } : {}) }, body: JSON.stringify(body) }); if (!r.ok) throw new Error(path + ' ' + r.status + ' ' + await r.text()); const t = await r.text(); return t ? JSON.parse(t) : null }
const code = async (email, after) => { for (let i = 0; i < 100; i++) { const r = await pool.query(`select "HtmlBody","CreatedAt" from "OutboxEmails" where "To"=$1 and "Subject" like '%code%' order by "CreatedAt" desc limit 1`, [email]); if (r.rows[0] && +new Date(r.rows[0].CreatedAt) > after) return /letter-spacing:8px">(\d{6})</.exec(r.rows[0].HtmlBody)[1]; await new Promise(r => setTimeout(r, 200)) } throw new Error('no code') }
const login = async (email, extra = {}) => { const t = Date.now() - 50; await post('/auth/start', { email }); const s = await post('/auth/verify', { email, code: await code(email, t), ...extra }); return { t: s.accessToken, id: s.me.memberId, ws: s.me.workspaceId, email } }
const day = n => new Date(Date.now() + n * 864e5 + 198e5).toISOString().slice(0, 10)
const real = await login(`real.${tag}@e2e.test`, { name: 'Ravi Teja Kolluri', workspaceName: 'Bluewave Labs', acceptTerms: true })
const empty = await login(`empty.${tag}@e2e.test`, { name: 'Nisha Verma', workspaceName: 'New Studio', acceptTerms: true })
await post('/members/invite', { emails: ['padmavathi', 'suresh.k', 'lakshmi'].map(x => `${x}.${tag}@e2e.test`), role: 'Member', reportsToMemberId: real.id }, real.t)
const invited = ['Padmavathi Chandrasekaran', 'Suresh Kumar', 'Lakshmi N']
await pool.query(`update "Users" u set "Name" = case when u."Email" like 'padma%' then $1 when u."Email" like 'suresh%' then $2 else $3 end where u."Email" like '%.${tag}@e2e.test' and u."Name" = ''`, invited).catch(e => console.log(String(e)))
const people = (await pool.query(`select m."Id" from "Members" m where m."WorkspaceId" = $1 order by m."CreatedAt"`, [real.ws]).catch(() => ({ rows: [] }))).rows.map(r => r.Id)
const who = i => people[i % Math.max(1, people.length)] ?? real.id
const names = ['Hospital information portal', 'Lab reports app', 'Vendor KYC automation', 'Diagnostics CRM', 'Pharmacy stock sync', 'Teleconsult web', 'Claims reconciliation for the northern region partners', 'Patient reminders', 'Staff roster', 'Website', 'Data warehouse', 'Payments gateway switch', 'Ambulance tracking', 'Insurance API integration', 'Doctor onboarding', 'Mobile app', 'Invoice OCR', 'Call centre dashboard', 'Corporate wellness', 'Audit readiness 2027', 'Marketing site', 'Blood bank locator', 'Radiology viewer', 'Home care visits', 'Training portal', 'Procurement', 'Loan origination', 'Subscription billing', 'Security review', 'Partner APIs']
const colors = ['#CDBEFF', '#8DE5BE', '#FFD54A', '#FF8A65', '#F7A8D0', '#A8D5F7']
const P = []
for (let i = 0; i < names.length; i++) {
  const p = await post('/projects', { name: names[i], goal: i % 3 ? '' : 'Brought over from the earlier tool', color: colors[i % 6], startDate: i % 4 === 3 ? null : day(-120 + i * 3), endDate: i % 4 === 3 ? null : i < 9 ? day(-40 + i * 4) : day(20 + i * 6), hoursBudget: null, leadMemberId: real.id, memberIds: people, createChat: true }, real.t)
  P.push(p); if (i >= 26) continue
  const plan = await post('/tasks', { projectId: p.id, title: 'Project stages', description: 'The stage plan from the earlier Project Tracker.', assigneeMemberId: who(i), priority: 'Normal', startDate: day(-100 + i * 4), dueDate: day(i % 5 ? -20 + i * 5 : 60 + i * 3) }, real.t)
  const steps = ['Discovery', 'Design', 'Build', 'Testing', 'Launch', 'Handover']
  for (let s = 0; s < steps.length; s++) {
    const a = new Date(Date.now() + (-100 + i * 4 + s * 25) * 864e5), z = new Date(+a + 24 * 864e5), f = d => `${d.getUTCDate()} ${['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'][d.getUTCMonth()]} ${d.getUTCFullYear()}`
    const c = await post(`/tasks/${plan.id}/checklist`, { text: `${steps[s]} (${f(a)} to ${f(z)})${s % 2 ? '' : ', ' + invited[(i + s) % 3]}` }, real.t)
    if (s < 3) await fetch(`${API}/checklist/${c.id}`, { method: 'PATCH', headers: { 'content-type': 'application/json', authorization: 'Bearer ' + real.t }, body: '{"done":true}' })
  }
  if (i % 4 === 0) await post('/tasks', { projectId: p.id, title: 'Project notes', description: 'A longer description of the project that did not fit in its goal. '.repeat(6) }, real.t)
}
// Most plans were finished long ago; a few still run.
await pool.query(`update "Tasks" set "Status" = 3, "CompletedAt" = now() - interval '30 days' where "WorkspaceId" = $1 and "Title" = 'Project stages' and "ProjectId" = any($2)`, [real.ws, P.slice(6, 18).map(p => p.id)])
await pool.query(`update "Tasks" t set "CreatedAt" = p."CreatedAt" from "Projects" p where p."Id" = t."ProjectId" and t."WorkspaceId" = $1`, [real.ws])
const small = ['Fix login on older Android', 'Send revised quote', 'Upload lab price list', 'Check SMS delivery', 'Renew SSL certificate']
for (let i = 0; i < small.length; i++) await post('/tasks', { projectId: P[i * 3].id, title: small[i], assigneeMemberId: who(i), startDate: i % 2 ? day(i - 3) : null, dueDate: i === 4 ? null : day(i * 3 - 3), priority: i === 1 ? 'High' : 'Normal' }, real.t)
fs.writeFileSync(OUT + '/real-ids.json', JSON.stringify({ email: { real: real.email, empty: empty.email }, projects: P.map(p => p.id), plan: (await pool.query(`select "Id" from "Tasks" where "WorkspaceId" = $1 and "Title" = 'Project stages' and "Status" <> 3 limit 1`, [real.ws])).rows[0].Id, ws: real.ws }))
const b = await chromium.launch({ args: ['--no-sandbox'], ...(process.env.CHROME_PATH ? { executablePath: process.env.CHROME_PATH } : {}) })
for (const [k, u] of Object.entries({ real, empty })) {
  const c = await b.newContext({ viewport: { width: 1366, height: 577 } }), p = await c.newPage(); p.setDefaultTimeout(90000)
  await p.goto(APP + '/sign-in'); await p.getByLabel('Work email').fill(u.email); const t = Date.now() - 50
  await p.getByRole('button', { name: 'Email me a code' }).click(); await p.getByLabel('6-digit code').fill(await code(u.email, t)); await p.getByRole('button', { name: 'Sign in' }).click()
  await p.locator('header.hdr').waitFor(); await c.storageState({ path: `${OUT}/${k}.json` }); await c.close()
}
await b.close(); await pool.end(); console.log('ready')
