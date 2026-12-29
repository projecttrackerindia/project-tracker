import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { ApiError, patch } from '../api'
import { DayCard, DayList, EventCard } from '../calendar/Cards'
import { daysBetween, gridDays, holidayEvent, isLong, isWeekend, monthName, monthStart, named, projectEvents, shiftMonth, taskEvents, useLeaveEvents, useTimeOff, type Ev } from '../calendar/data'
import { DayStrip, DotMonth, MonthView, WeekView } from '../calendar/Grid'
import { Running } from '../calendar/Running'
import { useDrag } from '../calendar/useDrag'
import { usePhone, useShort } from '../calendar/usePhone'
import { Checkbox, Menu, MonthGrid, Popover, Segmented, Select } from '../controls'
import { addDays, fmtDate, fmtDay, can, canIn, parseDate, todayIso, useAuth, useData, useDirectory, useToast, weekStartOf } from '../lib'
import { projectOptions, useCreate, useMemberOptions } from '../popups'
import { Page } from '../Shell'
import type { Project, Task } from '../types'
import { closed, moved, statusOf } from '../work'
import { Empty, ErrorState, Icon } from '../ui'

type View = 'month' | 'week' | 'agenda'
const VIEWS: { value: View; label: string }[] = [{ value: 'month', label: 'Month' }, { value: 'week', label: 'Week' }, { value: 'agenda', label: 'Agenda' }]
const SHOW = [['tasks', 'Tasks'], ['done', 'Finished tasks'], ['projects', 'Project start and finish'], ['leave', 'Time off'], ['holidays', 'Holidays']] as const
const AGENDA = 35
/** The key names only what is on screen. */
const KEYS: [string, string, (e: Ev) => boolean][] = [['late', 'Late', e => !!e.late], ['leave', 'Time off', e => e.kind === 'leave' && !e.home], ['home', 'Working from home', e => !!e.home], ['holiday', 'Holiday', e => e.kind === 'holiday'], ['pending', 'Waiting for approval', e => !!e.pending]]
interface TaskCalendar { items: Task[]; hidden: Record<string, number>; late: number; dueThisWeek: number }
type Open = { el: HTMLElement; day?: string; ev?: Ev; from?: string }

export default function Calendar() {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const phone = usePhone(), short = useShort()
  const myId = me?.memberId, lead = can(me, 'projects.create')
  const create = useCreate(), toast = useToast()
  const [params, setParams] = useSearchParams()
  const today = todayIso()

  /* ---- What's on screen lives in the address ---- */
  const asked = params.get('view')
  const view: View = asked === 'month' || asked === 'week' || asked === 'agenda' ? asked : phone ? 'agenda' : 'month'
  const given = params.get('date') ?? '', date = /^\d{4}-\d{2}-\d{2}$/.test(given) && !Number.isNaN(parseDate(given).getTime()) ? given : today
  const project = params.get('project') ?? '', person = params.get('who') ?? '', hide = params.get('hide') ?? ''
  const hidden = useMemo(() => new Set(hide.split(',').filter(Boolean)), [hide])
  const memberId = person === 'me' ? myId ?? '' : person
  const set = useCallback((x: Record<string, string | null>) => setParams(old => {
    const n = new URLSearchParams(old)
    for (const [k, v] of Object.entries(x)) if (v) n.set(k, v); else n.delete(k)
    return n
  }, { replace: true }), [setParams])
  const go = useCallback((d: string) => set({ date: d === todayIso() ? null : d }), [set])
  const step = (n: number) => {
    if (view === 'week') return go(addDays(date, 7 * n))
    const m = shiftMonth(date, n)
    go(m.slice(0, 7) === today.slice(0, 7) ? today : m)
  }
  const toggle = (k: string, on: boolean) => { const n = new Set(hidden); if (on) n.delete(k); else n.add(k); set({ hide: [...n].join(',') || null }) }
  const filters = (project ? 1 : 0) + (person ? 1 : 0) + hidden.size

  /* ---- Data ---- */
  const query = new URLSearchParams()
  if (project) query.set('projectId', project)
  if (person === 'me') query.set('mine', 'true'); else if (person) query.set('assigneeId', person)
  const { data: projects } = useData<Project[]>('/projects')
  const monday = weekStartOf(date), days42 = gridDays(date)
  const [first, last] = view === 'week' ? [monday, addDays(monday, 6)] : view === 'month' ? [days42[0], days42[41]] : [monthStart(date) < date ? monthStart(date) : date, addDays(date, AGENDA)]
  // Only the days on screen. Finished work is left out by the server when it's hidden, so it doesn't take the place of open work.
  if (hidden.has('done')) query.set('open', 'true')
  const range = (a: string, b: string) => `/tasks/calendar?from=${a}&to=${b}${query.size ? `&${query}` : ''}`
  const { data: cal, setData: setCal, error, loading, reload } = useData<TaskCalendar>(range(first, last) + (view === 'agenda' && date === today ? '&withLate=true' : ''))
  const tasks = cal?.items
  const extra = !cal || hidden.has('tasks') ? undefined : cal.hidden
  const [open, setOpen] = useState<Open | null>(null)
  // A very full day is only counted at first. Opening it fetches the rest.
  const full = open?.day && extra?.[open.day] ? open.day : null
  const { data: whole } = useData<TaskCalendar>(full ? range(full, full) : null)
  const off = useTimeOff(first, last)
  const todayOff = useTimeOff(today, today)
  const spans = !hidden.has('spans')
  const leaveShown = useMemo(() => {
    const team = project ? projects?.find(p => p.id === project)?.memberIds : null
    return off.leave.filter(l => (l.status === 'Approved' || l.memberId === myId) && (!memberId || l.memberId === memberId) && (!team || team.includes(l.memberId)))
  }, [off.leave, myId, memberId, project, projects])
  const leaveEvents = useLeaveEvents(leaveShown)
  const events = useMemo(() => {
    const out: Ev[] = []
    if (!hidden.has('holidays')) out.push(...off.holidays.map(holidayEvent))
    if (!hidden.has('leave')) out.push(...leaveEvents)
    if (!hidden.has('projects')) for (const p of projects ?? []) if ((!project || p.id === project) && (!memberId || p.memberIds.includes(memberId))) out.push(...projectEvents(p))
    if (!hidden.has('tasks')) for (const t of tasks ?? []) {
      // The list on screen may still be the last filter's, so it's checked here too.
      if ((project && t.projectId !== project) || (memberId && t.assigneeMemberId !== memberId) || (hidden.has('done') && closed(t))) continue
      out.push(...taskEvents(t, spans, byId(t.assigneeMemberId)?.name))
    }
    return named(out)
  }, [tasks, projects, off.holidays, leaveEvents, hidden, project, memberId, spans, byId])
  const myOffice = byId(myId)?.officeId
  // The whole of the day that is open, together with what was already here.
  const dayEvents = useMemo(() => {
    if (!full || !whole) return events
    const had = new Set(events.map(e => e.id))
    return named([...events, ...whole.items.filter(t => !had.has(t.id)).flatMap(t => taskEvents(t, spans, byId(t.assigneeMemberId)?.name))])
  }, [events, whole, full, spans, byId])
  const offDays = useMemo(() => new Set(off.holidays.filter(h => h.isDayOff && (!h.officeId || h.officeId === myOffice)).map(h => h.date)), [off.holidays, myOffice])
  const running = useMemo(() => (spans && !hidden.has('tasks') ? tasks ?? [] : []).filter(t => isLong(t) && !closed(t) && t.startDate! <= last && t.dueDate! >= first && (!project || t.projectId === project) && (!memberId || t.assigneeMemberId === memberId))
    .sort((a, b) => (a.dueDate! < b.dueDate! ? -1 : 1)), [tasks, spans, hidden, first, last, project, memberId])
  const late = useMemo(() => events.filter(e => e.late && e.end < date).sort((a, b) => (a.end < b.end ? -1 : 1)), [events, date])

  /* ---- Changes: shown at once, put back if they fail ---- */
  const save = async function change(t: Task, body: { startDate?: string; dueDate?: string; status?: string }, said: string, undo = true): Promise<void> {
    const put = (x: Partial<Task>) => setCal(c => c && { ...c, items: c.items.map(i => (i.id === t.id ? { ...i, ...x } : i)) })
    const look = body.status ? moved(t, body.status) : {}, next = { ...t, ...body, ...look } as Task, lateBy = !closed(next) && next.status !== 'Waiting' && next.dueDate ? Math.max(0, daysBetween(next.dueDate, todayIso())) : 0
    put({ ...(body as Partial<Task>), ...look, isLate: lateBy > 0, daysLate: lateBy })
    try {
      put(await patch<Task>(`/tasks/${t.id}`, body)); reload()
      const back = { ...(body.startDate && t.startDate ? { startDate: t.startDate } : {}), ...(body.dueDate && t.dueDate ? { dueDate: t.dueDate } : {}), ...(body.status ? { status: t.statusKey } : {}) }
      toast(said, false, undo ? { label: 'Undo', onClick: () => void change(next, back, 'Undone.', false) } : undefined)
    } catch (e) {
      put({ startDate: t.startDate, dueDate: t.dueDate, status: t.status, statusKey: t.statusKey, isLate: t.isLate, daysLate: t.daysLate })
      toast(e instanceof ApiError ? e.message : 'Something went wrong. Please try again.', true)
    }
  }
  const move = (ev: Ev, start: string | null, due: string) => { setOpen(null); void save(ev.task!, { dueDate: due, ...(start ? { startDate: start } : {}) }, `“${ev.title}” is now due ${fmtDate(due)}.`) }

  const { drag, begin } = useDrag(move)

  /* ---- Cards ---- */
  const openEvent = (ev: Ev, el: HTMLElement) => setOpen({ ev, el })
  const openDay = (day: string, el: HTMLElement) => setOpen({ day, el })
  const shown = open?.ev && (events.find(e => e.id === open.ev!.id) ?? open.ev)
  const shut = () => { const el = open?.el; setOpen(null); (el?.closest('button') ?? el)?.focus({ preventScroll: true }) }

  /* ---- Keys: t today, m w a views ---- */
  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      if (e.ctrlKey || e.metaKey || e.altKey || (e.target as HTMLElement).closest?.('input,textarea,[contenteditable],[role=listbox]') || document.querySelector('.modal,.popover')) return
      const v = ({ m: 'month', w: 'week', a: 'agenda' } as const)[e.key as 'm']
      if (e.key === 't') go(todayIso()); else if (v) set({ view: v }); else return
      e.preventDefault()
    }
    addEventListener('keydown', key)
    return () => removeEventListener('keydown', key)
  }, [go, set])

  const awayNow = todayOff.leave.filter(l => l.status === 'Approved' && l.type !== 'WorkFromHome' && l.startDate <= today && l.endDate >= today && !isWeekend(today)).length
  const facts = cal && [`${cal.late.toLocaleString('en-IN')} late`, `${cal.dueThisWeek.toLocaleString('en-IN')} due this week`, awayNow ? `${awayNow} away today` : 'no one away today'].join(', ')
  const sunday = addDays(monday, 6)
  const title = view !== 'week' ? monthName(date) : `${parseDate(monday).getDate()}${monday.slice(5, 7) !== sunday.slice(5, 7) ? ` ${fmtDate(monday).split(' ')[1]}` : ''} – ${fmtDate(sunday)}${phone ? '' : ` ${sunday.slice(0, 4)}`}`
  const grid = { events, focus: date, onFocus: go, onDay: openDay, onEvent: openEvent, drag, begin, busy: (loading && !tasks) || undefined, offDays, extra }
  const waiting = (!tasks && !error) || (!off.loaded && !off.failed)
  const hasProjects = !!projects?.length, adds = canIn(me, projects?.find(p => p.id === project), 'tasks.create')

  return (
    <Page eyebrow={fmtDay(today)} title="Calendar" subtitle={facts ?? 'Tasks, time off and holidays in one place'} actions={<>
      <button className="btn light" onClick={() => create.leave()}><Icon name="leave" />Time off</button>
      <Menu button={<Icon name="more" />} label="More calendar pages" className="icon-btn" items={[{ label: 'Leave & time off', hint: 'Requests and approvals', icon: 'leave', to: '/leave' }, { label: 'Holidays & festivals', hint: 'The list for the year', icon: 'sun', to: '/holidays' }]} /></>}>
      <div className="cal-bar">
        <div className="cal-nav">
          <button type="button" className="round-btn" aria-label={view === 'week' ? 'Previous week' : 'Previous month'} onClick={() => step(-1)}><Icon name="left" /></button>
          <button type="button" className="round-btn" aria-label={view === 'week' ? 'Next week' : 'Next month'} onClick={() => step(1)}><Icon name="right" /></button>
          <button type="button" className="btn ghost small cal-today" onClick={() => go(today)}>Today</button>
          <Jump title={title} date={date} onPick={go} />
          <Running tasks={running} title={title} />
        </div>
        <div className="cal-tools">
          <Filters phone={phone} count={filters} projects={projects ?? []} project={project} person={person} hidden={hidden} set={set} toggle={toggle} />
          <Segmented label="View" value={view} onChange={v => set({ view: v })} options={VIEWS} />
        </div>
      </div>

      {error && !tasks ? <ErrorState error={error} retry={reload} /> : view === 'month' ? <MonthView {...grid} month={date} label={monthName(date)} mini={phone} slots={phone ? 6 : short ? 3 : 4} />
        : view === 'week' && !phone ? <WeekView {...grid} monday={monday} label={`Week of ${title}`} />
        : view === 'week' ? <DayList from={monday} count={7} events={events} every extra={extra} wait={waiting} onOpen={openEvent} onAdd={openDay} />
        : <div className="cal-agenda">
          {phone ? <DayStrip month={date} events={events} focus={date} onPick={go} /> : <aside className="cal-side"><DotMonth month={date} events={events} focus={date} onPick={go} /></aside>}
          <div className="cal-agenda-list">
            <DayList from={date} count={AGENDA} events={events} late={date === today ? late : undefined} lateCount={cal?.late} lateTo={`/tasks?overdue=1${project ? `&project=${project}` : ''}${person === 'me' ? '&mine=1' : person ? `&assignee=${person}` : ''}`} extra={extra} wait={waiting} onOpen={openEvent} onAdd={openDay} />
            {tasks && off.loaded && !events.some(e => e.end >= date && e.start < addDays(date, AGENDA)) && <Empty title="Nothing in the next five weeks" action={filters ? <button className="btn ghost" onClick={() => set({ project: null, who: null, hide: null })}>Clear filters</button> : hasProjects ? <button className="btn" onClick={() => create.task({ dueDate: date })}><Icon name="plus" />New task</button> : lead ? <button className="btn" onClick={create.project}><Icon name="plus" />New project</button> : undefined}>
              {filters ? 'Your filters may be hiding something.' : 'Tasks show here on the day they are due, next to time off and holidays.'}</Empty>}
            <button type="button" className="btn ghost small cal-later" onClick={() => go(addDays(date, AGENDA))}>Later days<Icon name="right" size={16} /></button>
          </div></div>}

      {!(view === 'agenda') && <div className="cal-key small muted">{KEYS.filter(([, , has]) => events.some(has)).map(([k, name]) => <span key={k}><i className={`k ${k}`}>{k === 'late' && '!'}</i>{name}</span>)}
        {!phone && <span className="cal-tip">{view === 'month' && 'Drag a task to move it. '}Keys: T today, M month, W week, A agenda</span>}</div>}

      {open?.day && <DayCard key={`d${open.day}`} day={open.day} events={dayEvents} wait={!!full && dayEvents.length === events.length} anchor={open.el} onClose={shut} onOpen={ev => setOpen({ ev, el: open.el, from: open.day })}
        onTask={hasProjects && adds ? () => { setOpen(null); create.task({ dueDate: open.day, ...(project ? { projectId: project } : {}) }) } : undefined} onLeave={() => { setOpen(null); create.leave(open.day) }} />}
      {shown && open && <EventCard key={`e${shown.id}`} ev={shown} anchor={open.el} onClose={shut} onBack={open.from ? () => setOpen({ day: open.from, el: open.el }) : undefined}
        onStatus={s => { if (hidden.has('done') && closed({ status: statusOf(s).group })) setOpen(null); void save(shown.task!, { status: s }, `“${shown.title}” is in ${statusOf(s).name}.`) }}
        onDue={d => { const t = shown.task!; move(shown, null, d < (t.startDate ?? '') ? t.startDate! : d) }} />}
      {drag && <div className="cal-ghost" style={{ left: drag.x + 14, top: drag.y + 14, ['--c' as string]: drag.ev.color }}><b>{drag.ev.title}</b><span>Due {fmtDate(drag.due)}</span></div>}
    </Page>
  )
}

/** The month name: opens a small calendar to jump anywhere. */
function Jump({ title, date, onPick }: { title: string; date: string; onPick: (d: string) => void }) {
  const btn = useRef<HTMLButtonElement>(null)
  const [open, setOpen] = useState(false)
  return <>
    <button ref={btn} type="button" className="cal-title" aria-haspopup="dialog" aria-expanded={open} onClick={() => setOpen(o => !o)}><h2>{title}</h2><Icon name="down" size={18} /></button>
    {open && <Popover anchor={btn} onClose={() => setOpen(false)} width={312} label="Go to a date"><MonthGrid value={date} onPick={d => { onPick(d); setOpen(false) }} autoFocus /></Popover>}
  </>
}

function Filters({ phone, count, projects, project, person, hidden, set, toggle }: { phone: boolean; count: number; projects: Project[]; project: string; person: string; hidden: Set<string>; set: (x: Record<string, string | null>) => void; toggle: (k: string, on: boolean) => void }) {
  const btn = useRef<HTMLButtonElement>(null)
  const [open, setOpen] = useState(false)
  const people = useMemberOptions('Everyone')
  const { me } = useAuth()
  const who = [people[0], { value: 'me', label: 'Only mine' }, ...people.slice(1).filter(o => o.value !== me?.memberId)]
  const pick = <>
    <Select small label="Project" className="cal-pick" value={project} onChange={v => set({ project: v || null })} options={[{ value: '', label: 'All projects' }, ...projectOptions(projects)]} />
    <Select small label="Person" className="cal-pick" value={person} onChange={v => set({ who: v || null })} options={who} />
  </>
  const n = phone ? count : hidden.size
  return <>
    {!phone && pick}
    <button ref={btn} type="button" className="btn ghost small cal-show" aria-haspopup="dialog" aria-expanded={open} aria-label={n ? `Filter, ${n} set` : 'Filter'} onClick={() => setOpen(o => !o)}><Icon name="settings" size={16} />Filter{n > 0 && <span className="count">{n}</span>}</button>
    {open && <Popover anchor={btn} onClose={() => setOpen(false)} width={280} align="end"><div className="cal-filter" role="dialog" aria-label="Filter the calendar">
      {phone && pick}
      <h3>Show</h3>
      {SHOW.map(([k, label]) => <Tick key={k} on={!hidden.has(k)} disabled={k === 'done' && hidden.has('tasks')} onChange={v => toggle(k, v)} label={label} />)}
      <h3>Tasks with a start date</h3>
      <Tick on={!hidden.has('spans')} onChange={v => toggle('spans', v)} label="Draw from start to due" />
      <button type="button" className="btn ghost small" disabled={!count} onClick={() => { set({ project: null, who: null, hide: null }); setOpen(false) }}>Clear filters</button>
    </div></Popover>}
  </>
}
/** Ticks at once; the address, and the calendar with it, follow a moment later. */
function Tick({ on, onChange, label, disabled }: { on: boolean; onChange: (v: boolean) => void; label: string; disabled?: boolean }) {
  const [v, setV] = useState(on)
  return <Checkbox checked={v} disabled={disabled} onChange={x => { setV(x); onChange(x) }}>{label}</Checkbox>
}
