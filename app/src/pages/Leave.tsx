import { useMemo, useState } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { post } from '../api'
import { fullDay, holidayEvent, monthName, monthStart, plural, shiftMonth, useLeaveEvents, useTimeOff, useTimeOffRange } from '../calendar/data'
import { MonthView } from '../calendar/Grid'
import { Checkbox, DatePicker, Segmented, Select, useConfirm } from '../controls'
import { addDays, changed, firstName, fmtDate, LEAVE_LABEL, parseDate, shortDay, todayIso, useAction, useAuth, useData, useDirectory, useToast } from '../lib'
import { useCreate } from '../popups'
import { useShown } from '../lists'
import { dayWord, MyBalances, TeamBalances, useBalances } from './LeaveBalances'
import { Page } from '../Shell'
import type { Leave as LeaveT, LeaveKind, WorkspaceSettings } from '../types'
import { Avatar, Empty, Field, Icon, Loading, Modal, Pill, Section } from '../ui'

const STATUS_TONE: Record<string, string> = { Pending: 'yellow', Approved: 'mint', Declined: 'coral', Cancelled: 'sand' }
const KIND_LABEL: Record<LeaveKind, string> = { Paid: 'Paid leave', Casual: 'Casual leave', Sick: 'Sick leave', CompOff: 'Comp-off', Unpaid: 'Unpaid leave' }
/** With the kind when leave is counted, and always the plain word for everyone else. */
const leaveName = (l: LeaveT) => (!l.kind || (l.kind === 'Paid' && l.type !== 'HalfDay') || l.type === 'Sick' ? LEAVE_LABEL[l.type] : `${KIND_LABEL[l.kind]}${l.type === 'HalfDay' ? ', half day' : ''}`)
const TYPES = ['Leave', 'Sick', 'HalfDay', 'WorkFromHome'] as const
const dates = (l: { startDate: string; endDate: string }) => `${shortDay(l.startDate)} ${fmtDate(l.startDate)}${l.endDate !== l.startDate ? ` – ${shortDay(l.endDate)} ${fmtDate(l.endDate)}` : ''}`
const few = (names: (string | undefined)[]) => names.length > 6 ? `${names.slice(0, 5).join(', ')} and ${names.length - 5} more` : names.join(', ')
const days = (n: number) => plural(n, 'working day')

export default function Leave() {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const create = useCreate(), confirm = useConfirm(), nav = useNavigate()
  const { run, busy } = useAction()
  const [params, setParams] = useSearchParams()
  const today = todayIso(), year = today.slice(0, 4)
  // Requests for later months must not hide until someone opens that month, so this looks half a year ahead.
  const near = useTimeOffRange(today, addDays(shiftMonth(today, 7), -1))
  const whole = useTimeOffRange(`${year}-01-01`, today)
  const all = useMemo(() => [...new Map([...(whole.data?.leave ?? []), ...(near.data?.leave ?? [])].map(l => [l.id, l])).values()].sort((a, b) => (a.startDate < b.startDate ? -1 : 1)), [whole.data, near.data])
  const toDecide = all.filter(l => l.canDecide && l.status === 'Pending')
  const mine = all.filter(l => l.memberId === me?.memberId)
  const coming = mine.filter(l => l.endDate >= today), past = mine.filter(l => l.endDate < today && l.startDate >= `${year}-01-01`).reverse()
  const away = all.filter(l => l.status === 'Approved' && l.endDate >= today && l.startDate <= addDays(today, 30))
  const [someAway, moreAway] = useShown(away, 20, '', 'people'), [asks, moreAsks] = useShown(toDecide, 20, '', 'requests')
  const awayToday = away.filter(l => l.startDate <= today && l.type !== 'WorkFromHome')
  const taken = (types: string[]) => mine.filter(l => l.status === 'Approved' && types.includes(l.type) && l.startDate >= `${year}-01-01` && l.startDate <= today).reduce((n, l) => n + l.workingDays, 0)
  const month = /^\d{4}-\d{2}$/.test(params.get('month') ?? '') ? `${params.get('month')}-01` : monthStart(today)
  const setMonth = (m: string) => setParams(p => { const n = new URLSearchParams(p); if (m.slice(0, 7) === today.slice(0, 7)) n.delete('month'); else n.set('month', m.slice(0, 7)); return n }, { replace: true })
  const { data: book } = useBalances()
  const ready = !!near.data && !!book

  const cancel = async (l: LeaveT) => {
    if (await confirm({ title: l.status === 'Approved' ? 'Cancel this time off?' : 'Cancel this request?', body: `${leaveName(l)}, ${dates(l)}.${l.status === 'Approved' && l.startDate < today ? ' Days that are over stay; only the rest is given back.' : ''} ${l.approverMemberId && l.approverMemberId !== me?.memberId ? 'Your approver is told.' : ''}`, confirm: 'Cancel it', cancel: 'Keep it', danger: true }))
      run(async () => { await post(`/leave/${l.id}/cancel`); changed() }, 'Cancelled.')
  }

  return (
    <Page back={{ to: '/calendar', label: 'Calendar' }} title="Leave & time off"
      subtitle={!ready ? 'Ask for time off and see who is away' : awayToday.length ? `${plural(awayToday.length, 'person', 'people')} away today` : 'Everyone is in today'}
      actions={<button className="btn light" onClick={() => create.leave()}><Icon name="leave" />Request time off</button>}>
      {!ready ? near.error ? <Empty title="We couldn't load this" action={<button className="btn" onClick={changed}>Try again</button>}>Check your connection.</Empty> : <div className="lv-grid"><Loading rows={3} /><Loading rows={2} /></div> : <div className="lv-grid">
        <div className="stack lv-col">
          {toDecide.length > 0 && <Section title="Waiting for you" action={<Pill tone="yellow">{toDecide.length}</Pill>}>
            {asks.map(l => <Decide key={l.id} l={l} also={all.filter(x => x.status === 'Approved' && x.type !== 'WorkFromHome' && x.memberId !== l.memberId && x.startDate <= l.endDate && x.endDate >= l.startDate)} />)}{moreAsks}
          </Section>}
          <Section title="Your time off" white>
            {book?.on ? <MyBalances data={book} /> : <div className="lv-sums" aria-label={`Taken in ${year}`}>
              {([['Leave', ['Leave', 'HalfDay'], 'pink'], ['Sick leave', ['Sick'], 'pink'], ['From home', ['WorkFromHome'], 'lavender']] as const).map(([name, types, tone]) => { const n = taken([...types]); return (
                <div key={name}><i className={tone} /><b>{whole.data ? n : '–'}</b><span>{name}<small>{n === 1 ? 'day' : 'days'} in {year}</small></span></div>) })}
            </div>}
            {mine.length === 0 && whole.data && <Empty title="No time off yet" action={<button className="btn ghost" onClick={() => create.leave()}>Request time off</button>}>Your requests and their answers show here.</Empty>}
            {coming.length > 0 && <Mine title="Coming up" list={coming} busy={busy} onCancel={cancel} />}
            {past.length > 0 && <Mine title={`Earlier in ${year}`} list={past} busy={busy} />}
            <p className="small muted lv-note"><Icon name="lock" size={14} />Reasons are encrypted. Only you, your approver and admins can read them.</p>
          </Section>
        </div>
        <div className="stack lv-col">
          <Section title={monthName(month)} white action={<span className="lv-nav"><button type="button" className="round-btn" aria-label="Previous month" onClick={() => setMonth(shiftMonth(month, -1))}><Icon name="left" /></button><button type="button" className="round-btn" aria-label="Next month" onClick={() => setMonth(shiftMonth(month, 1))}><Icon name="right" /></button></span>}>
            <TeamMonth month={month} onDay={d => nav(`/calendar?view=agenda&date=${d}&hide=tasks,projects`)} />
          </Section>
          <Section title="Away soon" action={<Link className="btn ghost small" to="/calendar?view=agenda&hide=tasks,projects">See in calendar</Link>}>
            {away.length === 0 && <p className="muted lv-none">No one is away in the next 30 days.</p>}
            {away.length > 0 && <div className="lv-away">{someAway.map(l => { const m = byId(l.memberId); return (
              <div key={l.id}><Avatar name={m?.name} color={m?.avatarColor} size={36} /><span className="lv-text"><b>{m?.name}</b><small>{LEAVE_LABEL[l.type]} · {dates(l)}</small></span>
                {l.startDate <= today && <Pill tone={l.type === 'WorkFromHome' ? 'lavender' : 'pink'}>Today</Pill>}</div>) })}{moreAway}</div>}
          </Section>
        </div>
        <div className="lv-wide"><TeamBalances /></div>
      </div>}
    </Page>
  )
}

function Mine({ title, list, busy, onCancel }: { title: string; list: LeaveT[]; busy: boolean; onCancel?: (l: LeaveT) => void }) {
  const { byId } = useDirectory()
  return <div className="lv-list"><h3>{title}</h3>{list.map(l => (
    <div key={l.id} className="lv-row">
      <span className="lv-text"><b>{dates(l)}</b><small>{leaveName(l)} · {days(l.workingDays)}{l.status === 'Pending' && l.approverMemberId ? ` · Waiting for ${byId(l.approverMemberId)?.name}` : ''}</small></span>
      <Pill tone={STATUS_TONE[l.status]}>{l.status}</Pill>
      {onCancel && (l.status === 'Pending' || (l.status === 'Approved' && l.endDate >= todayIso())) && <button type="button" className="round-btn" disabled={busy} aria-label={`Cancel ${LEAVE_LABEL[l.type].toLowerCase()}, ${dates(l)}`} title="Cancel" onClick={() => onCancel(l)}><Icon name="x" size={16} /></button>}
    </div>))}</div>
}

/** One request to answer. Each has its own note, sent only with that answer. */
function Decide({ l, also }: { l: LeaveT; also: LeaveT[] }) {
  const { byId } = useDirectory()
  const { run, busy } = useAction()
  const [note, setNote] = useState('')
  const m = byId(l.memberId), name = firstName(m?.name)
  const answer = (yes: boolean) => run(async () => { await post(`/leave/${l.id}/${yes ? 'approve' : 'decline'}`, { note }); changed() }, yes ? `Approved. ${name} has been told.` : `Declined. ${name} has been told.`)
  return (
    <div className="card lv-ask" role="group" aria-label={`${m?.name}, ${LEAVE_LABEL[l.type].toLowerCase()}, ${dates(l)}`}>
      <div className="lv-ask-who"><Avatar name={m?.name} color={m?.avatarColor} size={44} /><span className="lv-text"><b>{m?.name}</b><small>{leaveName(l)} · {days(l.workingDays)}</small></span><b className="lv-when">{dates(l)}</b></div>
      {l.leftAfter != null && <p className={'small lv-also' + (l.leftAfter < 0 ? ' err' : ' muted')}>{l.leftAfter < 0 ? `This is ${dayWord(-l.leftAfter)} more than ${name} has left. You can still approve it.` : `${name} has ${dayWord(l.leftAfter)} left after this.`}</p>}
      {l.reason && <p className="lv-reason">{l.reason}</p>}
      {also.length > 0 && <p className="small muted lv-also">Also away then: {few([...new Set(also.map(x => byId(x.memberId)?.name))])}</p>}
      <div className="lv-answer"><input className="input" placeholder={`Note to ${name} (optional)`} aria-label={`Note to ${m?.name}`} value={note} maxLength={500} onChange={e => setNote(e.target.value)} />
        <button type="button" className="btn" disabled={busy} onClick={() => answer(true)}>Approve</button><button type="button" className="btn ghost" disabled={busy} onClick={() => answer(false)}>Decline</button></div>
    </div>
  )
}

function TeamMonth({ month, onDay }: { month: string; onDay: (d: string) => void }) {
  const last = addDays(shiftMonth(month, 1), -1), [focus, setFocus] = useState('')
  const { leave, holidays } = useTimeOff(month, last)
  const off = useLeaveEvents(leave)
  const events = useMemo(() => [...holidays.map(holidayEvent), ...off], [holidays, off])
  const here = focus.slice(0, 7) === month.slice(0, 7) ? focus : todayIso().slice(0, 7) === month.slice(0, 7) ? todayIso() : month
  return <>
    <MonthView mini slots={4} month={month} events={events} focus={here} onFocus={d => { if (d >= month && d <= last) setFocus(d) }} onDay={onDay} onEvent={() => {}} label={`Team time off, ${monthName(month)}`} />
    <div className="cal-key small muted"><span><i className="k leave" />Away</span><span><i className="k home" />From home</span><span><i className="k holiday" />Holiday</span><span><i className="k pending" />Waiting</span></div>
  </>
}

/** Asks for time off. Counts the working days as the dates change, leaving out weekends and holidays. */
export function RequestModal({ day, onClose, onDone }: { day?: string; onClose: () => void; onDone: () => void }) {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const toast = useToast()
  const [type, setType] = useState<LeaveT['type']>('Leave')
  const [start, setStart] = useState(day ?? todayIso())
  const [until, setUntil] = useState(day ?? todayIso())
  const [reason, setReason] = useState('')
  const { run, busy } = useAction()
  const { data: book } = useBalances(start)
  const [chosen, setChosen] = useState<string>('')
  const counted = !!book?.on, kind = type === 'WorkFromHome' ? 'WorkFromHome' : chosen || book?.balances[0]?.kind || 'Paid'
  const pick = (k: string, half = type === 'HalfDay') => { setChosen(k === 'WorkFromHome' ? '' : k); setType(k === 'WorkFromHome' ? k : half ? 'HalfDay' : k === 'Sick' ? 'Sick' : 'Leave') }
  const has = counted ? book.balances.find(b => b.kind === kind) : undefined
  const end = type === 'HalfDay' ? start : until
  const { data: ws } = useData<WorkspaceSettings>('/workspace')
  const { leave, holidays, loaded } = useTimeOff(start, addDays(end, 14))
  const office = byId(me?.memberId)?.officeId
  const span = Array.from({ length: Math.min(91, Math.max(1, Math.round((parseDate(end).getTime() - parseDate(start).getTime()) / 86400000) + 1)) }, (_, i) => addDays(start, i))
  const works = (d: string) => (((ws?.workDays ?? 31) >> ((parseDate(d).getDay() + 6) % 7)) & 1) === 1
  const free = holidays.filter(h => h.isDayOff && (!h.officeId || h.officeId === office) && works(h.date) && span.includes(h.date))
  const count = span.filter(d => works(d) && !free.some(h => h.date === d)).length * (type === 'HalfDay' ? 0.5 : 1)
  const overlap = leave.filter(l => l.startDate <= end && l.endDate >= start)
  const own = overlap.find(l => l.memberId === me?.memberId)
  const others = [...new Set(overlap.filter(l => l.memberId !== me?.memberId && l.status === 'Approved' && l.type !== 'WorkFromHome').map(l => byId(l.memberId)?.name))]
  const send = () => run(async () => {
    const r = await post<{ status: string; approver: string }>('/leave', { type, startDate: start, endDate: end, reason, ...(counted && type !== 'WorkFromHome' && { kind }) })
    onDone(); onClose()
    toast(r.status === 'Approved' ? 'Added to the calendar.' : `Request sent to ${byId(r.approver)?.name ?? 'your manager'}.`)
  })
  return (
    <Modal title="Request time off" onClose={onClose} guard footer={<><button type="button" className="btn ghost" onClick={onClose}>Cancel</button>
      <button type="button" className="btn" disabled={busy || !!own} onClick={send}>Send request</button></>}>
      {counted ? <><Field label="What kind">{id => <Select id={id} value={kind} onChange={k => pick(k)} options={[...book.balances.map(b => ({ value: b.kind as string, label: b.label, hint: b.left === null ? 'No limit' : `${dayWord(b.left)} left${b.waiting ? `, ${b.waiting} waiting` : ''}` })), { value: 'WorkFromHome', label: 'Work from home', hint: 'Not leave' }]} />}</Field>
        <Checkbox checked={type === 'HalfDay'} disabled={type === 'WorkFromHome'} onChange={h => pick(kind, h)}>Half a day only</Checkbox></>
        : <div className="field"><span className="label">What kind</span><div className="lv-types"><Segmented label="What kind" value={type} onChange={setType} options={TYPES.map(value => ({ value, label: LEAVE_LABEL[value] }))} /></div></div>}
      <div className="form-grid two">
        <Field label={type === 'HalfDay' ? 'Day' : 'From'}>{id => <DatePicker id={id} value={start} required onChange={d => { setStart(d); if (until < d) setUntil(d) }} />}</Field>
        {type !== 'HalfDay' && <Field label="To">{id => <DatePicker id={id} value={until} required onChange={setUntil} min={start} max={addDays(start, 90)} from={start} />}</Field>}
      </div>
      <div className={'lv-count' + (own ? ' bad' : '')} role="status"><b>{count}</b>
        <span>{own ? <>You already have {LEAVE_LABEL[own.type].toLowerCase()} on {dates(own)}</> : <>{count === 1 ? 'working day' : count === 0.5 ? 'of a working day' : 'working days'}{start !== end ? `, back on ${nextDay(end, works, holidays.filter(h => h.isDayOff && (!h.officeId || h.officeId === office)).map(h => h.date))}` : ''}</>}
          <small>{own ? 'Pick other days, or cancel that one first.' : [free.length > 0 && `${free.map(h => h.name).join(', ')} not counted.`, count === 0 && 'These days are already free.', others.length > 0 && `Also away: ${few(others)}.`, type === 'WorkFromHome' && 'Your hours target stays the same.'].filter(Boolean).join(' ') || (loaded ? 'No one else is away then.' : ' ')}</small></span></div>
      {has && has.left !== null && !own && (() => { const after = has.left - has.waiting - count; return <p className={'small lv-also' + (after < 0 ? ' err' : ' muted')}>{after < 0 ? `That is ${dayWord(-after)} more than you have. You can still ask.` : `${dayWord(after)} of ${has.label.toLowerCase()} left after this${has.waiting ? ', counting what is waiting' : ''}.`}</p> })()}
      <Field label="Reason" hint="Optional. Encrypted, seen only by you, your approver and admins.">{id => <textarea id={id} className="textarea short" value={reason} onChange={e => setReason(e.target.value)} maxLength={500} />}</Field>
    </Modal>
  )
}
/** The first working day after `d`. */
function nextDay(d: string, works: (d: string) => boolean, off: string[]) {
  let x = addDays(d, 1)
  for (let i = 0; i < 14 && (!works(x) || off.includes(x)); i++) x = addDays(x, 1)
  return fullDay(x).replace(/ \d{4}$/, '')
}
