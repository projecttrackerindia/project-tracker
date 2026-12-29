import { addDays, fmtDate, fmtDay, iso, shortDay, todayIso } from '../lib'
import type { Message } from '../types'

export const MAX_TEXT = 4000
/* ---------------- Times ---------------- */
export const dayOf = (ts: string) => iso(new Date(ts))
export const clock = (ts: string) => new Date(ts).toLocaleTimeString('en-IN', { hour: 'numeric', minute: '2-digit', hour12: true }).toLowerCase()
export const dayName = (d: string) => d === todayIso() ? 'Today' : d === addDays(todayIso(), -1) ? 'Yesterday' : fmtDay(d) + (d.slice(0, 4) !== todayIso().slice(0, 4) ? ` ${d.slice(0, 4)}` : '')
/** Short enough for the chat list: 4:15 pm, Yesterday, Mon, 12 Dec. */
export const when = (ts: string) => { const d = dayOf(ts), t = todayIso(); return d === t ? clock(ts) : d === addDays(t, -1) ? 'Yesterday' : d > addDays(t, -7) ? shortDay(d) : fmtDate(d) }
export const full = (ts: string) => new Date(ts).toLocaleString('en-IN', { day: 'numeric', month: 'short', year: 'numeric', hour: 'numeric', minute: '2-digit', hour12: true })

/** The same person writing again within five minutes doesn't need their name and picture repeated. */
export const follows = (m: Message, before?: Message) => !!before && before.authorMemberId === m.authorMemberId && dayOf(before.createdAt) === dayOf(m.createdAt)
  && new Date(m.createdAt).getTime() - new Date(before.createdAt).getTime() < 300_000
