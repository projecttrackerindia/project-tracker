import { createHmac } from 'node:crypto'
import AxeBuilder from '@axe-core/playwright'
import { expect, test, type Page } from '@playwright/test'
import { Api, codeFor, lastCodeAt, newPerson, signInUI, signUpUI, sql, uniqueEmail } from './helpers'

/** What an authenticator app shows (RFC 6238). */
function appCode(key: string, ahead = 0) {
  const bits = [...key.replace(/\s/g, '')].map(c => 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'.indexOf(c).toString(2).padStart(5, '0')).join('')
  const secret = Buffer.from(bits.match(/.{8}/g)!.map(b => parseInt(b, 2)))
  const step = Buffer.alloc(8); step.writeBigInt64BE(BigInt(Math.floor(Date.now() / 30000) + ahead))
  const mac = createHmac('sha1', secret).update(step).digest()
  return String((mac.readUInt32BE(mac[19] & 15) & 0x7fffffff) % 1e6).padStart(6, '0')
}
/** On a computer and on a phone: readable for everybody, and nothing sticks out at the side. */
const looksRight = async (page: Page, name: string) => {
  await expect(page.locator('.skeleton')).toHaveCount(0)
  for (const [size, width, height] of [['desktop', 1440, 900], ['phone', 390, 844]] as const) {
    await page.setViewportSize({ width, height })
    await page.screenshot({ path: test.info().outputPath(`${name}-${size}.png`) })
    const bad = (await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa']).analyze()).violations
    expect(bad.map(v => `${v.id}: ${v.nodes.map(n => n.target).join(', ')}`), `${name} ${size}`).toEqual([])
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `${name} ${size}`).toBe(true)
  }
  await page.setViewportSize({ width: 1440, height: 900 })
}
async function setUp(page: Page, email: string) {
  await page.getByRole('button', { name: 'Set it up' }).click()
  const box = page.getByRole('dialog')
  const at = await lastCodeAt(email)
  await box.getByRole('button', { name: 'Email me a code' }).click()
  await box.getByLabel('Code from your email').fill(await codeFor(email, at))
  await box.getByRole('button', { name: 'Next' }).click()
  await expect(box.getByRole('img', { name: /Square code/ })).toBeVisible()
  const key = (await box.locator('.s-key').textContent())!
  await box.getByLabel('Code from the app').fill(appCode(key))
  await looksRight(page, 'app')
  await box.getByRole('button', { name: 'Turn it on' }).click()
  await expect(box.getByRole('list', { name: 'Recovery codes' }).getByRole('listitem')).toHaveCount(10)
  const codes = await box.getByRole('list', { name: 'Recovery codes' }).getByRole('listitem').allTextContents()
  await looksRight(page, 'codes')
  await expect(box.getByRole('button', { name: 'Done' })).toBeDisabled()
  await box.getByRole('checkbox').check()
  await box.getByRole('button', { name: 'Done' }).click()
  return { key, codes }
}
async function toSecond(page: Page, email: string) {
  await page.goto('/sign-in')
  await page.getByLabel('Work email').fill(email)
  const t = await lastCodeAt(email)
  await page.getByRole('button', { name: 'Email me a code' }).click()
  await page.getByLabel('6-digit code').fill(await codeFor(email, t))
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('heading', { name: 'One more step' })).toBeVisible()
}

test('a second step is set up, asked for, and replaced by a recovery code', async ({ page, browser }) => {
  const email = uniqueEmail('second')
  await signUpUI(page, { name: 'Asha Rao', email, team: 'Second' })
  await page.goto('/settings/devices')
  await looksRight(page, 'devices')
  const { key, codes } = await setUp(page, email)
  await expect(page.getByText('10 of 10 left', { exact: false })).toBeVisible()

  const other = await newPerson(browser)
  await toSecond(other, email)
  await looksRight(other, 'one-more-step')
  await other.getByLabel('Code from the app').fill(appCode(key) === '000000' ? '111111' : '000000')
  await other.getByRole('button', { name: 'Sign in' }).click()
  await expect(other.getByRole('alert')).toContainText("isn't right")
  await other.getByLabel('Code from the app').fill(appCode(key, 1)) // the one now was used for turning it on
  await other.getByRole('button', { name: 'Sign in' }).click()
  await expect(other.locator('header.hdr')).toBeVisible()
  await other.context().close()

  const third = await newPerson(browser)
  await toSecond(third, email)
  await third.getByRole('button', { name: "I don't have my phone" }).click()
  await third.getByLabel('Recovery code').fill(codes[0].toLowerCase())
  await third.getByRole('button', { name: 'Sign in' }).click()
  await expect(third.locator('header.hdr')).toBeVisible()
  await third.context().close()

  await page.reload()
  await expect(page.getByText('9 of 10 left', { exact: false })).toBeVisible()
  await page.getByRole('button', { name: 'Turn off' }).click()
  await page.getByLabel('Code from your app').fill(codes[1])
  await page.getByRole('dialog').getByRole('button', { name: 'Turn it off' }).click()
  await expect(page.getByRole('button', { name: 'Set it up' })).toBeVisible()
})

test('an owner sets the rules, and people without a second step are asked for it', async ({ page, browser }) => {
  const email = uniqueEmail('rules'), dev = uniqueEmail('rules-dev')
  await signUpUI(page, { name: 'Omar Owner', email, team: 'Rules' })
  await page.goto('/settings/security')
  await page.getByRole('button', { name: 'Only allow e2e.test' }).click()
  await page.getByLabel('Second step').click()
  await page.getByRole('option', { name: 'Everyone' }).click()
  await expect(page.getByText('1 person has to set it up. They get 7 days.')).toBeVisible()
  await looksRight(page, 'rules')
  await page.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByText('Saved.')).toBeVisible()
  await page.goto('/')
  await expect(page.getByText('Rules asks for a second step when you sign in.', { exact: false })).toBeVisible()

  await page.goto('/settings/team')
  await page.getByRole('button', { name: 'Invite', exact: true }).click()
  await page.getByRole('dialog').getByLabel('Emails').fill('someone@elsewhere.test')
  await page.getByRole('button', { name: /^Send/ }).click()
  await expect(page.getByText('only allows addresses at e2e.test', { exact: false })).toBeVisible()

  const owner = await Api.login(email)
  await owner.call('POST', '/members/invite', { emails: [dev] })
  const p = await newPerson(browser)
  await signInUI(p, dev, 'Dev Worker')
  await sql(`update "Workspaces" set "SecondStepSince" = now() - interval '8 days' where "Id" = $1`, [owner.me.workspaceId])
  await p.goto('/tasks')
  await expect(p.getByRole('heading', { name: 'Rules asks for a second step' })).toBeVisible()
  await looksRight(p, 'needed')
  await setUp(p, dev)
  await expect(p.locator('header.hdr')).toBeVisible()
  await p.context().close()
})

test('signing everyone out works at once', async ({ page, browser }) => {
  const email = uniqueEmail('out'), dev = uniqueEmail('out-dev')
  await signUpUI(page, { name: 'Omar Owner', email, team: 'Out' })
  await (await Api.login(email)).call('POST', '/members/invite', { emails: [dev] })
  const p = await newPerson(browser)
  await signInUI(p, dev, 'Dev Worker')
  await page.goto('/settings/security')
  await page.getByRole('button', { name: 'Sign everyone out' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Sign everyone out' }).click()
  await expect(page.getByText('2 devices were signed out.')).toBeVisible()
  await p.getByRole('link', { name: 'Tasks', exact: true }).first().click()
  await expect(p).toHaveURL(/sign-in/)
  await p.context().close()
})

test('an invitation is asked about, can wait, and can be turned down', async ({ page }) => {
  const email = uniqueEmail('asked')
  await Api.signUp(email, 'Asha Rao', 'Own team')
  const one = await Api.signUp(uniqueEmail('one'), 'Bose', 'First firm'), two = await Api.signUp(uniqueEmail('two'), 'Cyrus', 'Second firm')
  await one.call('POST', '/members/invite', { emails: [email] })
  const [link] = await two.call('POST', '/members/invite', { emails: [email] })
  await page.goto('/sign-in')
  await page.getByLabel('Work email').fill(email)
  const t = await lastCodeAt(email)
  await page.getByRole('button', { name: 'Email me a code' }).click()
  await page.getByLabel('6-digit code').fill(await codeFor(email, t))
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('heading', { name: 'Second firm invited you' })).toBeVisible()
  await looksRight(page, 'asked')
  await page.getByRole('button', { name: 'Not now' }).click()
  await expect(page.getByRole('heading', { name: 'First firm invited you' })).toBeVisible()
  await page.getByRole('button', { name: 'Say no to this invitation' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Say no' }).click()
  await expect(page.locator('header.hdr')).toBeVisible() // still in their own team
  await page.goto('/settings/devices')
  await expect(page.getByText('Second firm')).toBeVisible(); await expect(page.getByText('First firm')).toHaveCount(0)
  await page.goto(`/invitation/${link.id}`)
  await page.getByRole('button', { name: 'Join', exact: true }).click()
  await expect(page).toHaveURL(/welcome/)
  await expect(page.getByRole('heading', { name: /You're in, Asha/ })).toBeVisible()
  await page.goto(`/invitation/${link.id}`)
  await expect(page.getByRole('heading', { name: "This invitation isn't open for you" })).toBeVisible()
})

test('a tab that shows another workspace starts again in the right one', async ({ page, context }) => {
  const email = uniqueEmail('tabs')
  await Api.signUp(email, 'Asha Rao', 'Alpha tabs')
  const two = await Api.signUp(uniqueEmail('beta'), 'Cyrus', 'Beta tabs')
  const [m] = await two.call('POST', '/members/invite', { emails: [email] })
  const me = await Api.login(email); await me.call('POST', `/me/invitations/${m.id}/join`)
  await signInUI(page, email)
  const other = await context.newPage(); await other.goto('/')
  await other.getByRole('button', { name: 'Your menu' }).click()
  const to = (await other.getByRole('menuitem', { name: 'Alpha tabs' }).locator('svg').count()) ? 'Beta tabs' : 'Alpha tabs'
  await Promise.all([other.waitForEvent('load'), other.getByRole('menuitem', { name: to }).click()])
  await expect(other.locator('header.hdr')).toBeVisible()
  const again = page.waitForEvent('load')
  await page.getByRole('link', { name: 'Tasks', exact: true }).first().click()
  await again
  await page.getByRole('button', { name: 'Your menu' }).click()
  await expect(page.getByRole('menuitem', { name: to }).locator('svg')).toHaveCount(1)
})

test('while someone guesses at an address its codes are longer, and still let the person in', async ({ page }) => {
  const email = uniqueEmail('guessed')
  await Api.signUp(email, 'Asha Rao', 'Guessed')
  await sql(`insert into "LoginCodes" ("Id", "Email", "CodeHash", "Salt", "ExpiresAt", "Attempts", "CreatedAt") values (gen_random_uuid(), $1, '\\x00', '\\x00', now(), 10, now())`, [email])
  await page.goto('/sign-in')
  await page.getByLabel('Work email').fill(email)
  const t = await lastCodeAt(email)
  await page.getByRole('button', { name: 'Email me a code' }).click()
  await page.getByLabel('Code from the email').fill((await codeFor(email, t)).toLowerCase())
  await looksRight(page, 'letters')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.locator('header.hdr')).toBeVisible()
})

test('temporary addresses are turned down in plain words', async ({ page }) => {
  await page.goto('/sign-up')
  await page.getByLabel('Your name').fill('Asha Rao'); await page.getByLabel('Work email').fill('asha@mailinator.com'); await page.getByLabel('Team or company name').fill('Quick')
  await page.getByRole('checkbox').check()
  await page.getByRole('button', { name: 'Email me a code' }).click()
  await expect(page.getByRole('alert')).toContainText("Temporary email addresses can't be used")
})
