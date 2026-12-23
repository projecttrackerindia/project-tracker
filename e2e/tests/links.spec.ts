import { expect, test } from '@playwright/test'
import { seedTeam, signInUI } from './helpers'

// Follows every link inside the app: none may lead nowhere, and every page outside the main menu must offer a way back.
const MENU = ['/', '/my-work', '/projects', '/tasks', '/board', '/calendar', '/time', '/messages', '/report', '/welcome']
for (const who of ['owner', 'dev'] as const) test(`links: every link leads somewhere (${who})`, async ({ page }) => {
  test.setTimeout(400_000)
  const t = await seedTeam('links')
  await signInUI(page, t.emails[who])
  const problems: string[] = [], seen = new Set<string>(), queue: [string, string][] = [...MENU, '/settings', '/org', '/holidays', '/leave', '/notifications', '/help'].map(x => [x, 'the menu'])
  const shape = (u: string) => u.replace(/[0-9a-f-]{36}/g, 'id').replace(/\d{4}-\d\d-\d\d/g, 'date').replace(/=\d{4}\b/g, '=year')
  while (queue.length && seen.size < 90) {
    const [path, from] = queue.shift()!
    if (seen.has(shape(path))) continue
    seen.add(shape(path))
    await page.goto(path); await page.locator('main').first().waitFor()
    await page.waitForFunction(() => !document.querySelector('[aria-busy="true"]'), undefined, { timeout: 8000 }).catch(() => problems.push(`${path}: still loading`))
    await page.waitForTimeout(1000) // a person's pace: faster runs into the app's own request limit
    if (await page.getByText(/This page doesn't exist|no such setting|We couldn't load this/).count()) problems.push(`${path} (linked from ${from}): dead end`)
    const at = new URL(page.url()).pathname
    if (!MENU.includes(at) && !at.startsWith('/legal') && await page.locator('.eyebrow.back').count() === 0) problems.push(`${at}: no way back`)
    for (const h of await page.locator('a[href^="/"]').evaluateAll(a => a.map(x => x.getAttribute('href')!))) if (!h.startsWith('/api')) queue.push([h, path])
  }
  console.log(`${who}: ${seen.size} different pages followed`)
  expect(problems).toEqual([])
})
