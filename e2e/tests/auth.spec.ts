import { expect, test } from '@playwright/test'
import { Api, codeFor, lastCodeAt, signInUI, signUpUI, uniqueEmail } from './helpers'

test('sign up, invite from the welcome screen, sign out and back in', async ({ page }) => {
  const email = uniqueEmail('founder')
  await signUpUI(page, { name: 'Priya Sharma', email, team: 'Acme Studio' })
  await expect(page.getByRole('heading', { name: /Hi Priya, your workspace is ready/ })).toBeVisible()

  await page.getByLabel('Email addresses').fill(`${uniqueEmail('a')}, ${uniqueEmail('b')}`)
  await page.getByRole('button', { name: 'Send invites' }).click()
  await expect(page.getByText('2 invited so far')).toBeVisible()

  await page.getByRole('link', { name: 'Skip for now' }).click()
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
  await page.getByRole('button', { name: 'Your menu' }).click()
  await page.getByRole('menuitem', { name: 'Sign out' }).click()
  await expect(page).toHaveURL(/\/sign-in/)

  await signInUI(page, email)
  await expect(page).toHaveURL(/\/$/)
})

test('a wrong code is refused with a clear message', async ({ page }) => {
  const email = uniqueEmail('wrong')
  await Api.signUp(email, 'Wrong Code', 'Team W')
  await page.goto('/sign-in')
  await page.getByLabel('Work email').fill(email)
  const before = await lastCodeAt(email)
  await page.getByRole('button', { name: 'Email me a code' }).click()
  const real = await codeFor(email, before)
  await page.getByLabel('6-digit code').fill(real === '123456' ? '654321' : '123456')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('alert')).toContainText(/wrong or has expired/)
})

test('signing in with an unknown email moves to sign-up', async ({ page }) => {
  const email = uniqueEmail('nobody')
  await page.goto('/sign-in')
  await page.getByLabel('Work email').fill(email)
  const t = await lastCodeAt(email)
  await page.getByRole('button', { name: 'Email me a code' }).click()
  await page.getByLabel('6-digit code').fill(await codeFor(email, t))
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('alert')).toContainText(/no account for this email/i)
  await expect(page.getByLabel('Team or company name')).toBeVisible()
})

test('an invited person joins from the email link and sets their name', async ({ page }) => {
  const owner = await Api.signUp(uniqueEmail('own'), 'Owner One', 'Team Invite')
  const email = uniqueEmail('newbie')
  await owner.call('POST', '/members/invite', { emails: [email] })
  await page.goto(`/sign-in?email=${encodeURIComponent(email)}`)
  await expect(page.getByRole('heading', { name: 'Join your team' })).toBeVisible()
  const t = await lastCodeAt(email)
  await page.getByRole('button', { name: 'Email me a code' }).click()
  await page.getByLabel('6-digit code').fill(await codeFor(email, t))
  await page.getByLabel('Your name').fill('Neha Gupta')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page).not.toHaveURL(/\/sign-in/)
  await page.goto('/my-work')
  await expect(page.getByRole('heading', { name: /Neha\./ })).toBeVisible()
})

test('a deep link survives sign-in', async ({ page }) => {
  const email = uniqueEmail('deep')
  await Api.signUp(email, 'Deep Link', 'Team D')
  await page.goto('/leave')
  await expect(page).toHaveURL(/\/sign-in\?next=%2Fleave/)
  const t = await lastCodeAt(email)
  await page.getByLabel('Work email').fill(email)
  await page.getByRole('button', { name: 'Email me a code' }).click()
  await page.getByLabel('6-digit code').fill(await codeFor(email, t))
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page).toHaveURL(/\/leave$/)
})

test('session survives a page reload', async ({ page }) => {
  const email = uniqueEmail('reload')
  await signUpUI(page, { name: 'Reload Test', email, team: 'Team R' })
  await page.reload()
  await expect(page).toHaveURL(/\/welcome$/)
  await expect(page.getByRole('heading', { name: /Hi Reload/ })).toBeVisible()
})
