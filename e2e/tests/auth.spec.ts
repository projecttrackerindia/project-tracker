import { expect, test } from '@playwright/test'
import { Api, codeFor, lastCodeAt, signInUI, signUpUI, uniqueEmail, unsubscribeLink } from './helpers'

test('sign up, invite from the welcome screen, sign out and back in', async ({ page }) => {
  const email = uniqueEmail('founder')
  await signUpUI(page, { name: 'Priya Sharma', email, team: 'Acme Studio' })
  await expect(page.getByRole('heading', { name: /Hi Priya, your workspace is ready/ })).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Congratulations, Acme Studio is up and running' })).toBeVisible()
  await expect(page.getByText('0 of 4 done')).toBeVisible()

  await page.getByLabel('Email addresses').fill(`${uniqueEmail('a')}, ${uniqueEmail('b')}`)
  await page.getByRole('button', { name: 'Send invites' }).click()
  await expect(page.getByText('2 invited so far')).toBeVisible()
  await expect(page.getByText('1 of 4 done')).toBeVisible()

  // A step ticks itself off as soon as it is done.
  await page.getByRole('button', { name: 'Create a project' }).click()
  await page.getByRole('dialog').getByLabel('Project name').fill('Website launch')
  await page.getByRole('dialog').getByRole('button', { name: 'Create project' }).click()
  await expect(page.getByText('2 of 4 done')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Create a project' })).toHaveCount(0)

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
  await expect(page.getByRole('button', { name: /Send a new code in 0:/ })).toBeDisabled()
  // Pasted with a space, as some mail apps show it.
  const wrong = real === '123456' ? '654 321' : '123 456'
  await page.getByLabel('6-digit code').fill(wrong)
  await expect(page.getByLabel('6-digit code')).toHaveValue(wrong.replace(' ', ''))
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
  const [invited] = await owner.call('POST', '/members/invite', { emails: [email] })
  await page.goto(`/invitation/${invited.id}?email=${encodeURIComponent(email)}`) // the link in the email
  await expect(page.getByRole('heading', { name: 'Join your team' })).toBeVisible()
  const t = await lastCodeAt(email)
  await page.getByRole('button', { name: 'Email me a code' }).click()
  await page.getByLabel('6-digit code').fill(await codeFor(email, t))
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('heading', { name: 'Team Invite invited you' })).toBeVisible()
  await expect(page.getByText('Owner One asked you to join as a member.', { exact: false })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Join', exact: true })).toBeDisabled()
  await page.getByLabel('Your name').fill('Neha Gupta')
  await page.screenshot({ path: test.info().outputPath('invitation.png') })
  await page.getByRole('button', { name: 'Join', exact: true }).click()
  await expect(page).toHaveURL(/\/welcome$/)
  await expect(page.getByRole('heading', { name: "You're in, Neha" })).toBeVisible()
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

test('people choose their emails, also from the link in an email without signing in', async ({ page, browser }) => {
  const owner = await Api.signUp(uniqueEmail('mail-own'), 'Mail Owner', 'Mail Team')
  const email = uniqueEmail('mail-dev')
  const [dev] = await owner.call('POST', '/members/invite', { emails: [email] })
  await signInUI(page, email)
  await page.goto('/settings/emails')
  await page.getByRole('switch', { name: 'Daily list' }).click()
  await expect(page.getByRole('switch', { name: 'Daily list' })).not.toBeChecked()
  await page.reload()
  await expect(page.getByRole('switch', { name: 'Daily list' })).not.toBeChecked()
  await expect(page.getByRole('switch', { name: 'Projects' })).toBeChecked()

  await owner.call('POST', '/projects', { name: 'Launch', memberIds: [dev.id] })
  const link = await unsubscribeLink(email)
  const out = await (await browser.newContext()).newPage()
  await out.goto(link)
  await out.getByRole('button', { name: 'Stop these emails' }).click()
  await expect(out.getByRole('heading', { name: 'These emails are off' })).toBeVisible()
  await out.context().close()
  await page.reload()
  await expect(page.getByRole('switch', { name: 'Projects' })).not.toBeChecked()
})
