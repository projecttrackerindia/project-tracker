import { useEffect, useRef, type KeyboardEvent as RKey, type PointerEvent as RPointer, type ReactNode } from 'react'
import { addDays, parseDate, todayIso, useDirectory, weekStartOf } from '../lib'
import { Avatar, Icon } from '../ui'
import { byWeight, fullDay, gridDays, isWeekend, layWeek, monthName, MONTHS, onDay, plural, type Ev, type Seg } from './data'
import type { Drag } from './useDrag'

const NAMES = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun']
interface Shared {
  events: Ev[]; focus: string; onFocus: (d: string) => void; onDay: (d: string, el: HTMLElement) => void; onEvent: (ev: Ev, el: HTMLElement) => void
  drag?: Drag | null; begin?: (e: RPointer, ev: Ev, edge?: boolean) => void; label: string; busy?: boolean; /** Tasks of a very full day that are counted but not here. */ extra?: Record<string, number>
}

/** Arrow keys, Home/End and PageUp/PageDown on any set of day buttons. The day that gets focus is the one with tabIndex 0. */
function useDayKeys(focus: string, onFocus: (d: string) => void, across = 7) {
  const box = useRef<HTMLDivElement>(null), moved = useRef(false)
  useEffect(() => { if (moved.current) { moved.current = false; box.current?.querySelector<HTMLElement>(`button[data-day="${focus}"]`)?.focus({ preventScroll: false }) } }, [focus])
  const onKeyDown = (e: RKey) => {
    const day = (e.target as HTMLElement).dataset.day
    if (!day || e.metaKey || e.ctrlKey || e.altKey) return
    const step: Record<string, number> = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -across, ArrowDown: across, PageUp: -28, PageDown: 28 }
    const to = e.key in step ? addDays(day, step[e.key]) : e.key === 'Home' ? weekStartOf(day) : e.key === 'End' ? addDays(weekStartOf(day), 6) : null
    if (!to || to === day) return
    e.preventDefault(); moved.current = true; onFocus(to)
  }
  return { ref: box, onKeyDown }
}
const dayLabel = (d: string, evs: Ev[], extra = 0) => {
  const here = onDay(evs, d), hol = here.filter(e => e.kind === 'holiday').map(e => e.title), rest = here.length - hol.length + extra
  return [fullDay(d), d === todayIso() && 'today', ...hol, rest > 0 && plural(rest, 'item')].filter(Boolean).join(', ')
}

/** What marks an event: a face for time off, a sun for holidays, a diamond for project dates, a tick or an alert for tasks. */
export function Mark({ ev, size = 16 }: { ev: Ev; size?: number }) {
  const { byId } = useDirectory()
  if (ev.kind === 'leave') { const m = byId(ev.leave!.memberId); return <Avatar name={m?.name} color="rgba(255,255,255,.7)" size={size} /> }
  if (ev.kind === 'holiday') return <Icon name="sun" size={size - 2} />
  if (ev.kind === 'milestone') return <i className="cal-diamond" style={{ background: ev.color }} />
  if (ev.done) return <Icon name="check" size={size - 2} stroke={3} />
  if (ev.part === 'start') return <i className="cal-dot opens" style={{ color: ev.color }} />
  if (ev.late) return <i className="cal-late" style={{ width: size - 1, height: size - 1 }}>!</i>
  return <i className="cal-dot" style={{ background: ev.color }} />
}
const look = (ev: Ev) => `${ev.kind}${ev.done ? ' done' : ''}${ev.late ? ' late' : ''}${ev.pending ? ' pending' : ''}${ev.home ? ' home' : ''}`

function Bar({ s, onEvent, begin, drag, children }: { s: Seg; onEvent: Shared['onEvent']; begin?: Shared['begin']; drag?: Drag | null; children?: ReactNode }) {
  const { ev } = s, long = ev.start !== ev.end
  return (
    <div className={`cal-ev ${look(ev)}${long ? ' long' : ''}${s.from ? '' : ' cut-l'}${s.to ? '' : ' cut-r'}${ev.canMove ? ' can' : ''}${drag?.ev.id === ev.id ? ' moving' : ''}`}
      style={{ gridColumn: `${s.col + 1} / span ${s.span}`, gridRow: s.lane + 1, ['--c' as string]: ev.color }}>
      <button type="button" aria-label={ev.says} title={ev.aside ? `${ev.name} · ${ev.aside}` : ev.title} onPointerDown={begin && ev.canMove ? e => begin(e, ev, ev.part === 'due') : undefined} onClick={e => onEvent(ev, e.currentTarget)}>
        <Mark ev={ev} /><span className="cal-name">{ev.word && <em>{ev.word}</em>}{ev.name ?? ev.title}{ev.aside && <small>{ev.aside}</small>}</span>{children}</button>
      {begin && ev.canMove && s.to && ev.task?.startDate && <span className="cal-edge" aria-hidden="true" onPointerDown={e => { e.stopPropagation(); begin(e, ev, true) }} />}
    </div>
  )
}
const Heads = () => <div className="cal-heads" aria-hidden="true">{NAMES.map((n, i) => <span key={n} className={i > 4 ? 'we' : ''}>{n}</span>)}</div>
const inDrop = (drag: Drag | null | undefined, d: string) => (drag && d >= drag.start && d <= drag.due ? ' cal-drop' : '')

/** A month in six rows of the same height. `mini` draws bars without words (phones and the leave page). */
export function MonthView({ month, events, focus, onFocus, onDay: openDay, onEvent, drag, begin, label, busy, slots = 4, mini, offDays, extra }: Shared & { month: string; slots?: number; mini?: boolean; offDays?: Set<string> }) {
  const days = gridDays(month), now = month.slice(0, 7), today = todayIso()
  const keys = useDayKeys(focus, onFocus)
  const stop = days.includes(focus) ? focus : month.slice(0, 8) + '01'
  return (
    <div className={'cal-month' + (mini ? ' mini' : '')} role="group" aria-label={label} aria-busy={busy || undefined} style={{ ['--slots' as string]: slots }} {...keys}>
      <Heads />
      {[0, 1, 2, 3, 4, 5].map(w => {
        const week = days.slice(w * 7, w * 7 + 7), { segs, more } = layWeek(events, week[0], slots, extra)
        return (
          <div key={w} className="cal-week-row">
            {week.map(d => <button key={d} type="button" data-day={d} tabIndex={d === stop ? 0 : -1} aria-label={dayLabel(d, events, extra?.[d])} aria-current={d === today ? 'date' : undefined}
              className={'cal-cell' + (isWeekend(d) || offDays?.has(d) ? ' we' : '') + (d.slice(0, 7) !== now ? ' out' : '') + inDrop(drag, d)} onClick={e => openDay(d, e.currentTarget)}>
              <span className="cal-num">{parseDate(d).getDate()}</span>{!mini && d.endsWith('-01') && <span className="cal-mon">{MONTHS[parseDate(d).getMonth()].slice(0, 3)}</span>}</button>)}
            <div className="cal-lanes" aria-hidden={mini || undefined}>
              {mini ? segs.map(s => <span key={s.ev.id} className={`cal-tick ${look(s.ev)}${s.from ? '' : ' cut-l'}${s.to ? '' : ' cut-r'}`} style={{ gridColumn: `${s.col + 1} / span ${s.span}`, gridRow: s.lane + 1, ['--c' as string]: s.ev.color }} />)
                : segs.map(s => <Bar key={s.ev.id} s={s} onEvent={onEvent} begin={begin} drag={drag} />)}
              {more.map((n, i) => n > 0 && (mini ? <span key={i} className="cal-more" style={{ gridColumn: i + 1, gridRow: slots }}>+{n}</span>
                : <button key={i} type="button" className="cal-more" style={{ gridColumn: i + 1, gridRow: slots }} aria-label={`${n} more on ${fullDay(week[i])}`} onClick={e => openDay(week[i], e.currentTarget)}>+{n} more</button>))}
            </div>
          </div>)
      })}
    </div>
  )
}

/** Seven columns. What runs over several days sits on top; one-day tasks follow as cards. */
export function WeekView({ monday, events, focus, onFocus, onDay: openDay, onEvent, drag, begin, label, busy, offDays, extra }: Shared & { monday: string; offDays?: Set<string> }) {
  const { byId } = useDirectory()
  const days = Array.from({ length: 7 }, (_, i) => addDays(monday, i)), today = todayIso()
  const keys = useDayKeys(focus, onFocus)
  const single = (e: Ev) => e.kind === 'task' && e.start === e.end
  const { segs, lanes } = layWeek(events.filter(e => !single(e)), monday)
  return (
    <div className="cal-week" role="group" aria-label={label} aria-busy={busy || undefined} {...keys}>
      <div className="cal-cols">{days.map((d, i) => <button key={d} type="button" data-day={d} tabIndex={d === focus ? 0 : -1} aria-label={dayLabel(d, events, extra?.[d])} aria-current={d === today ? 'date' : undefined}
        className={'cal-cell' + (isWeekend(d) || offDays?.has(d) ? ' we' : '') + inDrop(drag, d)} onClick={e => openDay(d, e.currentTarget.querySelector<HTMLElement>('.cal-num') ?? e.currentTarget)}>
        <span className="cal-wd">{NAMES[i]}</span><span className="cal-num">{parseDate(d).getDate()}</span></button>)}</div>
      {lanes > 0 && <div className="cal-lanes">{segs.map(s => <Bar key={s.ev.id} s={s} onEvent={onEvent} begin={begin} drag={drag} />)}</div>}
      <div className="cal-cards">{days.map(d => <div key={d}>{onDay(events, d).filter(single).sort(byWeight).map(ev => { const who = byId(ev.task!.assigneeMemberId); return (
        <button key={ev.id} type="button" aria-label={ev.says} className={`cal-card ${look(ev)}${ev.canMove ? ' can' : ''}${drag?.ev.id === ev.id ? ' moving' : ''}`} style={{ ['--c' as string]: ev.color }}
          onPointerDown={begin && ev.canMove ? e => begin(e, ev, ev.part === 'due') : undefined} onClick={e => onEvent(ev, e.currentTarget)}>
          <b>{ev.word && <em>{ev.word}</em>}{ev.name ?? ev.title}</b><span className="cal-card-foot"><Mark ev={ev} /><span className="cal-name">{ev.aside ?? ev.task!.projectName}</span>{who && <Avatar name={who.name} color={who.avatarColor} size={22} />}</span></button>) })}
        {!!extra?.[d] && <button type="button" className="cal-more" aria-label={`${extra[d]} more on ${fullDay(d)}`} onClick={e => openDay(d, e.currentTarget)}>+{extra[d]} more</button>}</div>)}</div>
    </div>
  )
}

const dots = (evs: Ev[], d: string) => <span className="cal-dots" aria-hidden="true">{onDay(evs, d).sort(byWeight).slice(0, 3).map(e => <i key={e.id} style={{ background: e.late ? 'var(--coral)' : e.color }} />)}</span>
/** A small month with dots, beside the agenda on wide screens. */
export function DotMonth({ month, events, focus, onPick }: { month: string; events: Ev[]; focus: string; onPick: (d: string) => void }) {
  const keys = useDayKeys(focus, onPick), today = todayIso()
  return <div className="cal-dotmonth" role="group" aria-label={monthName(month)} {...keys}>
    {NAMES.map(n => <span key={n} aria-hidden="true">{n.slice(0, 2)}</span>)}
    {gridDays(month).map(d => <button key={d} type="button" data-day={d} tabIndex={d === focus ? 0 : -1} aria-label={dayLabel(d, events)} aria-pressed={d === focus} aria-current={d === today ? 'date' : undefined} className={d.slice(0, 7) !== month.slice(0, 7) ? 'out' : ''} onClick={() => onPick(d)}>{parseDate(d).getDate()}{dots(events, d)}</button>)}
  </div>
}
/** All days of the month in one line to swipe through, with dots. Phones. */
export function DayStrip({ month, events, focus, onPick }: { month: string; events: Ev[]; focus: string; onPick: (d: string) => void }) {
  const keys = useDayKeys(focus, onPick, 1), today = todayIso()
  const days = gridDays(month).filter(d => d.slice(0, 7) === month.slice(0, 7))
  const { ref } = keys
  useEffect(() => { const b = ref.current, on = b?.querySelector<HTMLElement>('[aria-pressed=true]'); if (b && on) b.scrollLeft = on.offsetLeft - b.offsetLeft - 16 }, [focus, ref])
  return <div className="cal-strip" role="group" aria-label={monthName(month)} {...keys}>
    {days.map(d => <button key={d} type="button" data-day={d} tabIndex={d === focus ? 0 : -1} aria-label={dayLabel(d, events)} aria-pressed={d === focus} aria-current={d === today ? 'date' : undefined} className={isWeekend(d) ? 'we' : ''} onClick={() => onPick(d)}>
      <small>{NAMES[(parseDate(d).getDay() + 6) % 7]}</small>{parseDate(d).getDate()}{dots(events, d)}</button>)}
  </div>
}
