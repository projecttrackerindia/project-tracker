import { expect, test, type Page } from '@playwright/test'
import { Api, seedTeam, signInUI, uniqueEmail } from './helpers'

const BOSS = 'boss@e2e.test' // Platform__Admins in playwright.config.ts
const shot = (page: Page, name: string) => (process.env.SHOTS ? page.screenshot({ path: `sweep/b-${name}.png`, fullPage: true }) : null)
const noSideScroll = async (page: Page) => expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(1)

test('free plan stops at five people and points to billing', async ({ page }) => {
  const t = await seedTeam('seats') // four people
  await signInUI(page, t.emails.owner)
  await page.goto('/settings/billing')
  await expect(page.getByText('4 people', { exact: true })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Email support' })).toHaveCount(2) // no Razorpay key in tests
  await page.goto('/settings/team')
  await page.getByRole('button', { name: 'Invite' }).click()
  await page.getByLabel('Emails').fill(`${uniqueEmail('x')}, ${uniqueEmail('y')}`)
  await page.getByRole('button', { name: 'Send 2 invites' }).click()
  await expect(page.getByRole('status')).toContainText('covers 5 people')
})

test('buying a plan: price, Razorpay page, and the plan turns on by itself', async ({ page }) => {
  const t = await seedTeam('buy')
  // Stands in for a server with a Razorpay key; nothing real is contacted.
  let paid = false
  const end = new Date(Date.now() + 365 * 864e5).toISOString()
  const view = () => ({ online: true, testMode: false, gstPercent: 0, sellerGstin: '', freeSeats: 5, maxSeats: 1000, people: 4, billingName: '', gstin: '',
    plans: [{ id: 'team', name: 'Team', monthly: 249, yearly: 199 }, { id: 'business', name: 'Business', monthly: 499, yearly: 399 }],
    current: paid ? { plan: 'team', seats: 8, until: end, source: 'paid' } : { plan: 'free', seats: 5, until: null, source: 'free' },
    subscriptions: paid ? [{ id: 's1', plan: 'team', period: 'yearly', seats: 8, amountPaise: 1910400, status: 'active', startsAt: null, paidThrough: end, cancelAtPeriodEnd: false }] : [],
    payments: paid ? [{ id: 'pay_1', amountPaise: 1910400, paidAt: new Date().toISOString() }] : [] })
  await page.route('**/api/billing', r => r.fulfill({ json: view() }))
  await page.route('**/api/billing/refresh', r => r.fulfill({ json: view() }))
  await page.route('**/api/billing/quote', r => { const s = r.request().postDataJSON(); const c = s.seats * (s.period === 'yearly' ? 199 * 12 : 249) * 100; return r.fulfill({ json: { cyclePaise: c, dueNowPaise: c, startsAt: null, appliesNow: true } }) })
  await page.route('**/api/billing/checkout', r => r.fulfill({ json: { url: 'https://rzp.io/i/test' } }))

  await signInUI(page, t.emails.owner)
  await page.goto('/settings/billing')
  await shot(page, 'billing-free')
  await page.getByRole('button', { name: 'Choose Team' }).click()
  await page.getByLabel('How many people?').fill('8')
  await expect(page.getByRole('dialog')).toContainText('₹19,104')
  await shot(page, 'billing-checkout')
  await page.getByRole('button', { name: 'Continue to payment' }).click()
  const link = page.getByRole('link', { name: 'Open the payment page' })
  await expect(link).toHaveAttribute('href', 'https://rzp.io/i/test')
  paid = true
  await expect(page.getByRole('dialog', { name: 'Payment received' })).toBeVisible({ timeout: 15_000 })
  await page.getByRole('button', { name: 'Done' }).click()
  await expect(page.getByText('of 8', { exact: true })).toBeVisible()
  await expect(page.getByText(/Renews on/)).toBeVisible()
  await shot(page, 'billing-paid')
  await page.setViewportSize({ width: 390, height: 844 })
  await noSideScroll(page)
  await shot(page, 'billing-phone')
})

test('owner admin panel: find a workspace, give a plan, pause and reopen it', async ({ page, browser }) => {
  test.setTimeout(150_000) // many pages, two people
  await Api.login(BOSS, { name: 'Boss', workspaceName: 'Project Tracker HQ', acceptTerms: true })
  const t = await seedTeam('customer')
  const name = `Customer ${Date.now()}`
  const ws = await t.owner.call('GET', '/workspace')
  await t.owner.call('PUT', '/workspace', { ...ws, name })

  // A customer's own admin has no way in.
  const other = await (await browser.newContext()).newPage()
  await signInUI(other, t.emails.owner)
  await other.goto('/admin')
  await expect(other.getByText("This page doesn't exist")).toBeVisible()

  await signInUI(page, BOSS)
  await page.getByRole('button', { name: 'Your menu' }).click()
  await page.getByRole('menuitem', { name: 'Owner admin panel' }).click()
  await expect(page.getByText('Monthly income')).toBeVisible()
  await shot(page, 'admin-overview')
  await page.getByRole('link', { name: 'Workspaces', exact: true }).click()
  await page.getByLabel('Search workspaces').fill(name)
  await expect(page.getByRole('heading', { name: '1 workspace' })).toBeVisible()
  await shot(page, 'admin-workspaces')
  await page.getByRole('link', { name }).click()

  await page.getByRole('button', { name: 'Give a plan' }).click()
  await page.getByRole('dialog').getByRole('combobox', { name: 'Plan' }).click()
  await page.getByRole('option', { name: 'Business' }).click()
  await page.getByRole('dialog').getByLabel('People', { exact: true }).fill('50')
  await page.getByRole('dialog').getByRole('button', { name: 'Give plan' }).click()
  await expect(page.getByText('of 50 seats')).toBeVisible()
  await shot(page, 'admin-workspace')

  await page.getByRole('button', { name: 'Pause workspace' }).click()
  await page.getByLabel('Why?').fill('Test pause')
  await page.getByRole('dialog').getByRole('button', { name: 'Pause workspace' }).click()
  await expect(page.getByText(/Paused .*Test pause/)).toBeVisible()
  await other.goto('/')
  await expect(other.getByRole('heading', { name: /is paused/ })).toBeVisible()
  await page.getByRole('button', { name: 'Reopen' }).click()
  await expect(page.getByRole('button', { name: 'Pause workspace' })).toBeVisible()
  await other.goto('/')
  await expect(other.locator('header.hdr')).toBeVisible()

  // Announcement reaches customers, then is removed again.
  await page.goto('/admin/controls')
  await page.getByLabel('Message to everyone').fill('Planned maintenance on Sunday')
  await page.getByRole('button', { name: 'Save announcement' }).click()
  await expect(page.getByRole('status')).toHaveText('Saved.')
  await other.goto('/')
  await expect(other.getByText('Planned maintenance on Sunday')).toBeVisible()
  await shot(other, 'announcement')
  await page.getByLabel('Message to everyone').fill('')
  await page.getByRole('button', { name: 'Save announcement' }).click()

  for (const [tab, text] of [['people', 'Sign out everywhere'], ['payments', 'No payments yet'], ['privacy', 'Owners approve these themselves'], ['activity', 'Paused a workspace']]) {
    await page.goto('/admin/' + tab)
    await expect(page.getByText(text).first()).toBeVisible()
    await shot(page, 'admin-' + tab)
  }
  await page.setViewportSize({ width: 390, height: 844 })
  for (const tab of ['', '/workspaces', '/people', '/controls']) {
    await page.goto('/admin' + tab)
    await expect(page.locator('.panel').first()).toBeVisible()
    await noSideScroll(page)
    await shot(page, 'admin-phone' + tab.replace('/', '-'))
  }
})
