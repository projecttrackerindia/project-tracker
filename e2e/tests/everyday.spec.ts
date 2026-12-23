import { expect, test } from '@playwright/test'
import { newPerson, seedTeam, signInUI, today } from './helpers'

const nice = (d = today()) => { const x = new Date(d + 'T00:00:00'); return `${x.toLocaleDateString('en-US', { weekday: 'long' })}, ${x.getDate()} ${x.toLocaleDateString('en-US', { month: 'short' })}` }

test('people can change exactly the tasks the server lets them change', async ({ page }) => {
  const t = await seedTeam('may')
  await t.lead.call('POST', '/tasks', { projectId: t.project.id, title: 'Not mine', dueDate: today() })
  await t.dev.call('POST', '/tasks', { projectId: t.project.id, title: 'Made by me', dueDate: today() })
  await signInUI(page, t.emails.dev)
  await page.goto(`/tasks?project=${t.project.id}`)
  await expect(page.getByRole('checkbox', { name: 'Mark Made by me done' })).toBeEnabled()
  await expect(page.getByRole('checkbox', { name: 'Mark Not mine done' })).toBeDisabled()
  await page.goto(`/board?project=${t.project.id}`)
  await expect(page.getByRole('button', { name: 'Move Made by me' })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Not mine' })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Move Not mine' })).toHaveCount(0)
  await page.goto('/calendar?view=agenda')
  await page.getByRole('button', { name: /Not mine/ }).first().click()
  await expect(page.getByRole('dialog', { name: 'Not mine' }).getByRole('link', { name: 'Open task' })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Mark done' })).toHaveCount(0)
})

test('a start date can be cleared and a mention reaches the person', async ({ page, browser }) => {
  const t = await seedTeam('say')
  const task = await t.lead.call<{ id: string }>('POST', '/tasks', { projectId: t.project.id, title: 'Plan it', startDate: today(), dueDate: today() })
  await signInUI(page, t.emails.lead)
  await page.goto(`/tasks/${task.id}`)
  const start = page.getByLabel('Start date')
  await start.fill(''); await start.press('Tab')
  await expect.poll(async () => (await t.lead.call<{ task: { startDate: string | null } }>('GET', `/tasks/${task.id}`)).task.startDate).toBeNull()
  await page.getByLabel('Write a comment').fill('@Arjun can you look?')
  await page.getByRole('button', { name: 'Send', exact: true }).click()
  await expect(page.getByText('@Arjun can you look?')).toBeVisible()
  const dev = await newPerson(browser)
  await signInUI(dev, t.emails.dev)
  await dev.goto('/notifications?show=mentions')
  await expect(dev.getByText(/mentioned you in Plan it/)).toBeVisible()
})

test('hours without a task can be lowered, and their notes are kept', async ({ page }) => {
  const t = await seedTeam('misc')
  await t.dev.call('POST', '/time', { date: today(), hours: 3, note: 'Hiring' })
  await signInUI(page, t.emails.dev)
  await page.goto('/time')
  const c = page.getByRole('textbox', { name: `Other work, ${nice()}` })
  await expect(c).toHaveValue('3')
  await c.fill('1.25'); await c.press('Enter')
  const entries = async () => (await t.dev.call<{ rows: { taskId: string | null; entries: { hours: number; note: string }[] }[] }>('GET', '/time/week')).rows.find(r => !r.taskId)?.entries.map(e => [e.hours, e.note]) ?? []
  await expect.poll(entries).toEqual([[1.25, 'Hiring']])
  await expect(c).toHaveValue('1.25')
  await c.fill(''); await c.press('Enter')
  await expect.poll(entries).toEqual([])
})

test('a lead reminds people who have not sent their timesheet, once a day', async ({ page }) => {
  const t = await seedTeam('nudge')
  await signInUI(page, t.emails.lead)
  await page.goto('/time?tab=team')
  await page.getByRole('button', { name: 'Send reminder' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Send reminder' }).click()
  await expect(page.getByRole('status').filter({ hasText: /Reminder sent/ })).toBeVisible()
  await expect(page.getByText('Reminded today')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Send reminder' })).toHaveCount(0)
  expect((await t.dev.call<{ items: { kind: string }[] }>('GET', '/notifications')).items.filter(n => n.kind === 'timesheet-reminder')).toHaveLength(1)
})

test('your declined request shows on the leave page, loaded with a few requests', async ({ page }) => {
  const t = await seedTeam('declined')
  const d = new Date(); d.setDate(d.getDate() + 10)
  const day = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
  const l = await t.dev.call<{ id: string }>('POST', '/leave', { type: 'Sick', startDate: day, endDate: day })
  await t.lead.call('POST', `/leave/${l.id}/decline`, { note: '' })
  await signInUI(page, t.emails.dev)
  await page.goto('/leave')
  await expect(page.getByText('Declined', { exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: /Cancel sick leave/ })).toHaveCount(0)
})
