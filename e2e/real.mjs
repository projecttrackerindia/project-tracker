// Three workspaces to judge screens with: "real" (a company with imported projects, nothing logged), "busy" (see demo.mjs) and "empty".
// Usage: API_URL=… APP_URL=… DB=… UI_DIR=/tmp/ui-x node real.mjs → real.json and empty.json (signed-in browser states, for look.mjs)
import { chromium } from '@playwright/test'
import pg from 'pg'
import fs from 'node:fs'
const BROWSER = 'pt_browser=' + 'e'.repeat(43) // sign-in codes work only in the browser that asked for them
const OUT = process.env.UI_DIR ?? '/tmp/ui'; fs.mkdirSync(OUT, { recursive: true })
const API = (process.env.API_URL ?? 'http://localhost:5081') + '/api', APP = process.env.APP_URL ?? 'http://localhost:5174'
const pool = new pg.Pool({ host: 'localhost', port: 5432, database: process.env.DB ?? 'project_tracker_e2e', user: 'postgres', password: 'postgres', max: 2 })
const tag = Date.now().toString(36)
const call = async (method, path, body, token) => { const r = await fetch(API + path, { method, headers: { cookie: BROWSER, 'content-type': 'application/json', ...(token ? { authorization: 'Bearer ' + token } : {}) }, body: body && JSON.stringify(body) }); const t = await r.text(); if (!r.ok) throw new Error(path + ' ' + r.status + ' ' + t); return t ? JSON.parse(t) : null }
const code = async (email, after) => { for (let i = 0; i < 50; i++) { const r = await pool.query(`select "HtmlBody","CreatedAt" from "OutboxEmails" where "To"=$1 and "Subject" like '%code%' order by "CreatedAt" desc limit 1`, [email]); if (r.rows[0] && +new Date(r.rows[0].CreatedAt) > after) return /letter-spacing:8px">(\d{6})</.exec(r.rows[0].HtmlBody)[1]; await new Promise(r => setTimeout(r, 200)) } throw new Error('no code') }
const signUp = async (email, name, workspaceName) => { const t = Date.now() - 50; await call('POST', '/auth/start', { email }); const s = await call('POST', '/auth/verify', { email, code: await code(email, t), name, workspaceName, acceptTerms: true }); return { t: s.accessToken, id: s.me.memberId, email } }
const day = n => { const d = new Date(); d.setDate(d.getDate() + n); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}` }

const real = await signUp(`real.${tag}@e2e.test`, 'Harish Kumar', 'Cedar Clinics'), empty = await signUp(`empty.${tag}@e2e.test`, 'Nila Raman', 'New Leaf')
const invited = ['Suresh Babu Venkatesan', 'Lakshmi Prasanna Devi', 'Imran Sheikh'].map((n, i) => `${n.split(' ')[0].toLowerCase()}.${i}.${tag}@e2e.test`)
await call('POST', '/members/invite', { emails: invited, role: 'Member', reportsToMemberId: real.id }, real.t)
const team = (await call('GET', '/members', null, real.t)).map(m => m.id)
const names = ['Patient app', 'Doctor app', 'Pharmacy partner app', 'Lab reports and home sample collection', 'Order tracking', 'Website', 'Diet plans', 'Insurance claims with three partner companies', 'Payments', 'Hospital onboarding', 'Appointment reminders', 'Video consultation', 'Data warehouse', 'Social media', 'Clinic visits', 'Medicine reminders', 'Support desk', 'Vendor portal', 'Bank account check', 'App store listing', 'Health records locker', 'Referral programme', 'Regional languages', 'Security review', 'Staff attendance', 'Emergency contacts', 'Health blog', 'Partner billing', 'Feedback forms', 'Investor updates']
const colors = ['#CDBEFF', '#8DE5BE', '#FFD54A', '#FF8A65', '#F7A8D0', '#9AD0F5']
const steps = ['Requirements', 'Screens approved', 'First version built', 'Tested with five users', 'Live']
for (let i = 0; i < 30; i++) {
  // 7 past their finish date with work open, 12 without dates, the rest finished long ago or running for months.
  const late = i < 7, open = i < 10, dates = late ? [day(-150 + i * 9), day(-40 + i * 5)] : i % 5 < 2 ? [null, null] : [day(-90 - i), day(30 + i * 3)]
  const p = await call('POST', '/projects', { name: names[i], goal: i % 3 ? '' : 'Ready for every clinic we work with', color: colors[i % 6], startDate: dates[0], endDate: dates[1], hoursBudget: null, leadMemberId: real.id, memberIds: i % 2 ? team : [], createChat: false }, real.t)
  const add = (title, extra) => call('POST', '/tasks', { projectId: p.id, title, priority: 'Normal', assigneeMemberId: null, ...extra }, real.t)
  const done = open ? 3 : i % 4 === 3 ? 0 : 5
  for (let k = 0; k < done; k++) { const t = await add(['Agree the scope', 'Design', 'Build', 'Test', 'Release'][k], { dueDate: day(-60 + k * 7) }); await call('PATCH', `/tasks/${t.id}`, { status: 'Done' }, real.t) }
  if (open) {
    const t = await add(i === 8 ? 'Project notes' : 'Project stages', { description: i === 8 ? 'The notes from the earlier Project Tracker.' : 'The stage plan from the earlier Project Tracker.', assigneeMemberId: i % 2 ? real.id : null, startDate: day(-70), dueDate: day(20 + i * 12) })
    if (i !== 8) for (const [k, s] of steps.entries()) { const c = await call('POST', `/tasks/${t.id}/checklist`, { text: `${s} (${day(-60 + k * 30)}, Suresh)` }, real.t).catch(e => console.log(String(e).slice(0, 120))); if (k < 2 && c?.id) await call('PATCH', `/checklist/${c.id}`, { done: true }, real.t).catch(() => {}) }
  }
}
// Everything was finished long ago, not today.
await pool.query(`update "Tasks" set "CompletedAt" = now() - interval '40 days' where "WorkspaceId" = (select "WorkspaceId" from "Members" where "Id" = $1) and "Status" = 3`, [real.id]).catch(async () => pool.query(`update "Tasks" set "CompletedAt" = now() - interval '40 days' where "CompletedAt" is not null and "CreatedByMemberId" = $1`, [real.id]))
const b = await chromium.launch({ args: ['--no-sandbox'], ...(process.env.CHROME_PATH ? { executablePath: process.env.CHROME_PATH } : {}) })
for (const [k, u] of Object.entries({ real, empty })) {
  const c = await b.newContext({ viewport: { width: 1366, height: 577 } }), p = await c.newPage()
  await p.goto(APP + '/sign-in'); await p.getByLabel('Work email').fill(u.email); const t = Date.now() - 50
  await p.getByRole('button', { name: 'Email me a code' }).click(); await p.getByLabel('6-digit code').fill(await code(u.email, t)); await p.getByRole('button', { name: 'Sign in' }).click()
  await p.locator('header.hdr').waitFor(); await c.storageState({ path: `${OUT}/${k}.json` }); await c.close()
}
await b.close(); await pool.end()
console.log('ready')
