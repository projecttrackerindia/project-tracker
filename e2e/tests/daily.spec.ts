import { expect, test } from '@playwright/test'
import { CALM, contrast, dayNumber, LOOKS, lookFor, paint, type Part } from '../../app/src/daily-looks'
import { Api, signInUI, uniqueEmail } from './helpers'

const parts: Part[] = ['morning', 'afternoon', 'evening']
const apart = (a: string, b: string) => Math.hypot(...[1, 3, 5].map(i => parseInt(a.slice(i, i + 2), 16) - parseInt(b.slice(i, i + 2), 16)))

test('31 days in a row all look different, and neighbours are never alike', () => {
  for (let d = 0; d < 400; d++) {
    const month = Array.from({ length: 31 }, (_, i) => lookFor(new Date(2027, 0, 1 + d + i)))
    expect(new Set(month.map(l => l.name)).size).toBe(31)
    expect(new Set(month.map(l => l.scene + l.bg.join() + l.art.join())).size).toBe(31)
    expect(month[0].scene).not.toBe(month[1].scene)
    expect(apart(month[0].bg[1], month[1].bg[1]), `${month[0].name} / ${month[1].name}`).toBeGreaterThan(60)
  }
  expect(dayNumber(new Date(2027, 0, 1, 0, 5))).toBe(dayNumber(new Date(2027, 0, 1, 23, 55)))
})

test('text reads well in every look, morning to evening', () => {
  for (const l of [...LOOKS, ...Object.values(CALM)]) for (const part of parts) {
    const v = paint(l, part), at = `${l.name}, ${part}`
    for (const on of [v.bg1, v.bg2, v.chip]) { expect(contrast(v.soft, on), at).toBeGreaterThan(5); expect(contrast(v.ink, on), at).toBeGreaterThan(5.4) }
    expect(contrast(v.ink, v.btn), at).toBeGreaterThan(6); expect(contrast(v['solid-ink'], v.solid), at).toBeGreaterThan(6)
  }
})

test('people can choose a calm header, and it is there from the start next time', async ({ page }) => {
  const email = uniqueEmail('look'); await Api.signUp(email, 'Asha Look', 'Look Co')
  await page.route('**/api/theme', r => r.fulfill({ json: null })) // a festival, such as Christmas, colours the header itself
  await signInUI(page, email, undefined, '/settings/profile')
  const hdr = page.locator('header.hdr'), bar = page.locator('meta[name="theme-color"]')
  const height = (await hdr.boundingBox())!.height
  await page.getByRole('combobox', { name: 'Header look' }).click(); await page.getByRole('option', { name: 'Calm light' }).click()
  await expect(bar).toHaveAttribute('content', CALM.light.bg[0]); await expect(hdr.locator('.day-art')).toHaveCount(0)
  expect((await hdr.boundingBox())!.height).toBe(height)
  await page.reload(); await expect(bar).toHaveAttribute('content', CALM.light.bg[0])
  await page.getByRole('combobox', { name: 'Header look' }).click(); await page.getByRole('option', { name: 'New every day' }).click()
  await expect(hdr.locator('.day-art')).toHaveCount(1)
})
