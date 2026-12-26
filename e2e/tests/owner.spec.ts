import { expect, test } from '@playwright/test'
import { Api, ownerCode, ownerIn, ownerKey, signInUI, softPasskey, uniqueEmail } from './helpers'

const shot = (page: import('@playwright/test').Page, name: string) => page.screenshot({ path: `sweep/x-owner-${name}.png`, fullPage: true })

test('the owner gets in with a code and a passkey, and sees nothing of a workspace', async ({ page, browser }) => {
  const key = await ownerKey(), pass = await softPasskey(page)
  await ownerCode(page)
  // The mailbox alone: the console stays shut, whatever address is opened.
  await expect(page.getByRole('heading', { name: 'Set up the owner sign-in' })).toBeVisible(); await shot(page, 'setup')
  await page.goto('/admin/people'); await expect(page.getByRole('heading', { name: 'Set up the owner sign-in' })).toBeVisible()
  await page.getByLabel('The key it prints').fill('AAAA-BBBB-CCCC-DDDD-EEEE'); await page.getByRole('button', { name: 'Go on' }).click()
  await expect(page.getByRole('alert')).toContainText('wrong or has run out')
  await page.getByLabel('The key it prints').fill(key.toLowerCase()); await page.getByRole('button', { name: 'Go on' }).click()
  await shot(page, 'add'); await page.getByRole('button', { name: 'Add a passkey' }).click()
  await expect(page.getByRole('list', { name: 'Recovery codes' }).getByRole('listitem')).toHaveCount(10); await shot(page, 'codes')
  const saved = await page.getByRole('list', { name: 'Recovery codes' }).getByRole('listitem').first().innerText()
  await page.getByRole('button', { name: 'I have saved them' }).click()

  const menu = page.getByRole('navigation', { name: 'Owner console' })
  await expect(menu.getByRole('link')).toHaveCount(8)
  for (const other of ['My work', 'Projects', 'Tasks', 'Messages', 'New']) await expect(page.getByRole('link', { name: other, exact: true }).or(page.getByRole('button', { name: other, exact: true }))).toHaveCount(0)
  await menu.getByRole('link', { name: 'Security' }).click()
  await expect(page.getByText('boss@e2e.test').first()).toBeVisible(); await expect(page.getByText('10 of 10 left.')).toBeVisible(); await shot(page, 'security')

  // Out, and in again: now with the passkey. A wrong finger doesn't open it.
  await page.getByRole('button', { name: 'Sign out', exact: true }).click(); await expect(page).toHaveURL(/\/owner$/)
  await page.goto('/admin'); await expect(page).toHaveURL(/\/owner$/)
  await ownerCode(page); await expect(page.getByRole('heading', { name: "Confirm it's you" })).toBeVisible(); await shot(page, 'passkey')
  await pass.deny(true); await page.getByRole('button', { name: 'Use my passkey' }).click(); await expect(page.getByRole('alert')).toBeVisible()
  await pass.deny(false); await page.getByRole('button', { name: 'Use my passkey' }).click(); await expect(page.getByText('Monthly income')).toBeVisible(); await shot(page, 'overview')

  // Another computer without the passkey: a recovery code, once.
  const away = await (await browser.newContext()).newPage()
  await ownerCode(away); await away.getByRole('button', { name: "I don't have my passkey" }).click()
  await away.getByLabel('Recovery code').fill(saved); await away.getByRole('button', { name: 'Open the console' }).click()
  await expect(away.getByText('Monthly income')).toBeVisible()
  await page.getByRole('navigation', { name: 'Owner console' }).getByRole('link', { name: 'Security' }).click()
  await page.getByRole('button', { name: 'Sign out the others' }).click(); await expect(page.locator('.toast')).toContainText('signed out')
  await away.getByRole('navigation', { name: 'Owner console' }).getByRole('link', { name: 'People' }).click(); await expect(away).toHaveURL(/\/owner$/)
})

test('a change after a while asks for the passkey again, and the page goes on by itself', async ({ page }) => {
  await ownerIn(page, '/admin/controls')
  const { sql } = await import('./helpers')
  await sql(`update "OwnerSession" set "SecondStepAt" = "SecondStepAt" - interval '20 minutes'`, [])
  const used = page.waitForResponse(r => r.url().endsWith('/platform/session/use'))
  await page.getByLabel('Message to everyone').fill('Short break at noon'); await page.getByRole('button', { name: 'Save announcement' }).click()
  await used; await expect(page.locator('.toast')).toContainText('Saved.')
  await page.getByLabel('Message to everyone').fill(''); await page.getByRole('button', { name: 'Save announcement' }).click()
})

test('an ordinary account finds no way in, and the owner no way into a workspace', async ({ page, browser }) => {
  const email = uniqueEmail('plain'); await Api.signUp(email, 'Priya Nair', 'Plain Co')
  await signInUI(page, email)
  await page.goto('/admin'); await expect(page).toHaveURL(/\/owner$/) // looks like any sign-in page
  await page.goto('/'); await page.getByRole('button', { name: 'Your menu' }).click(); await expect(page.getByText('Owner admin panel')).toHaveCount(0)
  const boss = await (await browser.newContext()).newPage(); await ownerIn(boss)
  await boss.goto('/tasks'); await expect(boss).toHaveURL(/\/sign-in/)
})

test('phone: the owner console fits', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 }); await ownerIn(page)
  for (const tab of ['', '/workspaces', '/people', '/controls', '/security']) {
    await page.goto('/admin' + tab); await expect(page.locator('.panel').first()).toBeVisible()
    expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(0)
    await shot(page, 'phone' + tab.replace('/', '-'))
  }
})
