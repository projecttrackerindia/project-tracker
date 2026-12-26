import { useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { ApiError, post } from './api'
import { h, num } from './hours'
import { changed, isGuest, todayIso, useAction, useAuth, useData, useToast } from './lib'
import { Icon } from './ui'

/* "Today you worked on these tasks. Right?" One press saves the day. Every number can be changed first. */

export interface Item { taskId: string; title: string; projectName: string; projectColor: string; hours: number }
interface Suggestion { date: string; items: Item[]; logged: number; target: number; ask: boolean }
const LATER = 'pt:hours-later'
const later = () => { try { return localStorage.getItem(LATER) } catch { return null } }

/** Less and more, in quarters up to an hour and halves above it. */
export function HourStep({ title, hours, busy, onSet }: { title: string; hours: number; busy: boolean; onSet: (v: number) => void }) {
  const go = (v: number) => onSet(Math.min(16, Math.max(0, Math.round(v * 4) / 4)))
  return <span className="day-step" role="group" aria-label={`Hours on ${title}`}>
    <button type="button" aria-label={`Less time on ${title}`} disabled={busy || !hours} onClick={() => go(hours - (hours > 1 ? .5 : .25))}><Icon name="minus" size={16} /></button>
    <output>{num(hours)}h</output>
    <button type="button" aria-label={`More time on ${title}`} disabled={busy} onClick={() => go(hours + (hours >= 1 ? .5 : .25))}><Icon name="plus" size={16} /></button></span>
}

export function TodayHours() {
  const { me } = useAuth()
  const [params, setParams] = useSearchParams()
  const asked = params.get('hours') === 'today' // came from the notification
  const { data, setData, reload } = useData<Suggestion | null>(isGuest(me) ? null : '/time/today')
  const toast = useToast()
  const { run, busy } = useAction()
  const [put, setPut] = useState(later)
  const [edits, setEdits] = useState<Record<string, number>>({})
  const [done, setDone] = useState(false)
  if (!data?.items?.length || data.date !== todayIso() || (!asked && (!data.ask || put === data.date))) return null

  const rows = data.items.map(i => ({ ...i, hours: edits[i.taskId] ?? i.hours })), used = rows.filter(r => r.hours > 0)
  const total = used.reduce((a, r) => a + r.hours, 0), n = rows.length
  const set = (id: string, v: number) => setEdits(e => ({ ...e, [id]: v }))
  // The card folds away first and leaves the page after that, so nothing jumps.
  const leave = (then: () => void) => { setDone(true); setTimeout(() => { then(); setDone(false); setEdits({}); if (asked) setParams(p => { p.delete('hours'); return p }, { replace: true }) }, 260) }
  const save = () => run(async () => {
    try { await post('/time/today', { date: data.date, items: used.map(r => ({ taskId: r.taskId, hours: r.hours })) }) }
    catch (e) { if (e instanceof ApiError && e.status === 409) reload(); throw e }
    toast(`${h(total)} saved for today.`, false, { label: 'See my week', to: '/time' })
    leave(() => { setData(null); changed(); dispatchEvent(new Event('pt:unread')) })
  })
  const notNow = () => { try { localStorage.setItem(LATER, data.date) } catch { /* asks again next time */ } leave(() => setPut(data.date)) }

  return <div className={'day-ask' + (done ? ' gone' : '')}><section aria-labelledby="day-ask-h">
    <div className="day-ask-head"><span className="tile-icon mint"><Icon name="clock" /></span>
      <div><h2 id="day-ask-h">Today you worked on {n === 1 ? 'this task' : `these ${n} tasks`}. Right?</h2>
        <p>{data.logged > 0 ? `${h(data.logged)} is saved already. ` : ''}Change anything that isn't, then save the day.</p></div></div>
    <ul>{rows.map(r => <li key={r.taskId} className={r.hours ? '' : 'off'}>
      <i className="dot-sq" style={{ background: r.projectColor }} /><span className="tm-name"><b>{r.title}</b><small>{r.projectName}</small></span>
      <HourStep title={r.title} hours={r.hours} busy={busy} onSet={v => set(r.taskId, v)} /></li>)}</ul>
    <div className="day-ask-do"><span className="muted">{num(total + data.logged)} of {h(data.target)} today</span>
      <button type="button" className="btn ghost" disabled={busy} onClick={notNow}>Not now</button>
      <button type="button" className="btn" disabled={busy || !used.length} onClick={save}>Yes, save {h(total)}</button></div>
  </section></div>
}
