// Fills a workspace with realistic, invented data and saves signed-in browser states for looking at screens by hand.
// Usage (API on 5081, app on 5174): node demo.mjs   → /tmp/ui/lead.json, /tmp/ui/owner.json, /tmp/ui/dev.json
import { chromium } from '@playwright/test'
import pg from 'pg'
import fs from 'node:fs'
const BROWSER = 'pt_browser=' + 'e'.repeat(43) // sign-in codes work only in the browser that asked for them
const OUT = process.env.UI_DIR ?? '/tmp/ui'; fs.mkdirSync(OUT, { recursive: true })
const API = (process.env.API_URL ?? 'http://localhost:5081') + '/api', APP = process.env.APP_URL ?? 'http://localhost:5174'
const pool = new pg.Pool({ host: 'localhost', port: 5432, database: process.env.DB ?? 'project_tracker_e2e', user: 'postgres', password: 'postgres', max: 2 })
const tag = Date.now().toString(36)
const post = async (path, body, token) => { const r = await fetch(API + path, { method: 'POST', headers: { cookie: BROWSER, 'content-type': 'application/json', ...(token ? { authorization: 'Bearer ' + token } : {}) }, body: JSON.stringify(body) }); if (!r.ok) throw new Error(path + ' ' + r.status + ' ' + await r.text()); const t = await r.text(); return t ? JSON.parse(t) : null }
const code = async (email, after) => { for (let i = 0; i < 50; i++) { const r = await pool.query(`select "HtmlBody","CreatedAt" from "OutboxEmails" where "To"=$1 and "Subject" like '%code%' order by "CreatedAt" desc limit 1`, [email]); if (r.rows[0] && +new Date(r.rows[0].CreatedAt) > after) return /letter-spacing:8px">(\d{6})</.exec(r.rows[0].HtmlBody)[1]; await new Promise(r => setTimeout(r, 200)) } throw new Error('no code') }
const login = async (email, extra = {}) => { const t = Date.now() - 50; await post('/auth/start', { email }); let s = await post('/auth/verify', { email, code: await code(email, t), ...extra }); if (s.ticket) s = await post('/auth/join', { ticket: s.ticket, id: s.invitations[0].id, name: extra.name }); return { t: s.accessToken, id: s.me.memberId, email } }
const day = n => { const d = new Date(); d.setDate(d.getDate() + n); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}` }
const owner = await login(`owner.${tag}@e2e.test`, { name: 'Ananya Rao', workspaceName: 'Lotus Studio', acceptTerms: true })
const people = {}
for (const [k, name, role] of [['lead', 'Karan Mehta', 'Lead'], ['dev', 'Arjun Singh', 'Member'], ['qa', 'Meera Iyer', 'Member'], ['ops', 'Venkataraman Subramanian', 'Member']]) {
  const email = `${k}.${tag}@e2e.test`
  await post('/members/invite', { emails: [email], role, reportsToMemberId: k === 'lead' ? owner.id : people.lead.id }, owner.t)
  people[k] = await login(email, { name })
}
const { lead, dev, qa, ops } = people
await fetch(API + '/ai/enabled', { method: 'PUT', headers: { cookie: BROWSER, 'content-type': 'application/json', authorization: 'Bearer ' + owner.t }, body: JSON.stringify({ enabled: true, understood: true }) })
const P = []
for (const [name, goal, color, s, e, h] of [['Mobile app v2', 'Launch the new app to every customer', '#CDBEFF', -30, 25, 320], ['Partner onboarding and compliance', 'Ten partners live by March', '#8DE5BE', -12, 60, 180], ['Website refresh', 'Faster pages, clearer pricing', '#FFD54A', -45, -2, 120], ['Payments reconciliation', 'No manual matching at month end', '#FF8A65', -5, 40, null]])
  P.push(await post('/projects', { name, goal, color, startDate: day(s), endDate: day(e), hoursBudget: h, leadMemberId: lead.id, memberIds: [dev.id, qa.id, ops.id], createChat: true }, lead.t))
const T = []
const titles = ['Offline cart sync', 'Add UPI payment option', 'Fix crash on older phones', 'Write release notes', 'Collect partner KYC documents', 'Reconcile settlement reports with the payment partner before month end', 'New pricing page', 'Compress images', 'Review privacy policy', 'Test on slow networks', 'Set up staging', 'Draft onboarding email', 'Match refunds', 'Daily settlement import', 'Accessibility check', 'Prepare demo for the board']
for (let i = 0; i < titles.length; i++) {
  const who = [dev, qa, ops, lead][i % 4]
  const t = await post('/tasks', { projectId: P[i % 4].id, title: titles[i], assigneeMemberId: i % 7 === 6 ? null : who.id, priority: ['Normal', 'High', 'Normal', 'Low'][i % 4], startDate: i % 3 ? day(i - 9) : null, dueDate: i % 8 === 7 ? null : day(i * 2 - 8), estimateHours: i % 5 ? 4 + i : null }, lead.t)
  T.push(t)
  const st = ['ToDo', 'InProgress', 'InReview', 'Done', 'InProgress'][i % 5]
  if (st !== 'ToDo') await fetch(`${API}/tasks/${t.id}`, { method: 'PATCH', headers: { cookie: BROWSER, 'content-type': 'application/json', authorization: 'Bearer ' + lead.t }, body: JSON.stringify({ status: st }) })
}
for (let i = 0; i < 14; i++) { const who = [dev, qa, ops, lead][i % 4]; await post('/time', { taskId: T[i].id, date: day(-(i % 4)), hours: 1.5 + (i % 5), note: i % 2 ? 'Worked with the partner' : '' }, who.t).catch(e => console.log(String(e).slice(0, 120))) }
await post(`/tasks/${T[0].id}/comments`, { body: 'Looks good @Arjun, one small change on the empty state.' }, lead.t)
await post('/leave', { type: 'Leave', startDate: day(3), endDate: day(6), reason: 'Family function' }, dev.t).catch(e => console.log(String(e)))
await post('/leave', { type: 'WorkFromHome', startDate: day(1), endDate: day(1) }, qa.t).catch(e => console.log(String(e)))
const convs = await (await fetch(API + '/conversations', { headers: { authorization: 'Bearer ' + lead.t } })).json()
for (let i = 0; i < 9; i++) await post(`/conversations/${convs[0].id}/messages`, { body: ['Morning! The build is out.', 'Testing it on my phone now.', 'Found one issue with the cart, adding a task.', 'Thanks, picking it up.', 'Can we do a quick call at 4?'][i % 5] }, [lead, qa, dev][i % 3].t)
const b = await chromium.launch({ args: ['--no-sandbox'], ...(process.env.CHROME_PATH ? { executablePath: process.env.CHROME_PATH } : {}) })
for (const [k, u] of Object.entries({ owner, lead, dev })) {
  const c = await b.newContext({ viewport: { width: 1440, height: 900 } }), p = await c.newPage()
  await p.goto(APP + '/sign-in'); await p.getByLabel('Work email').fill(u.email); const t = Date.now() - 50
  await p.getByRole('button', { name: 'Email me a code' }).click(); await p.getByLabel('6-digit code').fill(await code(u.email, t)); await p.getByRole('button', { name: 'Sign in' }).click()
  await p.locator('header.hdr').waitFor(); await c.storageState({ path: `${OUT}/${k}.json` }); await c.close()
}
await b.close(); await pool.end()
fs.writeFileSync(OUT + '/ids.json', JSON.stringify({ projects: P.map(p => p.id), tasks: T.map(t => t.id), emails: { owner: owner.email, lead: lead.email, dev: dev.email } }))
console.log('ready')
