import { useEffect, useRef, useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { DatePicker, Popover, Select } from '../controls'
import { addDays, dueLabel, fmtDate, fmtDay, LEAVE_LABEL, STATUS_LABEL, todayIso, useAuth, useDirectory } from '../lib'
import type { TaskStatus } from '../types'
import { Avatar, Bar, Icon, Pill } from '../ui'
import { byWeight, fullDay, onDay, plural, useOfficeName, type Ev } from './data'
import { Mark } from './Grid'

const range = (a: string, b: string) => (a === b ? fmtDay(a) : `${fmtDate(a)} – ${fmtDate(b)}`)

/** One line for an event: in the agenda, and in the list a day opens. */
export function EvRow({ ev, onOpen }: { ev: Ev; onOpen: (ev: Ev, el: HTMLElement) => void }) {
  const { byId } = useDirectory(), office = useOfficeName()
  const t = ev.task, who = t ? byId(t.assigneeMemberId) : undefined, l = ev.leave
  const title = l ? byId(l.memberId)?.name ?? 'Someone' : t ? ev.name ?? ev.title : ev.title
  const sub = t ? `${ev.aside ?? t.projectName} · ${ev.part ? `${ev.part === 'start' ? 'Starts' : 'Due'} · ${fmtDate(t.startDate)} to ${fmtDate(t.dueDate)}` : STATUS_LABEL[t.status]}` : l ? `${LEAVE_LABEL[l.type]}${l.endDate !== l.startDate ? `, ${range(l.startDate, l.endDate)}` : ''}` : ev.holiday ? `${ev.holiday.isDayOff ? 'Holiday' : 'Optional holiday'} · ${office(ev.holiday.officeId)}` : 'Project date'
  const due = t && dueLabel(t)
  return (
    <button type="button" className={`cal-line ${ev.kind}${ev.done ? ' done' : ''}${ev.pending ? ' pending' : ''}${ev.home ? ' home' : ''}`} style={{ ['--c' as string]: ev.color }} onClick={e => onOpen(ev, e.currentTarget)}>
      <span className="cal-line-mark"><Mark ev={ev} size={18} /></span>
      <span className="cal-line-text"><b>{title}</b><small>{sub}</small></span>
      {ev.pending && <Pill tone="yellow">Pending</Pill>}
      {t && (t.isLate || t.dueDate === todayIso()) && !ev.done && ev.part !== 'start' && <Pill tone={due!.tone}>{due!.text}</Pill>}
      {who && <Avatar name={who.name} color={who.avatarColor} size={28} />}
    </button>
  )
}

function Card({ label, anchor, onClose, children }: { label: string; anchor: HTMLElement; onClose: () => void; children: ReactNode }) {
  const ref = useRef<HTMLElement | null>(anchor), box = useRef<HTMLDivElement>(null)
  useEffect(() => { box.current?.focus({ preventScroll: true }) }, [])
  return <Popover anchor={ref} onClose={onClose} width={360} label={undefined} className="cal-pop"><div ref={box} className="cal-pop-in" role="dialog" aria-label={label} tabIndex={-1}>{children}</div></Popover>
}
const Close = ({ onClose }: { onClose: () => void }) => <button type="button" className="round-btn" aria-label="Close" onClick={onClose}><Icon name="x" size={16} /></button>

/** A day: everything on it, and what can be added to it. */
export function DayCard({ day, events, wait, anchor, onClose, onOpen, onTask, onLeave }: { day: string; events: Ev[]; /** The rest of a very full day is on its way. */ wait?: boolean; anchor: HTMLElement; onClose: () => void; onOpen: (ev: Ev) => void; onTask?: () => void; onLeave: () => void }) {
  const here = onDay(events, day).sort(byWeight)
  return (
    <Card label={fullDay(day)} anchor={anchor} onClose={onClose}>
      <div className="cal-pop-head"><h3>{fmtDay(day)}</h3><Close onClose={onClose} /></div>
      {here.length ? <div className="cal-pop-list">{here.map(ev => <EvRow key={ev.id} ev={ev} onOpen={onOpen} />)}{wait && <span className="cal-line cal-wait" aria-hidden="true" />}</div> : <p className="small muted cal-pop-none">Nothing on this day yet.</p>}
      <div className="cal-pop-foot">{onTask && <button type="button" className="btn small" onClick={onTask}><Icon name="plus" size={16} />New task</button>}<button type="button" className="btn small ghost" onClick={onLeave}><Icon name="leave" size={16} />Time off</button></div>
    </Card>
  )
}

const Fact = ({ name, children }: { name: string; children: ReactNode }) => <div className="cal-fact"><span>{name}</span><div>{children}</div></div>
/** The key facts about one event, with quick changes for people who may make them. */
export function EventCard({ ev, anchor, onClose, onBack, onStatus, onDue }: {
  ev: Ev; anchor: HTMLElement; onClose: () => void; onBack?: () => void; onStatus: (s: TaskStatus) => void; onDue: (d: string) => void
}) {
  const { me } = useAuth(), { byId } = useDirectory(), office = useOfficeName()
  const t = ev.task, l = ev.leave, p = ev.project, h = ev.holiday
  const can = !!t?.canEdit
  const [due, setDue] = useState(t?.dueDate ?? '')
  const moved = !!t && !!due && due !== t.dueDate
  const who = byId(t?.assigneeMemberId ?? l?.memberId), state = t && dueLabel(t)
  const person = (m = who) => (m ? <span className="cal-who"><Avatar name={m.name} color={m.avatarColor} size={24} />{m.name}</span> : <span className="muted">No one yet</span>)
  const title = l ? `${who?.name ?? 'Someone'}: ${LEAVE_LABEL[l.type].toLowerCase()}` : ev.title
  return (
    <Card label={title} anchor={anchor} onClose={onClose}>
      <div className="cal-pop-head">
        {onBack && <button type="button" className="round-btn" aria-label="Back to the day" onClick={onBack}><Icon name="left" size={16} /></button>}
        <span className="cal-kicker"><i className="dot-sq" style={{ background: ev.color }} />{t ? t.key : l ? 'Time off' : p ? 'Project date' : 'Holiday'}</span><Close onClose={onClose} /></div>
      <h3 className="cal-pop-title">{title}</h3>
      {t && <>
        <Fact name="Project"><Link to={`/tasks?project=${t.projectId}`}>{t.projectName}</Link></Fact>
        <Fact name="Who">{person()}</Fact>
        <Fact name="Status">{can ? <Select small label="Status" value={t.status} onChange={v => onStatus(v as TaskStatus)} options={Object.entries(STATUS_LABEL).map(([value, label]) => ({ value, label }))} /> : STATUS_LABEL[t.status]}</Fact>
        {t.startDate && <Fact name="Start">{fmtDay(t.startDate)}</Fact>}
        <Fact name="Due">{can ? <DatePicker small label="Due date" value={due} onChange={setDue} min={t.startDate ?? undefined} from={t.startDate ?? undefined} required /> : fmtDay(t.dueDate!)}</Fact>
        <div className="cal-pop-foot">{moved
          ? <><button type="button" className="btn small" onClick={() => onDue(due)}>Move to {fmtDate(due)}</button><button type="button" className="btn small ghost" onClick={() => setDue(t.dueDate!)}>Cancel</button></>
          : <><Link className="btn small" to={`/tasks/${t.id}`}>Open task</Link>{can && t.status !== 'Done' && <button type="button" className="btn small ghost" onClick={() => onStatus('Done')}><Icon name="check" size={16} />Mark done</button>}
            {(t.isLate || t.status === 'Done') && <span className="cal-foot-end"><Pill tone={state!.tone}>{state!.text}</Pill></span>}</>}</div>
      </>}
      {l && <>
        <Fact name="Who">{person()}</Fact>
        <Fact name="Dates">{range(l.startDate, l.endDate)}</Fact>
        <Fact name="Working days">{l.workingDays}</Fact>
        <Fact name="Status">{l.status === 'Pending' ? `Waiting for ${byId(l.approverMemberId)?.name ?? 'approval'}` : l.status}</Fact>
        {l.reason && <Fact name="Reason">{l.reason}</Fact>}
        <div className="cal-pop-foot"><Link className="btn small" to="/leave">{l.canDecide ? 'Decide' : l.memberId === me?.memberId ? 'Your time off' : 'Open leave'}</Link></div>
      </>}
      {p && <>
        <Fact name="Date">{fmtDay(ev.start)}</Fact>
        <Fact name="Lead">{person(byId(p.leadMemberId))}</Fact>
        <Fact name="Progress"><span className="cal-progress"><Bar grey value={p.progress} /><b>{p.progress}%</b></span></Fact>
        <Fact name="Tasks">{plural(p.openTasks, 'open task')}, {p.doneTasks} done</Fact>
        <div className="cal-pop-foot"><Link className="btn small" to={`/tasks?project=${p.id}`}>Open project</Link></div>
      </>}
      {h && <>
        <Fact name="Date">{fmtDay(h.date)}</Fact>
        <Fact name="For">{office(h.officeId)}</Fact>
        <Fact name="Hours">{h.isDayOff ? 'Day off, lowers the hours target' : 'Optional, a normal working day'}</Fact>
        <div className="cal-pop-foot"><Link className="btn small" to={`/holidays?year=${h.date.slice(0, 4)}`}>All holidays</Link></div>
      </>}
    </Card>
  )
}

/** Days with what's due or happening on each. `every` keeps empty days and repeats time off on each of its days. */
export function DayList({ from, count, events, every, onOpen, onAdd, late, lateCount, lateTo, wait, extra }: { /** How many are late in all, and where the whole list is. */ lateCount?: number; lateTo?: string; /** Tasks of a very full day that are counted but not here. */ extra?: Record<string, number>; /** Still loading: says nothing about empty days yet. */ wait?: boolean;  from: string; count: number; events: Ev[]; every?: boolean; onOpen: (ev: Ev, el: HTMLElement) => void; onAdd: (d: string, el: HTMLElement) => void; late?: Ev[] }) {
  const today = todayIso()
  const days = Array.from({ length: count }, (_, i) => addDays(from, i))
  const on = (d: string) => events.filter(e => (e.kind === 'task' ? e.end === d : every ? e.start <= d && e.end >= d : e.start === d || (d === from && e.start < d && e.end >= d))).sort(byWeight)
  return (
    <div className="cal-days" aria-busy={wait || undefined}>
      {!!late?.length && <section className="cal-dayrow" aria-label="Late"><div className="cal-dayhead late"><b>{(lateCount ?? late.length).toLocaleString('en-IN')}</b><span>Late</span></div><div className="cal-dayitems">{late.slice(0, 10).map(ev => <EvRow key={ev.id} ev={ev} onOpen={onOpen} />)}
        {(lateCount ?? 0) > 10 && lateTo && <Link className="btn ghost small cal-rest" to={lateTo}>See all late tasks</Link>}</div></section>}
      {days.map(d => { const here = on(d); if (!here.length && !every && d !== today) return null
        const [wd, dm] = fmtDay(d).split(', '); return (
        <section key={d} className={'cal-dayrow' + (d === today ? ' today' : '')} aria-label={fullDay(d)}>
          <div className="cal-dayhead"><b>{dm.split(' ')[0]}</b><span>{d === today ? 'Today' : wd.slice(0, 3)}<small>{dm.split(' ')[1]}</small></span></div>
          <div className="cal-dayitems">{here.map(ev => <EvRow key={ev.id} ev={ev} onOpen={onOpen} />)}{!!extra?.[d] && <button type="button" className="btn ghost small cal-rest" aria-label={`${extra[d]} more on ${fullDay(d)}`} onClick={e => onAdd(d, e.currentTarget)}>{extra[d]} more</button>}{!here.length && wait && <span className="cal-line cal-wait" aria-hidden="true" />}{!here.length && !wait && <p className="muted cal-free">{d === today ? 'Nothing due today' : 'Nothing planned'}</p>}</div>
          <button type="button" className="round-btn cal-add" aria-label={`Add on ${fullDay(d)}`} onClick={e => onAdd(d, e.currentTarget)}><Icon name="plus" size={16} /></button>
        </section>) })}
    </div>
  )
}
