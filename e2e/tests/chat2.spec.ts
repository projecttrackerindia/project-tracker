import AxeBuilder from '@axe-core/playwright'
import { expect, test, type Browser, type Page } from '@playwright/test'
import { newPerson, seedTeam, signInUI } from './helpers'

test.describe.configure({ timeout: 180_000 }) // several people and a hundred messages each

/** Karan (lead), Arjun (dev) and Meera (qa) with their project's chat; Karan and Arjun have the app open. */
async function open(page: Page, browser: Browser, tag: string) {
  const t = await seedTeam(tag)
  const chat = (await t.lead.call<any[]>('GET', '/conversations')).find(c => c.title === 'Mobile app').id as string
  await signInUI(page, t.emails.lead); await page.goto(`/messages?c=${chat}`)
  const other = await newPerson(browser)
  await signInUI(other, t.emails.dev); await other.goto(`/messages?c=${chat}`)
  await expect(page.getByText('Say hello')).toBeVisible(); await expect(other.getByText('Say hello')).toBeVisible()
  await page.waitForTimeout(800)
  return { t, chat, other, box: page.getByPlaceholder('Message Mobile app') }
}
const act = async (page: Page, text: string, name: string) => {
  const row = page.getByLabel('Chat history').locator('.msg', { hasText: text }).last()
  await row.hover(); await row.getByRole('button', { name: 'More', exact: true }).click(); await page.getByRole('menuitem', { name, exact: true }).click()
}
const clean = async (page: Page) => expect((await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa']).analyze()).violations.map(v => `${v.id}: ${v.nodes.map(n => n.target).join(' ')}`)).toEqual([])

test('a group: made, used, muted, changed and left', async ({ page, browser }) => {
  const { t, other } = await open(page, browser, 'grp')
  await page.getByRole('button', { name: 'New message' }).click()
  await page.getByRole('button', { name: 'New group' }).click()
  await page.getByLabel('Group name').fill('Diwali launch')
  await page.getByRole('checkbox', { name: 'Arjun Singh' }).click()
  await clean(page)
  await page.screenshot({ path: 'sweep/x-group-new.png' })
  await page.getByRole('button', { name: 'Create group' }).click()
  await expect(page.locator('.pane-head h2')).toHaveText('Diwali launch')
  await page.getByPlaceholder('Message Diwali launch').fill('Lights on Friday'); await page.keyboard.press('Enter')
  // It is in the other person's list without a reload.
  const line = other.getByLabel('Groups').locator('.convo', { hasText: 'Diwali launch' })
  await expect(line).toContainText('Lights on Friday')
  await line.click(); await expect(other.locator('.msg', { hasText: 'Lights on Friday' })).toBeVisible()

  await other.getByRole('button', { name: 'Diwali launch, chat details' }).click()
  const box = other.getByRole('dialog', { name: 'Diwali launch' })
  await box.getByRole('button', { name: 'Mute for a while' }).click(); await other.getByRole('menuitem', { name: 'Until tomorrow, 9 am' }).click()
  await expect(box.getByText(/Muted until .*9/)).toBeVisible()
  await box.getByRole('radio', { name: 'Mentions' }).click(); await expect(box.getByRole('radio', { name: 'Mentions' })).toBeChecked()
  await clean(other); await other.screenshot({ path: 'sweep/x-group-details.png' })
  await box.getByRole('button', { name: 'Add people' }).click()
  await expect(other.getByText('They will see earlier messages.')).toBeVisible()
  await other.getByRole('checkbox', { name: 'Meera Iyer' }).click(); await other.getByRole('button', { name: 'Add', exact: true }).click()
  await expect(other.getByText('They will see earlier messages.')).toBeHidden(); await expect(other.getByRole('dialog').getByText('Meera Iyer', { exact: true })).toBeVisible()
  expect((await t.qa.call<any[]>('GET', '/conversations')).some(c => c.title === 'Diwali launch')).toBe(true)

  // Karan made it, so he may take people out: the chat closes on Arjun's page at once.
  await page.getByRole('button', { name: 'Diwali launch, chat details' }).click()
  await page.getByRole('button', { name: 'More for Arjun Singh' }).click(); await page.getByRole('menuitem', { name: 'Remove from the group' }).click()
  await page.getByRole('button', { name: 'Remove', exact: true }).click()
  await expect(other.getByText("This chat isn't here")).toBeAttached()
  await page.getByRole('button', { name: 'Leave group' }).click(); await page.getByRole('button', { name: 'Leave', exact: true }).click()
  await expect(page.getByLabel('Groups')).toHaveCount(0)
})

test('mentions from the list, answers with a quote, pins and drafts', async ({ page, browser }) => {
  const { other, box, chat } = await open(page, browser, 'men')
  await box.pressSequentially('Look @me')
  await expect(page.getByRole('option', { name: /Meera Iyer/ })).toHaveAttribute('aria-selected', 'true')
  await clean(page); await page.screenshot({ path: 'sweep/x-mention.png' })
  await page.keyboard.press('Enter'); await expect(box).toHaveValue('Look @Meera Iyer ')
  await page.keyboard.type('and @arj'); await page.getByRole('option', { name: /Arjun Singh/ }).click()
  await expect(box).toHaveValue('Look @Meera Iyer and @Arjun Singh '); await page.keyboard.type('please'); await page.keyboard.press('Enter')
  await expect(other.locator('.msg.tome .at-name.me')).toHaveText('@Arjun Singh'); await expect(other.locator('.msg .at-name')).toHaveCount(2)

  // A name picked in the middle of a text: the caret is behind it at once, so a letter typed quickly lands there.
  await box.fill('Ask  today'); await box.evaluate((b: HTMLTextAreaElement) => b.setSelectionRange(4, 4)); await page.keyboard.type('@arj')
  const option = page.getByRole('option', { name: /Arjun Singh/ }); await expect(option).toBeVisible()
  expect(await option.evaluate(o => { (o as HTMLElement).click(); return document.querySelector<HTMLTextAreaElement>('.composer-wrap textarea')!.selectionStart })).toBe('Ask @Arjun Singh '.length)
  await expect(box).toHaveValue('Ask @Arjun Singh today'); await box.fill('')

  // One's own short message is as low as anybody else's: another page's styles once made it as tall as the window.
  expect((await page.locator('.msg.own', { hasText: 'please' }).boundingBox())!.height).toBeLessThan(120)

  // Answering: the quote stands over the box, goes along, and leads back.
  const row = other.locator('.msg', { hasText: 'please' })
  await row.hover(); await row.getByRole('button', { name: 'Reply', exact: true }).click()
  const theirs = other.getByPlaceholder('Message Mobile app')
  await expect(theirs).toBeFocused(); await expect(other.locator('.quote-bar')).toContainText('Karan Mehta')
  await theirs.fill('On it'); await theirs.press('Enter')
  await expect(other.locator('.quote-bar')).toHaveCount(0)
  await page.locator('.msg', { hasText: 'On it' }).getByRole('button', { name: /Answer to You/ }).click()
  await expect(page.locator('.found')).toContainText('please')

  await act(page, 'On it', 'Pin')
  await expect(other.locator('.pin-bar')).toContainText('On it')
  await other.getByRole('button', { name: '1 pinned' }).click(); await other.getByRole('button', { name: 'Unpin: On it' }).click()
  await expect(page.locator('.pin-bar')).toHaveCount(0)

  // What wasn't sent is still there after a reload, and the list says so.
  await box.fill('Half a thought'); await page.waitForTimeout(500); await page.goto('/messages?c=' + chat)
  await expect(box).toHaveValue('Half a thought')
  await page.getByRole('button', { name: 'New message' }).click(); await page.getByRole('dialog').getByRole('button', { name: /Meera Iyer/ }).click()
  await expect(page.locator('.convo', { hasText: 'Mobile app' })).toContainText('Draft: Half a thought')
})

test('search finds old messages and opens them in their place', async ({ page, browser }) => {
  const { t, chat, other } = await open(page, browser, 'find')
  await t.qa.call('POST', `/conversations/${chat}/messages`, { body: 'The marigold order is confirmed for Pune' })
  for (let i = 0; i < 130; i++) await t.dev.call('POST', `/conversations/${chat}/messages`, { body: `Line ${i}` })
  await t.lead.call('POST', `/conversations/${chat}/read`, {}) // so the chat opens at its end and the old message isn't loaded
  await page.reload(); await expect(page.getByText('Line 129', { exact: true })).toBeVisible({ timeout: 30_000 })
  await expect(page.getByText('marigold')).toHaveCount(0) // not loaded
  await page.getByLabel('Search chats and people').fill('MARIGOLD pune')
  const hit = page.getByLabel('In messages').locator('.hit')
  await expect(hit).toHaveCount(1); await expect(hit.locator('mark')).toHaveText(['marigold', 'Pune'])
  await hit.click()
  const log = page.getByLabel('Chat history')
  await expect(log.locator('.found')).toContainText('marigold'); await expect(log.getByText('Line 5', { exact: true })).toBeVisible()
  await clean(page); await page.screenshot({ path: 'sweep/x-search.png' })
  // Down from there: the rest of the chat follows without a gap.
  for (let i = 0; i < 40 && !await log.getByText('Line 129', { exact: true }).count(); i++) { await log.evaluate(e => { e.scrollTop = e.scrollHeight }); await page.waitForTimeout(120) }
  const lines = await log.locator('.msg-body').allTextContents()
  expect(lines.filter(x => x.startsWith('Line')).map(x => Number(x.slice(5)))).toEqual(Array.from({ length: 130 }, (_, i) => i))
  // Again, and back to the newest with one press. New messages meanwhile are there too.
  await hit.click(); await page.goto(page.url()); await expect(log.locator('.found')).toContainText('marigold')
  await other.getByPlaceholder('Message Mobile app').fill('Fresh one'); await other.keyboard.press('Enter')
  await page.getByTitle('Go to the latest message').click()
  await expect(log.getByText('Fresh one')).toBeVisible()
  await page.getByRole('button', { name: 'Search in this chat' }).click()
  await expect(page.getByPlaceholder('Search in this chat')).toBeFocused()
  await page.keyboard.type('no such word'); await expect(page.getByText('No message matches.')).toBeVisible()
})

test('ticks on thread replies, forwarding, and a task from a message', async ({ page, browser }) => {
  const { other, box } = await open(page, browser, 'thr')
  await box.fill('Who tests the release?'); await box.press('Enter')
  const row = other.locator('.msg', { hasText: 'Who tests' })
  await row.hover(); await row.getByRole('button', { name: 'Reply in thread' }).click()
  await other.getByLabel('Reply in thread').fill('I do'); await other.keyboard.press('Enter')
  const reply = other.getByLabel('Thread', { exact: true }).locator('.msg', { hasText: 'I do' })
  await expect(reply.locator('.ticks')).toHaveAttribute('data-status', 'delivered')
  await page.bringToFront(); await page.getByRole('button', { name: '1 reply' }).click()
  await expect(reply.locator('.ticks')).toHaveAttribute('data-status', 'seen')
  await expect(reply).toContainText('Seen by 1')
  await page.getByRole('button', { name: 'Close thread' }).click()

  await act(page, 'Who tests', 'Forward')
  await page.getByLabel('Forward to').fill('meera'); await page.getByRole('checkbox', { name: 'Meera Iyer' }).click()
  await clean(page); await page.screenshot({ path: 'sweep/x-forward.png' })
  await page.getByRole('dialog').getByRole('button', { name: 'Forward', exact: true }).click()
  await expect(page.getByText('Forwarded.')).toBeVisible(); await page.getByRole('button', { name: 'Open', exact: true }).click()
  await expect(page.locator('.pane-head h2')).toHaveText('Meera Iyer'); await expect(page.locator('.msg-note')).toContainText('Forwarded')

  await page.getByLabel('Conversations').locator('.convo', { hasText: 'Mobile app' }).click()
  await act(page, 'Who tests', 'Create a task from this message')
  await expect(page.getByLabel('What needs doing?')).toHaveValue('Who tests the release?')
  await page.getByRole('button', { name: 'Create task' }).click()
  await expect(other.getByLabel('Chat history').locator('.msg-task')).toContainText('Who tests the release?') // under the message, for everyone
})
