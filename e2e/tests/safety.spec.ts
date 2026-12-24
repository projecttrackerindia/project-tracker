import { expect, test } from '@playwright/test'
import { Api, codeFor, lastCodeAt, signInUI, uniqueEmail } from './helpers'

const kept = () => new Promise<{ keys: string[]; outbox: string | null; files: number }>(ok => {
  const r = indexedDB.open('pt-uploads', 1)
  r.onsuccess = () => { const db = r.result, c = db.transaction('files').objectStore('files').count(); c.onsuccess = () => { db.close(); ok({ keys: Object.keys(localStorage).filter(k => /^pt:(drafts|recent):/.test(k)), outbox: sessionStorage.getItem('pt:outbox'), files: c.result }) } }
})

test('a session that ends by itself leaves no drafts or files behind, a lost connection leaves them alone', async ({ page, context }) => {
  const email = uniqueEmail('left')
  await Api.signUp(email, 'Left Over', 'Leftovers')
  await signInUI(page, email)
  const plant = () => page.evaluate(() => new Promise<void>(ok => {
    localStorage.setItem('pt:drafts:x', '{"a":{"text":"private words"}}'); localStorage.setItem('pt:recent:person', '["x"]'); sessionStorage.setItem('pt:outbox', '[]')
    const r = indexedDB.open('pt-uploads', 1)
    r.onsuccess = () => { const t = r.result.transaction('files', 'readwrite'); t.objectStore('files').put({ key: 'k', member: 'x', at: Date.now(), batch: {}, name: 'plan.pdf' }); t.oncomplete = () => { r.result.close(); ok() } }
  }))
  await plant()

  // The server can't be asked: nothing is thrown away.
  await page.route('**/api/auth/refresh', r => r.abort())
  await page.reload()
  await expect(page).toHaveURL(/sign-in/)
  expect((await page.evaluate(kept)).keys).toHaveLength(2)
  expect((await page.evaluate(kept)).files).toBe(1)
  await page.unroute('**/api/auth/refresh')

  // Ended while the page was closed.
  await context.clearCookies()
  await page.reload()
  await expect(page).toHaveURL(/sign-in/)
  await expect.poll(() => page.evaluate(kept)).toEqual({ keys: [], outbox: null, files: 0 })

  // Ended while the page is open: the next request finds out.
  await signInUI(page, email)
  await plant()
  await context.clearCookies()
  await page.route('**/api/tasks**', r => r.fulfill({ status: 401, body: '' }))
  await page.getByRole('link', { name: 'Tasks', exact: true }).first().click()
  await expect(page).toHaveURL(/sign-in/)
  await expect.poll(() => page.evaluate(kept)).toEqual({ keys: [], outbox: null, files: 0 })
})

test('a page that breaks says so calmly and the menu goes on working', async ({ page }) => {
  const email = uniqueEmail('broken')
  await Api.signUp(email, 'Broken Page', 'Breakers')
  await signInUI(page, email)
  // An answer in a shape the page can't draw.
  await page.route('**/api/projects**', r => r.fulfill({ json: [{ id: 'x', name: null }] }))
  await page.route('**/api/tasks/groups**', r => r.fulfill({ json: { total: 1, open: 1, late: 0, groups: [{ key: 'ToDo', count: 1, items: [null] }] } }))
  await page.goto('/tasks')
  await expect(page.getByRole('heading', { name: 'This page didn’t open' })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Reload' })).toBeVisible()
  await expect(page.locator('header.hdr')).toBeVisible()
  await page.screenshot({ path: test.info().outputPath('broken.png') })
  await page.unrouteAll()
  await page.locator('header.hdr').getByRole('link', { name: 'Messages' }).click()
  await expect(page.getByRole('heading', { name: 'This page didn’t open' })).toHaveCount(0)
})

test('a name with a web address is turned down in plain words', async ({ page }) => {
  const email = uniqueEmail('named')
  await page.goto('/sign-up')
  await page.getByLabel('Your name').fill('Win at evil.example')
  await page.getByLabel('Work email').fill(email)
  await page.getByLabel('Team or company name').fill('A.B. Traders')
  await page.getByRole('checkbox').check()
  await page.getByRole('button', { name: 'Email me a code' }).click()
  await page.getByLabel('6-digit code').fill(await codeFor(email))
  await page.getByRole('button', { name: 'Create my workspace' }).click()
  await expect(page.getByText('A name can\'t have a web address in it', { exact: false }).first()).toBeVisible()
  // Back at the form with everything still filled in.
  const t = await lastCodeAt(email)
  await page.getByLabel('Your name').fill('S.R.K. Rao')
  await page.getByRole('button', { name: 'Email me a code' }).click()
  await page.getByLabel('6-digit code').fill(await codeFor(email, t))
  await page.getByRole('button', { name: 'Create my workspace' }).click()
  await expect(page).toHaveURL(/\/welcome$/)
})
