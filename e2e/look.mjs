// Screenshots for a quick look: node look.mjs <who> <width> <out prefix> /path [/path…]. Needs demo.mjs first. Signs in from a copy, so runs don't log each other out.
import { chromium } from '@playwright/test'
const OUT = process.env.UI_DIR ?? '/tmp/ui'
const [who, width, out, ...paths] = process.argv.slice(2)
const b = await chromium.launch({ args: ['--no-sandbox'], ...(process.env.CHROME_PATH ? { executablePath: process.env.CHROME_PATH } : {}) })
const w = +width, c = await b.newContext({ viewport: { width: w, height: process.env.H ? +process.env.H : w < 760 ? 780 : 900 }, ...(w < 760 ? { isMobile: true, hasTouch: true } : {}), storageState: `${OUT}/${who}.json` }), p = await c.newPage()
p.on('pageerror', e => console.log('PAGE ERROR', String(e).slice(0, 300))); p.on('console', m => { if (m.type() === 'error') console.log('CONSOLE', m.text().slice(0, 200)) })
let i = 0
for (const x of paths) { await p.goto((process.env.APP_URL ?? 'http://localhost:5174') + x); await p.locator('main').first().waitFor(); await p.waitForFunction(() => !document.querySelector('[aria-busy=true]'), undefined, { timeout: 8000 }).catch(() => {}); await p.waitForTimeout(500); await p.screenshot({ path: `${out}-${i++}.png` }) }
await c.storageState({ path: `${OUT}/${who}.json` }); await b.close()
