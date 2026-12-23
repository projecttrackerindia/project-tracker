import { useState } from 'react'
import { post } from '../api'
import { Page } from '../Shell'
import { fmtDate, iso, LEAVE_LABEL, parseDate, todayIso, useAction, useAuth, useData, useDirectory, fmtDay } from '../lib'
import type { Holiday, Leave as LeaveT } from '../types'
import { Avatar, Field, Icon, Modal, Pill, Section } from '../ui'

const TONE: Record<string, string> = { Leave: 'pink', Sick: 'pink', HalfDay: 'pink', WorkFromHome: 'lavender' }
const STATUS_TONE: Record<string, string> = { Pending: 'yellow', Approved: 'mint', Declined: 'coral', Cancelled: 'sand' }
const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December']

export default function Leave() {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const now = parseDate(todayIso())
  const [ym, setYm] = useState({ y: now.getFullYear(), m: now.getMonth() + 1 })
  const { data, reload } = useData<{ leave: LeaveT[]; holidays: Holiday[] }>(`/leave?year=${ym.y}&month=${ym.m}`)
  const leave = data?.leave
  const holidays = data?.holidays
  const [open, setOpen] = useState(false)
  const { run, busy } = useAction()
  const [decideNote, setDecideNote] = useState('')

  const first = new Date(ym.y, ym.m - 1, 1)
  const lead = (first.getDay() + 6) % 7
  const days = new Date(ym.y, ym.m, 0).getDate()
  const cells = Array.from({ length: lead + days }, (_, i) => (i < lead ? null : iso(new Date(ym.y, ym.m - 1, i - lead + 1))))
  const shift = (d: number) => setYm(({ y, m }) => { const x = new Date(y, m - 1 + d, 1); return { y: x.getFullYear(), m: x.getMonth() + 1 } })
  const active = (leave ?? []).filter(l => l.status === 'Approved' || l.status === 'Pending')
  const mine = (leave ?? []).filter(l => l.memberId === me?.memberId)
  const toDecide = (leave ?? []).filter(l => l.canDecide && l.status === 'Pending')
  const awayToday = active.filter(l => l.status === 'Approved' && l.startDate <= todayIso() && l.endDate >= todayIso())

  return (
    <Page compact eyebrow="Leave & time off" title={awayToday.length ? `${awayToday.length} away today` : 'Everyone is in today'}
      subtitle="Approved leave lowers the hours target, so nobody looks behind for taking a day off."
      actions={<button className="btn light" onClick={() => setOpen(true)}><Icon name="plus" />Request time off</button>}>
      {toDecide.length > 0 && <Section title="Waiting for you">
        {toDecide.map(l => { const m = byId(l.memberId); return (
          <div key={l.id} className="card" style={{ display: 'flex', gap: 12, alignItems: 'center', flexWrap: 'wrap' }}>
            <Avatar name={m?.name} color={m?.avatarColor} />
            <span style={{ flex: 1, minWidth: 200 }}><b>{m?.name}</b> · {LEAVE_LABEL[l.type]} · {fmtDate(l.startDate)}{l.endDate !== l.startDate && ` – ${fmtDate(l.endDate)}`} <span className="muted">({l.workingDays} working day{l.workingDays === 1 ? '' : 's'})</span>
              {l.reason && <div className="small muted">“{l.reason}”</div>}</span>
            <input className="input" style={{ width: 220, height: 40 }} placeholder="Note (optional)" aria-label="Note" value={decideNote} onChange={e => setDecideNote(e.target.value)} />
            <button className="btn small" disabled={busy} onClick={() => run(async () => { await post(`/leave/${l.id}/approve`, { note: decideNote }); setDecideNote(''); reload() }, 'Approved.')}>Approve</button>
            <button className="btn small ghost" disabled={busy} onClick={() => run(async () => { await post(`/leave/${l.id}/decline`, { note: decideNote }); setDecideNote(''); reload() }, 'Declined.')}>Decline</button>
          </div>)})}
      </Section>}

      <div className="row">
        <Section title={`${MONTHS[ym.m - 1]} ${ym.y}`} white style={{ flex: '2 1 620px' }}
          action={<div className="chips"><button className="chip" onClick={() => shift(-1)} aria-label="Previous month">←</button><button className="chip" onClick={() => shift(1)} aria-label="Next month">→</button></div>}>
          <div className="cal" role="group" aria-label="Team leave calendar">
            {['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'].map(d => <div key={d} aria-hidden="true" className="small muted" style={{ fontWeight: 600, padding: '0 4px' }}>{d}</div>)}
            {cells.map((d, i) => {
              if (!d) return <div key={i} className="cal-day off" />
              const hol = (holidays ?? []).filter(h => h.date === d && h.isDayOff)
              const away = active.filter(l => l.startDate <= d && l.endDate >= d)
              const weekend = [0, 6].includes(parseDate(d).getDay())
              return (
                <div key={d} className="cal-day" aria-label={`${fmtDay(d)}${hol.length ? `, ${hol.map(h => h.name).join(', ')}` : ''}${away.length ? `, away: ${away.map(l => `${byId(l.memberId)?.name}${l.status === 'Pending' ? ' (pending)' : ''}`).join(', ')}` : ''}`} style={{ background: weekend ? 'var(--sand)' : undefined, outline: d === todayIso() ? '2px solid var(--ink)' : undefined }}>
                  <span style={{ fontWeight: 700 }}>{parseDate(d).getDate()}</span>
                  {hol.map(h => <span key={h.id} className="tag mint" title={h.name}>{h.name}</span>)}
                  {away.slice(0, 3).map(l => <span key={l.id} className={`tag ${TONE[l.type]}`} style={l.status === 'Pending' ? { background: 'transparent', boxShadow: 'inset 0 0 0 1.5px currentColor', borderStyle: 'dashed' } : undefined} title={`${byId(l.memberId)?.name}: ${LEAVE_LABEL[l.type]}${l.status === 'Pending' ? ' (pending)' : ''}`}>{byId(l.memberId)?.name.split(' ')[0]}</span>)}
                  {away.length > 3 && <span className="small muted">+{away.length - 3}</span>}
                </div>)
            })}
          </div>
          <div className="chips small"><Pill tone="pink">Leave</Pill><Pill tone="lavender">Work from home</Pill><Pill tone="mint">Holiday</Pill><span className="muted">Outlined = waiting for approval</span></div>
        </Section>
        <Section title="Your requests" style={{ flex: '1 1 320px' }}>
          {mine.length === 0 && <p className="muted" style={{ margin: 0 }}>No requests this month.</p>}
          {mine.map(l => (
            <div key={l.id} className="card stack" style={{ gap: 6 }}>
              <div className="spread"><b>{LEAVE_LABEL[l.type]}</b><Pill tone={STATUS_TONE[l.status]}>{l.status}</Pill></div>
              <span className="small">{fmtDate(l.startDate)}{l.endDate !== l.startDate && ` – ${fmtDate(l.endDate)}`} · {l.workingDays} working day{l.workingDays === 1 ? '' : 's'}</span>
              {l.approverMemberId && l.status === 'Pending' && <span className="small muted">Waiting for {byId(l.approverMemberId)?.name}</span>}
              {(l.status === 'Pending' || (l.status === 'Approved' && l.startDate > todayIso())) &&
                <button className="link-btn small" style={{ alignSelf: 'flex-start' }} onClick={() => run(async () => { await post(`/leave/${l.id}/cancel`); reload() }, 'Cancelled.')}>Cancel request</button>}
            </div>))}
          <p className="small muted" style={{ margin: 0 }}><Icon name="lock" size={12} /> Reasons are encrypted and only you, your approver and admins can read them.</p>
        </Section>
      </div>
      {open && <RequestModal onClose={() => setOpen(false)} onDone={reload} />}
    </Page>
  )
}

export function RequestModal({ day, onClose, onDone }: { day?: string; onClose: () => void; onDone: () => void }) {
  const [type, setType] = useState<LeaveT['type']>('Leave')
  const [start, setStart] = useState(day ?? todayIso())
  const [end, setEnd] = useState(day ?? todayIso())
  const [reason, setReason] = useState('')
  const { run, busy } = useAction()
  return (
    <Modal title="Request time off" onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button>
      <button className="btn" disabled={busy} onClick={() => run(async () => { await post('/leave', { type, startDate: start, endDate: type === 'HalfDay' ? start : end, reason }); onDone(); onClose() }, 'Request sent to your manager.')}>Send request</button></>}>
      <div className="chips">{(['Leave', 'Sick', 'HalfDay', 'WorkFromHome'] as const).map(t => <button key={t} type="button" className={'chip' + (type === t ? ' on' : '')} onClick={() => setType(t)}>{LEAVE_LABEL[t]}</button>)}</div>
      <div className="form-grid">
        <Field label={type === 'HalfDay' ? 'Day' : 'From'}>{id => <input id={id} type="date" className="input" value={start} onChange={e => { setStart(e.target.value); if (end < e.target.value) setEnd(e.target.value) }} />}</Field>
        {type !== 'HalfDay' && <Field label="To">{id => <input id={id} type="date" className="input" value={end} min={start} onChange={e => setEnd(e.target.value)} />}</Field>}
      </div>
      <Field label="Reason" hint="Optional. Encrypted, seen only by you, your approver and admins.">{id => <textarea id={id} className="textarea" value={reason} onChange={e => setReason(e.target.value)} maxLength={500} />}</Field>
      {type === 'WorkFromHome' && <p className="small muted" style={{ margin: 0 }}>Working from home doesn't change your hours target.</p>}
    </Modal>
  )
}
