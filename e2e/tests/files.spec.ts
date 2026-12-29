import { expect, test, type Page } from '@playwright/test'
import crypto from 'node:crypto'
import fs from 'node:fs'
import { newPerson, seedTeam, signInUI } from './helpers'

const MB = 1048576
const sha = (b: Buffer) => crypto.createHash('sha256').update(b).digest('hex')
const parts = (page: Page) => { const seen: number[] = []; page.on('response', r => { const m = /\/uploads\/[^/]+\/parts\/(\d+)$/.exec(r.url()); if (m && r.status() === 204) seen.push(+m[1]) }); return seen }
/** Lets the first part through and holds the rest until released. */
async function holdAfterFirst(page: Page) {
  let open = false
  await page.route(/\/uploads\/[^/]+\/parts\/[1-9]\d*$/, async r => { while (!open) await new Promise(x => setTimeout(x, 50)); await r.continue().catch(() => {}) })
  return () => { open = true }
}
const upload = (page: Page, ...files: { name: string; mimeType?: string; buffer: Buffer }[]) => page.getByLabel('Choose files').setInputFiles(files.map(f => ({ mimeType: 'application/octet-stream', ...f })))
async function setup(page: Page, tag: string) {
  const t = await seedTeam(tag)
  const chat = (await t.lead.call<any[]>('GET', '/conversations')).find(c => c.title === 'Mobile app')
  await signInUI(page, t.emails.lead); await page.goto(`/messages?c=${chat.id}`)
  await expect(page.getByText('Say hello')).toBeVisible()
  return { t, chat }
}
const picture = (page: Page) => page.evaluate(async () => { const c = document.createElement('canvas'); c.width = 1200; c.height = 800; const x = c.getContext('2d')!; x.fillStyle = '#7b4fe8'; x.fillRect(0, 0, 1200, 800); x.fillStyle = '#ffd54a'; x.fillRect(200, 200, 500, 300); return c.toDataURL('image/png').split(',')[1] }).then(b => Buffer.from(b, 'base64'))
const PDF = Buffer.from('%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF')

test('files: a big one goes on while you walk around, and arrives whole', async ({ page, browser }) => {
  const { t, chat } = await setup(page, 'fbig')
  const release = await holdAfterFirst(page), data = crypto.randomBytes(12 * MB + 345)
  await upload(page, { name: 'site-survey.bin', buffer: data })
  await page.getByPlaceholder('Message Mobile app').fill('The survey, all of it')
  await page.getByRole('button', { name: 'Send', exact: true }).click()
  const row = page.getByRole('list', { name: 'Uploads' }).getByRole('listitem')
  await expect(row).toContainText('site-survey.bin'); await expect(row).toContainText('of 12.0 MB')
  await expect(page.locator('.up-tray')).toHaveCount(0) // shown in its own chat
  await page.getByRole('link', { name: 'My work' }).first().click()
  const tray = page.getByRole('region', { name: 'Uploads' })
  await expect(tray).toContainText('To Mobile app'); await expect(tray).toContainText('Uploading 1 file')
  await page.screenshot({ path: 'sweep/x-files-tray.png' })
  release()
  await expect(tray).toHaveCount(0, { timeout: 20_000 })
  const other = await newPerson(browser)
  await signInUI(other, t.emails.dev); await other.goto(`/messages?c=${chat.id}`)
  await expect(other.locator('.msg', { hasText: 'The survey, all of it' })).toHaveCount(1)
  const down = other.waitForEvent('download')
  await other.getByRole('button', { name: 'Download site-survey.bin' }).click()
  expect(sha(fs.readFileSync(await (await down).path()))).toBe(sha(data))
})

test('files: pause, a broken connection, and a reload in the middle', async ({ page, context }) => {
  await setup(page, 'fstop')
  let release = await holdAfterFirst(page)
  const done = parts(page), data = crypto.randomBytes(12 * MB)
  await upload(page, { name: 'video.bin', buffer: data })
  await page.getByPlaceholder('Message Mobile app').fill('Watch this')
  await page.getByRole('button', { name: 'Send', exact: true }).click()
  await expect.poll(() => done).toEqual([0])
  await page.getByRole('button', { name: 'Pause video.bin' }).click()
  await expect(page.getByText(/Paused at \d+%/)).toBeVisible()
  await page.getByRole('button', { name: 'Continue video.bin' }).click()
  await expect(page.getByText(/of 12.0 MB/)).toBeVisible()
  await context.setOffline(true); await page.waitForTimeout(300)
  release(); await expect(page.getByText('Waiting for the internet. It goes on by itself.')).toBeVisible({ timeout: 20_000 })
  await page.unroute(/\/uploads\/[^/]+\/parts\/[1-9]\d*$/); release = await holdAfterFirst(page)
  await context.setOffline(false)
  await expect(page.getByText(/of 12.0 MB/)).toBeVisible()

  await page.reload()
  const tray = page.getByRole('region', { name: 'Uploads' })
  await expect(tray).toContainText('1 file not finished')
  await page.screenshot({ path: 'sweep/x-files-reload.png' })
  release()
  await tray.getByRole('button', { name: 'Continue', exact: true }).click()
  await expect(page.locator('.msg', { hasText: 'Watch this' }).getByRole('button', { name: 'Download video.bin' })).toBeVisible({ timeout: 20_000 })
  expect(done.filter(n => n === 0)).toHaveLength(1) // what had arrived was not sent again
  await page.reload(); await expect(page.locator('.msg', { hasText: 'Watch this' })).toHaveCount(1); await page.waitForTimeout(500)
  await expect(tray).toHaveCount(0)

  // Cancelling puts the words back.
  await page.unroute(/\/uploads\/[^/]+\/parts\/[1-9]\d*$/); await holdAfterFirst(page)
  await upload(page, { name: 'wrong.bin', buffer: data })
  await page.getByPlaceholder('Message Mobile app').fill('Not this one')
  await page.getByRole('button', { name: 'Send', exact: true }).click()
  await page.getByRole('button', { name: 'Cancel wrong.bin' }).click()
  await expect(page.getByPlaceholder('Message Mobile app')).toHaveValue('Not this one')
})

test('files: pictures, PDF and code are shown safely, programs refused, caution before a download', async ({ page, browser }) => {
  const { t, chat } = await setup(page, 'fshow')
  const other = await newPerson(browser)
  await signInUI(other, t.emails.dev)
  await upload(page, { name: 'design.png', mimeType: 'image/png', buffer: await picture(page) }, { name: 'plan.pdf', mimeType: 'application/pdf', buffer: PDF }, { name: 'build.js', buffer: Buffer.from('const app = "ours"\nconsole.log(app)\n') },
    { name: 'photo.jpg', buffer: Buffer.from('MZ\x90\x00 not a photo at all') })
  await expect(page.locator('.toast')).toContainText('photo.jpg: ')
  await expect(page.locator('.draft')).toHaveCount(3)
  await page.getByRole('button', { name: 'Send', exact: true }).click()
  await expect(page.locator('.msg').getByRole('img', { name: 'design.png' })).toBeVisible()
  await other.goto(`/messages?c=${chat.id}`)
  await expect(other.getByRole('img', { name: 'design.png' })).toBeVisible()
  expect(await other.getByRole('img', { name: 'design.png' }).evaluate((i: HTMLImageElement) => i.naturalWidth)).toBe(640) // the small preview, not the original
  await expect(other.getByRole('button', { name: 'Open build.js' })).toContainText('Be careful')
  await other.screenshot({ path: 'sweep/x-files-cards.png' })

  await other.getByRole('button', { name: 'Open design.png' }).click()
  await expect(other.getByRole('dialog')).toContainText('Ready')
  expect(await other.getByRole('dialog').getByRole('img').evaluate((i: HTMLImageElement) => i.decode().then(() => i.naturalWidth))).toBe(1200)
  await other.keyboard.press('Escape')
  await other.getByRole('button', { name: 'Open plan.pdf' }).click()
  await expect(other.getByRole('dialog').locator('iframe, p:has-text("Save it to open it")').first()).toBeVisible()
  await other.screenshot({ path: 'sweep/x-files-pdf.png' })
  await other.keyboard.press('Escape')
  await other.getByRole('button', { name: 'Open build.js' }).click()
  await expect(other.getByRole('dialog').locator('pre')).toContainText('console.log(app)')
  await other.getByRole('dialog').getByRole('button', { name: 'Save', exact: true }).click()
  const ask = other.getByRole('dialog', { name: 'Be careful with this file' })
  await expect(ask).toContainText('Sent by Karan Mehta')
  await other.screenshot({ path: 'sweep/x-files-careful.png' })
  const down = other.waitForEvent('download')
  await ask.getByRole('button', { name: 'Download anyway' }).click()
  expect((await down).suggestedFilename()).toBe('build.js.txt') // opens as text, doesn't run
})

test('files: what the server blocks is erased, said plainly, and the rest still goes', async ({ page }) => {
  // The browser's own look is switched off, as someone tampering with it would.
  await page.route('**/api/files/space', async r => { const x = await r.fetch(); await r.fulfill({ response: x, json: { ...await x.json(), programs: 'Warn' } }) })
  const { t } = await setup(page, 'fbad')
  await upload(page, { name: 'setup.exe', buffer: Buffer.concat([Buffer.from('MZ'), crypto.randomBytes(3000)]) }, { name: 'notes.txt', buffer: Buffer.from('Fine words') })
  await expect(page.locator('.draft', { hasText: 'setup.exe' })).toContainText('be careful')
  await page.getByRole('button', { name: 'Send', exact: true }).click()
  await expect(page.locator('.up-row.bad')).toContainText('setup.exe')
  await page.screenshot({ path: 'sweep/x-files-blocked.png' })
  await page.getByRole('button', { name: 'Remove setup.exe' }).click()
  await expect(page.locator('.msg').getByRole('button', { name: 'Open notes.txt' })).toBeVisible()
  await expect(page.locator('.msg')).toHaveCount(1); await expect(page.getByText('setup.exe')).toHaveCount(0)
  const log = await t.owner.call<any>('GET', '/audit')
  expect(JSON.stringify(log)).toContain('file.blocked'); expect(JSON.stringify(log)).not.toContain('setup.exe')
})

test('files: on a task, counted on its card, found again and removed', async ({ page }) => {
  const { t } = await setup(page, 'ftask')
  await page.goto(`/tasks/${t.task.id}`)
  await expect(page.getByText('Drop files here, paste a screenshot, or add them.')).toBeVisible()
  await upload(page, { name: 'Electricity bill.pdf', mimeType: 'application/pdf', buffer: PDF })
  const files = page.locator('section', { has: page.getByRole('heading', { name: /^Files/ }) })
  await expect(files.getByText('Electricity bill.pdf')).toBeVisible()
  // Pasted, like a screenshot, and dropped.
  const give = (kind: 'paste' | 'drop', name: string) => page.evaluate(([k, n]) => {
    const d = new DataTransfer(); d.items.add(new File(['some words'], n, { type: 'text/plain' }))
    if (k === 'paste') document.body.dispatchEvent(new ClipboardEvent('paste', { clipboardData: d, bubbles: true, cancelable: true })); else document.querySelector('.task-main')!.dispatchEvent(new DragEvent('drop', { dataTransfer: d, bubbles: true, cancelable: true }))
  }, [kind, name])
  await give('paste', 'pasted.txt'); await expect(files.getByText('pasted.txt')).toBeVisible()
  await give('drop', 'dropped.txt'); await expect(files.getByText('dropped.txt')).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Files 3' })).toBeVisible()
  await page.screenshot({ path: 'sweep/x-files-task.png', fullPage: true })

  await page.goto(`/board?project=${t.project.id}`)
  await expect(page.locator('.task-card', { hasText: 'Offline cart sync' }).getByTitle('3 files')).toBeVisible()
  await page.getByRole('navigation', { name: 'Views' }).getByRole('link', { name: 'Files' }).click()
  await expect(page.getByRole('list', { name: 'Files' }).getByRole('listitem')).toHaveCount(3)
  await page.getByLabel('Search files').fill('bill')
  await expect(page.getByRole('list', { name: 'Files' }).getByRole('listitem')).toHaveCount(1)
  await expect(page).toHaveURL(/q=bill/)
  await page.screenshot({ path: 'sweep/x-files-list.png' })
  await page.getByRole('button', { name: 'Remove Electricity bill.pdf' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Remove' }).click()
  await expect(page.getByText('No files match')).toBeVisible()
})

test('files: an admin chooses what happens to programs, and sees the space used', async ({ page }) => {
  const t = await seedTeam('fset')
  await signInUI(page, t.emails.owner, undefined, '/settings/workspace')
  await expect(page.getByText(/used by your workspace/)).toBeVisible()
  await page.getByRole('combobox', { name: 'Programs and scripts' }).click()
  await page.getByRole('option', { name: 'Warn before opening' }).click()
  await page.getByRole('button', { name: /^Save/ }).click()
  await expect(page.locator('.toast')).toContainText('Saved')
  expect((await t.dev.call('GET', '/files/space')).programs).toBe('Warn')
})

test('files: a program in an ordinary zip is refused with the way out, and goes once an admin allows it', async ({ page }) => {
  const { t, chat } = await setup(page, 'fjarzip')
  const zip = fs.readFileSync('tests/samples/jar-in-a-zip.zip')
  await upload(page, { name: 'api-build.zip', buffer: zip })
  const why = page.getByText(/doesn't allow these, not even in a zip or with a password\. An admin can change this in Settings, General, Files\./)
  await expect(why.first()).toBeVisible()
  if (process.env.LOOK) await page.screenshot({ path: '/tmp/look/zip-refused.png' })
  await t.owner.call('PUT', '/workspace', { ...await t.owner.call<any>('GET', '/workspace'), programFiles: 'Warn' })
  await page.goto(`/messages?c=${chat.id}`); await page.reload()
  await upload(page, { name: 'api-build.zip', buffer: zip })
  await page.getByPlaceholder('Message Mobile app').fill('The new build')
  await page.getByRole('button', { name: 'Send', exact: true }).click()
  const msg = page.locator('.msg', { hasText: 'The new build' })
  await expect(msg).toContainText('api-build.zip'); await expect(msg).toContainText('Be careful', { timeout: 20_000 })
  if (process.env.LOOK) await page.screenshot({ path: '/tmp/look/zip-sent.png' })
})

test('files: badges and buttons stand in one line, whoever sent the file', async ({ page }) => {
  const { t, chat } = await setup(page, 'fline')
  const send = async (p: Page, name: string) => { await upload(p, { name, buffer: Buffer.from('notes') }); await p.getByRole('button', { name: 'Send', exact: true }).click(); await expect(p.locator('.msg', { hasText: name })).toHaveCount(1) }
  await send(page, 'mine.txt')
  const other = await newPerson(page.context().browser()!); await signInUI(other, t.emails.dev); await other.goto(`/messages?c=${chat.id}`); await send(other, 'theirs.txt')
  await other.goto('/files'); await expect(other.locator('.f-line')).toHaveCount(2); await expect(other.locator('.f-line .f-badge')).toHaveCount(2)
  const x = await other.locator('.f-line').evaluateAll(l => l.map(r => [Math.round(r.querySelector('.f-badge')!.getBoundingClientRect().left), r.querySelectorAll('.tiny-btn').length]))
  expect(x[0][0]).toBe(x[1][0]); expect(x[0][1]).not.toBe(x[1][1])
  if (process.env.LOOK) await other.screenshot({ path: '/tmp/look/files-line.png' })
})
