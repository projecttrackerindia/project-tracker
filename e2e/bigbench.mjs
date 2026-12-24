// Times every page's requests and drawing on the workspace made by big.mjs.
// Usage: API_URL=http://localhost:5096 APP_URL=http://localhost:5196 node bigbench.mjs [api|pages] [who]
import { chromium } from '@playwright/test'
import pg from 'pg'
import fs from 'node:fs'
const BROWSER = 'pt_browser=' + 'e'.repeat(43) // sign-in codes work only in the browser that asked for them
const OUT = process.env.UI_DIR ?? '/tmp/ui-scale', API = (process.env.API_URL ?? 'http://localhost:5096') + '/api', APP = process.env.APP_URL ?? 'http://localhost:5196'
const SIGN = (process.env.AUTH_URL ?? process.env.API_URL ?? 'http://localhost:5096') + '/api' // another build of the API on the same data can be timed with this one's sign-in
const [what = 'api', who = 'owner'] = process.argv.slice(2)
const email = JSON.parse(fs.readFileSync(OUT + '/big.json')).emails[who]
const pool = new pg.Pool({ host: 'localhost', port: 5432, database: process.env.DB ?? 'project_tracker_scale', user: 'postgres', password: 'postgres', max: 1 })
const code = async after => { for (let i = 0; i < 50; i++) { const r = (await pool.query(`select "HtmlBody","CreatedAt" from "OutboxEmails" where "To"=$1 and "Subject" ilike '%code%' order by "CreatedAt" desc limit 1`, [email])).rows[0]; if (r && +new Date(r.CreatedAt) > after) return /letter-spacing:8px">(\d{6})</.exec(r.HtmlBody)[1]; await new Promise(r => setTimeout(r, 100)) } throw new Error('no code') }
const send = (url, body) => fetch(url, { method: 'POST', headers: { cookie: BROWSER, 'content-type': 'application/json' }, body: JSON.stringify(body) })
const t0 = Date.now() - 50; await send(SIGN + '/auth/start', { email })
const six = await code(t0); await pool.end()
const mark = (v, max) => (v > max ? ' !' : '  ')
if (what === 'api') {
  const s = await (await send(SIGN + '/auth/verify', { email, code: six })).json(), h = { headers: { authorization: 'Bearer ' + s.accessToken, 'accept-encoding': 'identity' } }
  const get = async p => (await fetch(API + p, h)).json()
  const project = (await get('/projects'))[0].id, chat = (await get('/conversations'))[0]?.id, year = new Date().getFullYear()
  const paths = process.env.PATHS?.split(' ') ?? ['/me', '/members', '/projects', '/tasks', `/tasks?projectId=${project}`, '/tasks?mine=true&open=true', '/tasks?overdue=true', '/tasks?dueThisWeek=true', '/search?q=lau', '/dashboard', '/my-work', '/time/week', '/time/team', '/timesheets/review', '/reports/weekly', '/conversations', ...(chat ? [`/conversations/${chat}/messages`] : []), '/notifications', '/notifications?kind=__count', `/leave?year=${year}&month=${new Date().getMonth() + 1}`, `/leave?from=${year}-01-01&to=${year}-12-31`, `/holidays?year=${year}`, '/audit', ...(process.env.MORE?.split(' ') ?? [])]
  for (const p of paths) {
    const ms = []; let size = 0, status = 0
    for (let i = 0; i < 4; i++) { const t = performance.now(), r = await fetch(API + p, h), b = await r.arrayBuffer(); ms.push(performance.now() - t); size = b.byteLength; status = r.status }
    const m = ms.slice(1).sort((a, b) => a - b)[1]
    console.log(`${String(Math.round(m)).padStart(6)} ms${mark(m, 300)}${String(Math.round(size / 1024)).padStart(6)} KB${mark(size, 300 * 1024)} ${status} ${p.replace(/[0-9a-f-]{36}/g, 'ID')}`)
  }
} else {
  const b = await chromium.launch({ args: ['--no-sandbox'], executablePath: process.env.CHROME_PATH ?? '/usr/bin/google-chrome' })
  const c = await b.newContext({ viewport: { width: 1440, height: 900 } }), p = await c.newPage()
  // Time the page's own thread really worked. Unlike the clock, it isn't stretched when the machine is busy with something else.
  const cdp = await c.newCDPSession(p); await cdp.send('Performance.enable', { timeDomain: 'threadTicks' })
  const work = async () => (await cdp.send('Performance.getMetrics')).metrics.find(m => m.name === 'TaskDuration').value * 1000
  const signed = await c.request.post(APP + '/api/auth/verify', { data: { email, code: six } }); if (!signed.ok()) throw new Error('sign-in ' + signed.status() + ' ' + await signed.text())
  const pages = process.env.PAGES?.split(' ') ?? ['/', '/my-work', '/projects', '/tasks', '/board', '/calendar', '/time', '/time?tab=team', '/time?tab=approve', '/messages', '/report', '/notifications', '/leave', '/holidays', '/org', '/settings/team']
  for (const x of pages) {
    const runs = [], cpu = []; let kb = 0, calls = 0
    for (let i = 0; i < 2; i++) {
      kb = calls = 0
      const count = async r => { if (r.url().includes('/api/')) { calls++; kb += (await r.body().catch(() => '')).length / 1024 } }
      p.on('response', count); await p.goto('about:blank'); const w0 = await work(), t = performance.now()
      await p.goto(APP + x, { waitUntil: 'commit' }); await p.waitForFunction(() => document.querySelector('main') && !document.querySelector('[aria-busy=true]'), undefined, { timeout: 60000, polling: 50 })
      await p.evaluate(() => new Promise(r => requestAnimationFrame(() => setTimeout(r)))); runs.push(performance.now() - t); const w1 = await work(); cpu.push(w1 < w0 ? w1 : w1 - w0)
      await p.waitForLoadState('networkidle').catch(() => {}); p.off('response', count)
    }
    const nodes = await p.evaluate(() => document.querySelectorAll('*').length)
    console.log(`${String(Math.round(Math.min(...runs))).padStart(6)} ms${mark(Math.min(...runs), 1500)}${String(Math.round(Math.min(...cpu))).padStart(6)} ms work ${String(Math.round(kb)).padStart(6)} KB in ${String(calls).padStart(2)} calls ${String(nodes).padStart(6)} elements  ${x}`)
  }
  await b.close()
}
