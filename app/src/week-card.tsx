import { useEffect, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { ApiError, post } from './api'
import { h, num, weekLabel } from './hours'
import { changed, fmtDay, isGuest, kept, prefetch, shortDay, todayIso, useAction, useAuth, useData, useToast } from './lib'
import { useCreate } from './popups'
import { HourStep, TodayHours, type Item } from './today-hours'
import { Icon } from './ui'

/* "Your week is ready. Send it?" The whole week on one card when timesheets are due. Empty days come first, with what the person really did then. */

interface Day { date: string; logged: number; target: number; /** Why nothing, or less, is expected. */ note: string | null; missing: boolean; items: Item[] }
interface Week { weekStart: string; days: Day[]; logged: number; expected: number; timerRunning: boolean; sentBack: boolean; last: boolean }
const LATER = 'pt:week-later'
/** The question has been answered once in this session, also with "nothing to ask": coming back waits for nothing. */
const KNOWN = 'week-check answered'
const later = () => { try { return localStorage.getItem(LATER) } catch { return null } }

/** One question at a time: the week when it is due, today's hours otherwise. A page waits for `ready`, so the card is there from its first frame and pushes nothing down. */
export function useAskHours() {
  const { me } = useAuth()
  const [params] = useSearchParams()
  const guest = isGuest(me), asked = params.get('week') === 'send'
  const week = useData<Week | null>(guest ? null : `/time/week-check${asked ? '?now=true' : ''}`)
  const [put, setPut] = useState(later)
  const [known, setKnown] = useState(guest || !!kept.get(KNOWN))
  useEffect(() => { if (!guest) prefetch(['/time/today']) }, [guest])
  useEffect(() => { if (!week.loading) { kept.set(KNOWN, true); setKnown(true) } }, [week.loading])
  const w = week.data?.days?.length && (asked || put !== `${week.data.weekStart} ${todayIso()}`) ? week.data : null
  return { ready: known || !!week.data, card: w ? <WeekCard key={w.weekStart} w={w} asked={asked} reload={week.reload} onSent={() => week.setData(null)} onLater={setPut} /> : <TodayHours /> }
}

function WeekCard({ w, asked, reload, onSent, onLater }: { w: Week; asked: boolean; reload: () => void; onSent: () => void; onLater: (v: string) => void }) {
  const [, setParams] = useSearchParams()
  const create = useCreate(), toast = useToast()
  const { run, busy } = useAction()
  /** The days they took, with the hours as they changed them. */
  const [taken, setTaken] = useState<Record<string, Record<string, number>>>({})
  const [done, setDone] = useState(false)
  const gaps = w.days.filter(d => d.missing), fills = gaps.filter(d => taken[d.date]).map(d => ({ d, items: d.items.map(i => ({ taskId: i.taskId, hours: taken[d.date][i.taskId] ?? i.hours })).filter(i => i.hours > 0) })).filter(f => f.items.length)
  const added = (d: string) => fills.find(f => f.d.date === d)?.items.reduce((a, i) => a + i.hours, 0) ?? 0
  const total = w.logged + fills.reduce((a, f) => a + added(f.d.date), 0), open = gaps.filter(d => !added(d.date)).length
  const take = (d: Day) => setTaken(o => ({ ...o, [d.date]: Object.fromEntries(d.items.map(i => [i.taskId, i.hours])) })), drop = (d: Day) => setTaken(({ [d.date]: _, ...rest }) => rest)
  // The card folds away first and leaves the page after that, so nothing jumps.
  const leave = (then: () => void) => { setDone(true); setTimeout(() => { then(); if (asked) setParams(p => { p.delete('week'); return p }, { replace: true }) }, 260) }
  const send = () => run(async () => {
    let r: { status: string }
    try { r = await post('/time/week-send', { weekStart: w.weekStart, logged: w.logged, days: fills.map(f => ({ date: f.d.date, items: f.items })) }) }
    catch (e) { if (e instanceof ApiError && e.status === 409) reload(); throw e }
    toast(r.status === 'Approved' ? `Your week is saved with ${h(total)}.` : `${h(total)} sent for approval.`, false, { label: 'See my week', to: `/time?week=${w.weekStart}` })
    leave(() => { onSent(); changed(); dispatchEvent(new Event('pt:unread')) })
  })
  const notNow = () => { const v = `${w.weekStart} ${todayIso()}`; try { localStorage.setItem(LATER, v) } catch { /* asks again next time */ } leave(() => onLater(v)) }
  const name = (d: Day) => fmtDay(d.date)

  return <div className={'day-ask week-ask' + (done ? ' gone' : '')}><section aria-labelledby="week-ask-h">
    <div className="day-ask-head"><span className="tile-icon mint"><Icon name="calendar" /></span>
      <div><h2 id="week-ask-h">{w.sentBack ? 'Your week was sent back. Send it again?' : open ? `${w.last ? 'Last week' : 'Your week'} is nearly ready. ${open === 1 ? 'One day is' : `${open} days are`} empty.` : `${w.last ? 'Last week' : 'Your week'} is ready. Send it?`}</h2>
        <p>{weekLabel(w.weekStart)}{w.timerRunning && '. Your running timer stops and its time is counted'}</p></div></div>
    <ol className="week-days" aria-label="The week so far">{w.days.map(d => { const sum = d.logged + added(d.date), bare = d.missing && !added(d.date); return <li key={d.date} className={bare ? 'bare' : added(d.date) ? 'new' : sum ? '' : 'off'}>
      <small>{shortDay(d.date)}</small><b>{sum || !d.note ? h(sum) : '–'}</b><span title={d.note ?? undefined}>{d.note ?? (bare ? (d.logged ? 'Few hours' : 'Empty') : added(d.date) ? 'Added' : '\u00a0')}</span></li> })}</ol>
    {gaps.map(d => { const on = taken[d.date]; return <div key={d.date} className="week-gap" role="group" aria-label={name(d)}>
      <div className="week-gap-head"><span><b>{name(d)}</b><small>{on ? 'Change any number if it isn’t right.' : d.items.length ? 'Your tasks say you worked on:' : 'Nothing on your tasks says what you did.'}</small></span>
        <span className="week-gap-do">{on ? <button type="button" className="btn small ghost" disabled={busy} onClick={() => drop(d)}>Take it off</button> : <>
          <button type="button" className="btn small ghost" disabled={busy} onClick={() => create.leave(d.date)}>I was off</button>
          {d.items.length ? <button type="button" className="btn small" disabled={busy} onClick={() => take(d)}>Add {h(d.items.reduce((a, i) => a + i.hours, 0))}</button> : <Link to={`/time?week=${w.weekStart}`} className="btn small">Fill it in</Link>}</>}</span></div>
      {!on && d.items.length > 0 && <ul className="week-did">{d.items.map(i => <li key={i.taskId} title={`${i.title}, ${i.projectName}`}><i className="dot-sq" style={{ background: i.projectColor }} /><b>{i.title}</b><span>{i.projectName}</span><em>{h(i.hours)}</em></li>)}</ul>}
      {on && <ul>{d.items.map(i => <li key={i.taskId} className={on[i.taskId] ? '' : 'off'}><i className="dot-sq" style={{ background: i.projectColor }} /><span className="tm-name"><b>{i.title}</b><small>{i.projectName}</small></span>
        <HourStep title={`${i.title}, ${shortDay(d.date)}`} hours={on[i.taskId]} busy={busy} onSet={v => setTaken(o => ({ ...o, [d.date]: { ...o[d.date], [i.taskId]: v } }))} /></li>)}</ul>}</div> })}
    <div className="day-ask-do"><span className="muted">{num(total)} of {h(w.expected)} this week</span>
      <button type="button" className="btn ghost" disabled={busy} onClick={notNow}>Not now</button>
      <button type="button" className={'btn' + (open ? ' ghost' : '')} disabled={busy || total <= 0} onClick={send}>{open ? `Send ${h(total)} as it is` : `Send ${h(total)}`}</button></div>
  </section></div>
}
