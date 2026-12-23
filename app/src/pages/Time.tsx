import { useEffect, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { download, post } from '../api'
import { Page } from '../Shell'
import { addDays, fmtDate, hrs, isLead, shortDay, todayIso, useAction, useAuth, useData, useDirectory, weekNumber, weekStartOf } from '../lib'
import type { MyWeek, TeamRow, Timer } from '../types'
import { Avatar, Bar, Empty, ErrorState, Field, Icon, Loading, Modal, Pill, Section } from '../ui'
import { LogTimeModal } from './TaskDetail'

const SHEET_TONE: Record<string, string> = { Draft: 'yellow', Submitted: 'lavender', Approved: 'mint', Returned: 'coral' }
const SHEET_LABEL: Record<string, string> = { Draft: 'Not sent', Submitted: 'Waiting for approval', Approved: 'Approved', Returned: 'Sent back' }

function useElapsed(startedAt?: string) {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => { if (!startedAt) return; const t = setInterval(() => setNow(Date.now()), 1000); return () => clearInterval(t) }, [startedAt])
  if (!startedAt) return ''
  const s = Math.max(0, Math.floor((now - new Date(startedAt).getTime()) / 1000))
  return `${Math.floor(s / 3600)}:${String(Math.floor((s % 3600) / 60)).padStart(2, '0')}:${String(s % 60).padStart(2, '0')}`
}

export function WeekGrid({ week }: { week: MyWeek }) {
  const days = Array.from({ length: 7 }, (_, i) => addDays(week.weekStart, i))
  if (week.rows.length === 0) return <p className="muted" style={{ margin: 0 }}>No time logged this week yet.</p>
  return (
    <div style={{ overflowX: 'auto' }} tabIndex={0} role="region" aria-label="Timesheet table, scrolls sideways">
      <p className="small muted phone-only" style={{ margin: 0, position: 'sticky', left: 0 }}>Swipe the table sideways to see more.</p>
      <table className="grid-week">
        <thead><tr><th>Task</th>{days.map(d => <th key={d} className="num">{shortDay(d)} {fmtDate(d).split(' ')[0]}</th>)}<th className="num">Total</th></tr></thead>
        <tbody>
          {week.rows.map((r, i) => (
            <tr key={r.taskId ?? 'general' + i}>
              <td style={{ minWidth: 200 }}><span style={{ display: 'inline-block', width: 8, height: 8, borderRadius: 2, background: r.projectColor, marginRight: 8 }} />
                {r.taskId ? <Link to={`/tasks/${r.taskId}`}>{r.title}</Link> : r.title}<div className="small muted">{r.projectName}</div></td>
              {r.perDay.map((h, j) => <td key={j} className="num">{h ? hrs(h) : <span className="muted">–</span>}</td>)}
              <td className="num"><b>{hrs(r.total)}</b></td>
            </tr>
          ))}
          <tr><td><b>Day total</b></td>{week.dayTotals.map((h, j) => <td key={j} className="num"><b>{h ? hrs(h) : '–'}</b></td>)}<td className="num"><b>{hrs(week.total)}</b></td></tr>
        </tbody>
      </table>
    </div>
  )
}

export default function Time() {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const [params, setParams] = useSearchParams()
  const weekStart = params.get('week') ?? weekStartOf(todayIso())
  const tab = params.get('tab') ?? 'mine'
  const { data: week, error, loading, reload } = useData<MyWeek>(`/time/week?weekStart=${weekStart}`)
  const { data: timer, setData: setTimer } = useData<Timer | null>('/timer')
  const { data: team } = useData<{ rows: TeamRow[] } | TeamRow[]>(isLead(me) && tab === 'team' ? `/time/team?weekStart=${weekStart}` : null, [tab])
  const { data: queue } = useData<{ id: string }[]>(isLead(me) ? '/timesheets/review' : null)
  const elapsed = useElapsed(timer?.startedAt)
  const { run, busy } = useAction()
  const [logOpen, setLogOpen] = useState(false)
  const [exportOpen, setExportOpen] = useState(false)
  const go = (w: string, t = tab) => setParams({ week: w, tab: t }, { replace: true })
  const teamRows = Array.isArray(team) ? team : team?.rows ?? []
  const isThisWeek = weekStart === weekStartOf(todayIso())

  const pct = week && week.expected ? Math.round((week.total / week.expected) * 100) : 0
  const canSubmit = week && (week.timesheetStatus === 'Draft' || week.timesheetStatus === 'Returned') && week.total > 0

  return (
    <Page compact eyebrow={`Week ${weekNumber(weekStart)} · ${fmtDate(weekStart)} – ${fmtDate(addDays(weekStart, 6))}`}
      title={week ? `${hrs(week.total)} of ${hrs(week.expected)}` : 'Time'}
      subtitle={week ? `${week.daysAway ? `Target lowered for ${week.daysAway} day${week.daysAway === 1 ? '' : 's'} off. ` : ''}${hrs(week.timerHours)} from the timer, ${hrs(week.manualHours)} typed in.` : ' '}
      actions={<>
        {timer ? <button className="btn light" disabled={busy} onClick={() => run(async () => { await post('/timer/stop'); setTimer(null); reload() }, 'Timer stopped and time logged.')}>
          <span className="timer-live"><span className="pulse" />{elapsed}</span> Stop</button>
          : <button className="btn light" onClick={() => setLogOpen(true)} disabled={week?.locked}><Icon name="plus" />Log time</button>}
        {canSubmit && <button className="btn on-dark-ghost" disabled={busy} onClick={() => run(async () => { await post('/timesheets/submit', { weekStart }); reload() }, 'Timesheet sent for approval.')}>Send timesheet</button>}
      </>}>
      <div className="spread">
        <div className="chips">
          <button className={'chip' + (tab === 'mine' ? ' on' : '')} onClick={() => go(weekStart, 'mine')}>My week</button>
          {isLead(me) && <button className={'chip' + (tab === 'team' ? ' on' : '')} onClick={() => go(weekStart, 'team')}>Team</button>}
          {isLead(me) && <Link to="/time/review" className="chip" style={{ textDecoration: 'none' }}>To approve {queue?.length ? <b>· {queue.length}</b> : ''}</Link>}
        </div>
        <div className="chips">
          <button className="chip" onClick={() => go(addDays(weekStart, -7))} aria-label="Previous week">← Prev</button>
          {!isThisWeek && <button className="chip" onClick={() => go(weekStartOf(todayIso()))}>This week</button>}
          <button className="chip" onClick={() => go(addDays(weekStart, 7))} disabled={isThisWeek} aria-label="Next week">Next →</button>
          <button className="chip" onClick={() => setExportOpen(true)}><Icon name="download" size={14} /> Export CSV</button>
        </div>
      </div>

      {timer && <div className="card lavender spread"><span style={{ flex: 1, minWidth: 0 }}><span className="timer-live"><span className="pulse" /><b>Timer running</b></span><span style={{ display: 'block' }}>{timer.taskTitle} <span className="small">· {timer.projectName}</span></span></span><b>{elapsed}</b></div>}

      {tab === 'mine' && (loading && !week ? <Loading /> : error ? <ErrorState error={error} retry={reload} /> : week && <>
        <div className="row">
          <div className="tile lavender" style={{ minHeight: 0 }}><div className="tile-top"><span className="tile-icon"><Icon name="clock" /></span><span className="pill dark">{pct}% of target</span></div><Bar value={pct} label="Hours logged of weekly target" /><div><div className="big-num">{hrs(week.total)}</div><div>logged of {hrs(week.expected)}</div></div></div>
          <div className={`tile ${SHEET_TONE[week.timesheetStatus]}`} style={{ minHeight: 0 }}>
            <div className="tile-top"><span className="tile-icon"><Icon name={week.locked ? 'lock' : 'calendar'} /></span><span className="pill dark">Timesheet</span></div>
            <div><div className="big-num" style={{ fontSize: 30 }}>{SHEET_LABEL[week.timesheetStatus]}</div>
              {week.reviewNote && <div className="small" style={{ marginTop: 6 }}>Note: “{week.reviewNote}”</div>}
              {week.locked && <div className="small" style={{ marginTop: 6 }}>This week is locked while it is reviewed.</div>}</div>
          </div>
          {week.byProject.length > 0 && <div className="tile sand" style={{ minHeight: 0 }}><div className="label">By project</div>
            <div className="stack" style={{ gap: 8 }}>{week.byProject.map(p => <div key={p.name} className="spread small"><span><span style={{ display: 'inline-block', width: 8, height: 8, borderRadius: 2, background: p.color, marginRight: 6 }} />{p.name}</span><b>{hrs(p.hours)}</b></div>)}</div></div>}
        </div>
        <Section title="This week" white><WeekGrid week={week} /></Section>
        <p className="small muted"><Icon name="shield" size={12} /> Project Tracker only counts the time you log or time with the timer. It never records your screen, keystrokes or apps.</p>
      </>)}

      {tab === 'team' && isLead(me) && (
        <Section title="Team hours" white>
          {teamRows.length === 0 ? <Empty title="No one to show">Hours appear here for the people you can see under your privacy settings.</Empty> : (
            <div style={{ overflowX: 'auto' }} tabIndex={0} role="region" aria-label="Timesheet table, scrolls sideways">
              <p className="small muted phone-only" style={{ margin: 0, position: 'sticky', left: 0 }}>Swipe the table sideways to see more.</p>
              <table className="grid-week">
                <thead><tr><th>Person</th>{Array.from({ length: 7 }, (_, i) => <th key={i} className="num">{shortDay(addDays(weekStart, i))}</th>)}<th className="num">Total</th><th>Timesheet</th></tr></thead>
                <tbody>{teamRows.map(r => { const m = byId(r.memberId); return (
                  <tr key={r.memberId}>
                    <td style={{ minWidth: 190 }}><span style={{ display: 'flex', gap: 10, alignItems: 'center' }}><Avatar name={m?.name} color={m?.avatarColor} size={28} />{m?.name}</span></td>
                    {r.perDay.map((h, i) => <td key={i} className="num">{h ? hrs(h) : '–'}</td>)}
                    <td className="num"><Pill tone={r.overtime ? 'coral' : 'lavender'}>{hrs(r.total)} / {hrs(r.expected)}</Pill></td>
                    <td><Pill tone={SHEET_TONE[r.timesheetStatus] ?? 'sand'}>{SHEET_LABEL[r.timesheetStatus] ?? r.timesheetStatus}</Pill></td>
                  </tr>)})}</tbody>
              </table>
            </div>
          )}
        </Section>
      )}
      {logOpen && <LogTimeModal onClose={() => setLogOpen(false)} onSaved={reload} />}
      {exportOpen && <ExportModal weekStart={weekStart} onClose={() => setExportOpen(false)} />}
    </Page>
  )
}

function ExportModal({ weekStart, onClose }: { weekStart: string; onClose: () => void }) {
  const [from, setFrom] = useState(weekStart.slice(0, 8) + '01')
  const [to, setTo] = useState(todayIso())
  const { run, busy } = useAction()
  return (
    <Modal title="Export hours" onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button>
      <button className="btn" disabled={busy} onClick={() => run(async () => { await download(`/time/export.csv?from=${from}&to=${to}`, 'hours.csv'); onClose() })}><Icon name="download" size={16} />Download CSV</button></>}>
      <p className="muted" style={{ margin: 0 }}>Opens in Excel or Google Sheets. It includes only the people whose hours you're allowed to see.</p>
      <div className="form-grid">
        <Field label="From">{id => <input id={id} type="date" className="input" value={from} onChange={e => setFrom(e.target.value)} />}</Field>
        <Field label="To">{id => <input id={id} type="date" className="input" value={to} onChange={e => setTo(e.target.value)} />}</Field>
      </div>
    </Modal>
  )
}

export function TimesheetReview() {
  const { byId } = useDirectory()
  const { data: queue, loading, reload } = useData<{ id: string; memberId: string; weekStart: string; submittedAt: string; hours: number }[]>('/timesheets/review')
  const [openId, setOpenId] = useState<string | null>(null)
  const open = queue?.find(q => q.id === openId) ?? queue?.[0]
  const { data: week } = useData<MyWeek>(open ? `/time/week?weekStart=${open.weekStart}&memberId=${open.memberId}` : null)
  const [note, setNote] = useState('')
  const { run, busy } = useAction()
  const who = byId(open?.memberId)

  const decide = (action: 'approve' | 'return') => run(async () => {
    await post(`/timesheets/${open!.id}/${action}`, { note }); setNote(''); setOpenId(null); reload()
  }, action === 'approve' ? 'Approved.' : 'Sent back with your note.')

  return (
    <Page compact eyebrow="Time" title={queue?.length ? `${queue.length} timesheet${queue.length === 1 ? '' : 's'} to approve` : 'Timesheets'} subtitle="Check the week, then approve or send it back with a note.">
      {loading ? <Loading /> : !queue?.length ? <Empty title="You're all caught up" action={<Link to="/time" className="btn">Back to time</Link>}>When someone who reports to you sends a timesheet, it shows up here.</Empty> : (
        <div className="row">
          <Section title="Waiting" style={{ flex: '1 1 300px', maxWidth: 380 }}>
            {queue.map(q => { const m = byId(q.memberId); return (
              <button key={q.id} className={'convo' + (open?.id === q.id ? ' on' : '')} onClick={() => setOpenId(q.id)}>
                <Avatar name={m?.name} color={m?.avatarColor} /><span style={{ flex: 1 }}><b>{m?.name}</b><div className="small muted">Week of {fmtDate(q.weekStart)}</div></span><b>{hrs(q.hours)}</b>
              </button>)})}
          </Section>
          {open && <Section title={`${who?.name ?? ''} · week of ${fmtDate(open.weekStart)}`} white style={{ flex: '2 1 560px' }}>
            {week ? <><div className="chips"><Pill tone={week.total > week.expected * 1.125 ? 'coral' : 'lavender'}>{hrs(week.total)} of {hrs(week.expected)}</Pill>
              {week.daysAway > 0 && <Pill tone="pink">{week.daysAway} day{week.daysAway === 1 ? '' : 's'} off</Pill>}
              <Pill tone="sand">{hrs(week.timerHours)} timer · {hrs(week.manualHours)} typed</Pill></div>
              <WeekGrid week={week} /></> : <Loading rows={1} />}
            <Field label="Note" hint="Needed when you send it back.">{id => <input id={id} className="input" value={note} onChange={e => setNote(e.target.value)} maxLength={300} placeholder="e.g. Please split Tuesday across the two tasks" />}</Field>
            <div className="chips"><button className="btn" disabled={busy} onClick={() => decide('approve')}><Icon name="check" />Approve</button>
              <button className="btn ghost" disabled={busy || !note.trim()} onClick={() => decide('return')}>Send back</button></div>
          </Section>}
        </div>
      )}
    </Page>
  )
}
