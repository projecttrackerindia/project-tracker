import { useEffect, useMemo, useState } from 'react'
import { get } from '../api'
import { addDays, firstName, iso, LEAVE_LABEL, parseDate, useAuth, useData, useDirectory } from '../lib'
import type { Holiday, Leave, Office, Project, Task } from '../types'
import { closed, statusName } from '../work'

export const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December']
const DAYS = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday']
export const monthName = (d: string) => { const x = parseDate(d); return `${MONTHS[x.getMonth()]} ${x.getFullYear()}` }
export const fullDay = (d: string) => { const x = parseDate(d); return `${DAYS[x.getDay()]}, ${x.getDate()} ${MONTHS[x.getMonth()]} ${x.getFullYear()}` }
export const daysBetween = (a: string, b: string) => Math.round((parseDate(b).getTime() - parseDate(a).getTime()) / 86400000)
export const isWeekend = (d: string) => [0, 6].includes(parseDate(d).getDay())
export const monthStart = (d: string) => d.slice(0, 8) + '01'
export const shiftMonth = (d: string, n: number) => { const x = parseDate(d); return iso(new Date(x.getFullYear(), x.getMonth() + n, 1)) }
/** The six weeks a month is drawn in: always 42 days, so every month is the same height. */
export const gridDays = (d: string) => { const x = parseDate(monthStart(d)), lead = (x.getDay() + 6) % 7; return Array.from({ length: 42 }, (_, i) => iso(new Date(x.getFullYear(), x.getMonth(), 1 - lead + i))) }
export const plural = (n: number, one: string, many = one + 's') => `${n} ${n === 1 ? one : many}`

/* ---------------- Time off and holidays, by month ---------------- */
interface MonthOff { leave: Leave[]; holidays: Holiday[] }
// Kept in memory for the person signed in, so going back to a month shows it at once.
let owner = ''
const seen = new Map<string, MonthOff>()
const monthsIn = (from: string, to: string) => { const out: string[] = []; for (let m = monthStart(from); m <= to; m = shiftMonth(m, 1)) out.push(m.slice(0, 7)); return out }

/** Everyone's time off and the holidays between two days. Shows what it already has and refreshes behind it. */
export function useTimeOff(from: string, to: string) {
  const { me } = useAuth()
  const who = me ? `${me.workspaceId}:${me.memberId}` : ''
  const [version, setVersion] = useState(0)
  const [failed, setFailed] = useState(false)
  const months = monthsIn(from, to), key = months.join()
  useEffect(() => {
    if (owner !== who) { owner = who; seen.clear() }
    let live = true
    const load = async () => {
      const todo = key.split(',')
      let bad = false
      // A few at a time, in the order asked.
      const work = async () => {
        for (let m = todo.shift(); m && live; m = todo.shift()) {
          const [y, n] = m.split('-').map(Number)
          try { const d = await get<MonthOff>(`/leave?year=${y}&month=${n}`); if (owner !== who) return; seen.set(`${who}|${m}`, d); if (live) setVersion(v => v + 1) } catch { bad = true }
        }
      }
      await Promise.all([work(), work(), work()])
      if (live) setFailed(bad)
    }
    load()
    addEventListener('pt:changed', load)
    return () => { live = false; removeEventListener('pt:changed', load) }
  }, [key, who])
  return useMemo(() => {
    const leave = new Map<string, Leave>(), holidays = new Map<string, Holiday>()
    for (const m of key.split(',')) { const d = seen.get(`${who}|${m}`); d?.leave.forEach(l => leave.set(l.id, l)); d?.holidays.forEach(h => holidays.set(h.id, h)) }
    return { leave: [...leave.values()], holidays: [...holidays.values()], loaded: key.split(',').every(m => seen.has(`${who}|${m}`)), failed }
  // `version` counts arrivals into `seen`.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, version, failed, who])
}

/** The same between two days in one request (up to 13 months), with your own declined requests too. */
export const useTimeOffRange = (from: string, to: string) => useData<MonthOff>(`/leave?from=${from}&to=${to}`)

export function useOfficeName() {
  const { data } = useData<Office[]>('/offices')
  return (id: string | null) => (id ? data?.find(o => o.id === id)?.city ?? 'One office' : 'All offices')
}

/* ---------------- Everything on the calendar, in one shape ---------------- */
export type Kind = 'holiday' | 'leave' | 'milestone' | 'task'
export interface Ev {
  id: string; kind: Kind; start: string; end: string; title: string; /** Said by screen readers. */ says: string; color: string
  task?: Task; project?: Project; leave?: Leave; holiday?: Holiday
  done?: boolean; late?: boolean; pending?: boolean; home?: boolean; canMove?: boolean
  /** Long work shows only on the days it starts and is due. */ part?: 'start' | 'due'
  /** What the grid writes first, and the quieter words after it. Set by `named`. */ name?: string; aside?: string; /** Starts, Due, Ends: what the day means, said first so it is never cut off. */ word?: string
}
/** More than two weeks: drawn as a bar it would fill every day, so it has its own list and only its first and last day in the grid. */
export const isLong = (t: Task) => !!t.startDate && !!t.dueDate && daysBetween(t.startDate, t.dueDate) > 14

export function taskEvent(t: Task, spans: boolean, who?: string): Ev | null {
  if (!t.dueDate) return null
  const start = spans && t.startDate && t.startDate < t.dueDate ? t.startDate : t.dueDate
  return { id: t.id, kind: 'task', start, end: t.dueDate, title: t.title, color: t.projectColor, task: t, done: closed(t), late: t.isLate, canMove: t.canEdit,
    says: `${t.title}, ${t.projectName}, ${t.isLate ? 'late' : statusName(t).toLowerCase()}${who ? `, ${who}` : ''}` }
}
/** The events of one task: a bar or a day, or for long work its start and its due day. */
export function taskEvents(t: Task, spans: boolean, who?: string): Ev[] {
  const due = taskEvent(t, spans && !isLong(t), who)
  if (!due) return []
  if (!spans || !isLong(t)) return [due]
  const start: Ev = { ...due, id: `${t.id}:start`, start: t.startDate!, end: t.startDate!, late: false, canMove: false, part: 'start', says: `${t.title}, ${t.projectName}, starts${who ? `, ${who}` : ''}` }
  return closed(t) ? [due] : [start, { ...due, part: 'due' }]
}
/** Titles that more than one project uses ("Project stages") say little: there the project comes first. */
export function named(events: Ev[]): Ev[] {
  const at = new Map<string, Set<string>>()
  for (const { task: t } of events) if (t) at.set(t.title, (at.get(t.title) ?? new Set()).add(t.projectId))
  return events.map(e => {
    const t = e.task
    if (!t) return e
    const twice = at.get(t.title)!.size > 1
    return { ...e, word: e.part === 'start' ? 'Starts' : e.part === 'due' ? 'Due' : undefined, name: twice ? t.projectName : t.title, aside: twice ? t.title : t.projectName }
  })
}
export function useLeaveEvents(leave: Leave[]) {
  const { byId } = useDirectory()
  return useMemo(() => leave.map((l): Ev => {
    const name = byId(l.memberId)?.name ?? 'Someone', home = l.type === 'WorkFromHome', pending = l.status === 'Pending'
    return { id: l.id, kind: 'leave', start: l.startDate, end: l.endDate, title: firstName(name) + (l.type === 'HalfDay' ? ', half day' : home ? ', from home' : ''), color: home ? 'var(--lavender)' : 'var(--pink)', leave: l, home, pending,
      says: `${name}, ${LEAVE_LABEL[l.type].toLowerCase()}${pending ? ', waiting for approval' : ''}` }
  }), [leave, byId])
}
export const holidayEvent = (h: Holiday): Ev => ({ id: h.id, kind: 'holiday', start: h.date, end: h.date, title: h.name, color: 'var(--mint)', holiday: h, says: `${h.name}, ${h.isDayOff ? 'holiday' : 'optional holiday'}` })
export const projectEvents = (p: Project): Ev[] => [['start', p.startDate, 'starts'], ['end', p.endDate, 'finishes']].flatMap(([k, d, word]) =>
  (d ? [{ id: `${p.id}-${k}`, kind: 'milestone' as const, start: d, end: d, title: `${p.name} ${word}`, says: `${p.name} ${word}`, name: p.name, word: k === 'start' ? 'Starts' : 'Ends', color: p.color, project: p }] : []))

export const onDay = (evs: Ev[], d: string) => evs.filter(e => e.start <= d && e.end >= d)
const RANK: Record<Kind, number> = { holiday: 0, leave: 1, milestone: 2, task: 3 }
/** Holidays first, then who's away, project dates, late work, open work and finished work. */
export const byWeight = (a: Ev, b: Ev) => RANK[a.kind] - RANK[b.kind] || Number(!!a.done) - Number(!!b.done) || Number(!!b.late) - Number(!!a.late) || (a.end < b.end ? -1 : a.end > b.end ? 1 : 0)

/* ---------------- Lanes: no two bars of a week share a line on the same day ---------------- */
export interface Seg { ev: Ev; col: number; span: number; lane: number; from: boolean; to: boolean }
/** Lays out one week. With `slots`, whatever doesn't fit is counted in `more` for each of its days, leaving the last line for "+2 more". */
/** `extra` is what isn't here at all: tasks of a very full day that the server only counted. */
export function layWeek(evs: Ev[], monday: string, slots = Infinity, extra: Record<string, number> = {}) {
  const sunday = addDays(monday, 6)
  const here = evs.filter(e => e.start <= sunday && e.end >= monday).map(ev => {
    const col = Math.max(0, daysBetween(monday, ev.start)), last = Math.min(6, daysBetween(monday, ev.end))
    return { ev, col, span: last - col + 1, lane: 0, from: ev.start >= monday, to: ev.end <= sunday }
  }).sort((a, b) => Number(b.ev.kind === 'holiday') - Number(a.ev.kind === 'holiday') || Number(b.span > 1) - Number(a.span > 1) || (a.span > 1 ? a.col - b.col || b.span - a.span : 0) || byWeight(a.ev, b.ev))
  const lanes: boolean[][] = []
  for (const s of here) {
    let n = 0
    while (lanes[n]?.slice(s.col, s.col + s.span).some(Boolean)) n++
    lanes[n] ??= Array<boolean>(7).fill(false)
    lanes[n].fill(true, s.col, s.col + s.span)
    s.lane = n
  }
  const more = Array.from({ length: 7 }, (_, d) => extra[addDays(monday, d)] ?? 0)
  if (lanes.length <= slots && !more.some(Boolean)) return { segs: here as Seg[], more, lanes: lanes.length }
  // Days that need more lines than there are give up their last line to the counter.
  const full = Array.from({ length: 7 }, (_, d) => more[d] > 0 || lanes.some((l, n) => n >= slots && l[d]))
  const fits = (s: Seg) => s.lane < slots - 1 || (s.lane === slots - 1 && !full.slice(s.col, s.col + s.span).some(Boolean))
  // Hiding a long bar from the last line can fill another of its days, so those get a counter too.
  for (const s of here) if (!fits(s)) for (let d = s.col; d < s.col + s.span; d++) more[d]++
  return { segs: here.filter(fits) as Seg[], more, lanes: slots }
}
