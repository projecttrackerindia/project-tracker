import { useCallback, useSyncExternalStore } from 'react'
import { useSearchParams } from 'react-router-dom'
import { get, post } from './api'
import { useConfirm } from './controls'
import { addDays, changed, fmtDate, parseDate, todayIso, useAction, useAuth, useData, useDirectory, useToast, weekStartOf } from './lib'
import type { Timer, WorkspaceSettings } from './types'

export const SHEET_TONE: Record<string, string> = { Draft: 'yellow', Submitted: 'lavender', Approved: 'mint', Returned: 'coral' }
export const SHEET_LABEL: Record<string, string> = { Draft: 'Not sent', Submitted: 'Waiting for approval', Approved: 'Approved', Returned: 'Sent back' }

/** Hours to the minute people typed: 1.25, 7.5, 8. */
export const num = (n: number) => String(Math.round(n * 100) / 100)
export const h = (n: number) => `${num(n)}h`
export const days = (n: number) => `${num(n)} day${n === 1 ? '' : 's'}`

/** Reads hours the way people type them: 2, 1.5, 1,5, 1:30, 1h 30m, 45m. Empty is 0; null means it can't be read. */
export function readHours(s: string): number | null {
  const t = s.trim().toLowerCase().replace(',', '.')
  if (!t) return 0
  let m = /^(\d{1,2}):([0-5]\d)$/.exec(t); if (m) return +m[1] + +m[2] / 60
  m = /^(\d*\.?\d+|\d+\.)\s*h?$/.exec(t); if (m) return +m[1]
  m = /^(?:(\d{1,2})\s*h)?\s*(?:(\d{1,3})\s*m(?:in)?)?$/.exec(t); if (m && (m[1] || m[2])) return +(m[1] ?? 0) + +(m[2] ?? 0) / 60
  return null
}

export function weekLabel(start: string) {
  const end = addDays(start, 6), year = parseDate(end).getFullYear()
  const from = start.slice(0, 7) === end.slice(0, 7) ? String(parseDate(start).getDate()) : fmtDate(start)
  return `${from} – ${fmtDate(end)}${year === new Date().getFullYear() ? '' : ` ${year}`}`
}

/** The week in the address bar, always a Monday. Moving to another week keeps the other choices on the page. */
export function useWeekParam() {
  const [params, setParams] = useSearchParams()
  const now = weekStartOf(todayIso())
  const asked = params.get('week')
  const weekStart = asked && /^\d{4}-\d\d-\d\d$/.test(asked) ? weekStartOf(asked) : now
  const setWeek = useCallback((w: string) => setParams(p => {
    const n = new URLSearchParams(p); if (w === weekStartOf(todayIso())) n.delete('week'); else n.set('week', w); return n
  }, { replace: true }), [setParams])
  return { weekStart, setWeek, params, setParams }
}

const phoneQuery = '(max-width: 760px)'
export const usePhone = () => useSyncExternalStore(
  cb => { const m = matchMedia(phoneQuery); m.addEventListener('change', cb); return () => m.removeEventListener('change', cb) },
  () => matchMedia(phoneQuery).matches)

/** Hours the signed-in person is expected to work on each day, Monday first. */
export function useDailyTarget() {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const { data: ws } = useData<WorkspaceSettings>('/workspace')
  const on = Array.from({ length: 7 }, (_, i) => ((ws?.workDays ?? 31) >> i) & 1), count = on.reduce((a, b) => a + b, 0)
  const each = count ? (byId(me?.memberId)?.weeklyHours ?? (ws?.dailyHours ?? 8) * count) / count : 0
  return { each, perDay: on.map(x => x * each) }
}

/** Asks, stops a running timer so its time is counted, then sends the week for approval. */
export function useSendTimesheet() {
  const confirm = useConfirm()
  const { run, busy } = useAction()
  const send = useCallback(async (weekStart: string, logged: number, expected: number) => {
    const timer = await get<Timer | null>('/timer').catch(() => null)
    const ok = await confirm({
      title: `Send ${weekLabel(weekStart)}?`, confirm: 'Send now',
      body: `You've logged ${h(logged)} of ${h(expected)}. ${timer ? 'Your running timer stops and its time is saved first. ' : ''}You can't change this week while it's being checked.`,
    })
    if (!ok) return
    await run(async () => { if (timer) await post('/timer/stop'); await post('/timesheets/submit', { weekStart }); changed() }, 'Timesheet sent for approval.')
  }, [confirm, run])
  return { send, busy }
}

/** Asks, then reminds people who haven't sent the week. The server reminds each person at most once a day about the same week. */
export function useRemind() {
  const confirm = useConfirm(), toast = useToast()
  const { byId } = useDirectory()
  const { run, busy } = useAction()
  const remind = useCallback(async (weekStart: string, memberIds: string[]) => {
    const names = memberIds.map(id => byId(id)?.name ?? 'Someone'), many = names.length > 1
    const list = names.length > 5 ? `${names.slice(0, 4).join(', ')} and ${names.length - 4} more` : many ? `${names.slice(0, -1).join(', ')} and ${names.at(-1)}` : names[0]
    if (!await confirm({ title: many ? `Remind ${names.length} people?` : `Remind ${names[0]}?`, confirm: 'Send reminder',
      body: `${many ? `${list} get` : 'They get'} a notification and an email asking for the timesheet for ${weekLabel(weekStart)}.` })) return
    await run(async () => {
      const { sent } = await post<{ sent: number }>('/timesheets/remind', { weekStart, memberIds }); changed()
      toast(sent === 0 ? 'No one needed a reminder. They were reminded today or have sent it.' : sent === 1 ? 'Reminder sent.' : `Reminder sent to ${sent} people.`)
    })
  }, [byId, confirm, run, toast])
  return { remind, busy }
}
