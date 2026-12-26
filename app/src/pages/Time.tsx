import { useCallback, useMemo, useRef, useState, type ReactNode } from 'react'
import { Link, Navigate, useParams } from 'react-router-dom'
import { ApiError, del, download, get, post } from '../api'
import { useAi } from '../ai'
import { DatePicker, Dot, matches, Segmented, Select, useConfirm } from '../controls'
import { days, h, num, readHours, SHEET_LABEL, SHEET_TONE, useDailyTarget, usePhone, useRemind, useSendTimesheet, useWeekParam, weekLabel } from '../hours'
import { addDays, fmtDate, fmtDay, iso, runsTeam, can, parseDate, shortDay, todayIso, useAction, useAuth, useData, useDirectory, useToast, weekNumber, weekStartOf } from '../lib'
import { useCreate } from '../popups'
import { useShown } from '../lists'
import { SearchBox } from '../settings-ui'
import { Page } from '../Shell'
import { StopButton } from '../timer'
import { repeats, TaskName } from '../taskname'
import type { MyWeek, Task, TeamRow, Timer, WeekRow } from '../types'
import { Avatar, Bar, Empty, ErrorState, Field, Icon, Modal, Pill, Section } from '../ui'
import { Split, WeekPicker } from '../week'

type Tab = 'mine' | 'team' | 'approve'
interface Waiting { id: string; memberId: string; weekStart: string; submittedAt: string; hours: number }
interface TeamWeek { weekStart: string; rows: TeamRow[]; total: number; expected: number; overtime: number; missing: number; toReview: number }

export default function Time() {
  const { me } = useAuth()
  const lead = runsTeam(me)
  const { weekStart, setWeek, params, setParams } = useWeekParam()
  const asked = params.get('tab'), tab: Tab = lead && (asked === 'team' || asked === 'approve') ? asked : 'mine'
  const { data: week, setData: setWeekData, error, reload } = useData<MyWeek>(`/time/week?weekStart=${weekStart}`)
  const { data: timer, setData: setTimer } = useData<Timer | null>('/timer')
  const { data: team, error: teamError, reload: reloadTeam } = useData<TeamWeek>(lead && tab === 'team' ? `/time/team?weekStart=${weekStart}` : null)
  const { data: queue, error: queueError, reload: reloadQueue } = useData<Waiting[]>(lead ? '/timesheets/review' : null)
  const [exporting, setExporting] = useState(false)
  const create = useCreate()
  const go = (t: Tab) => setParams(p => { const n = new URLSearchParams(p); n.delete('person'); n.delete('sheet'); if (t === 'mine') n.delete('tab'); else n.set('tab', t); return n })

  const waiting = queue?.length ?? 0
  const title = tab === 'team' ? team && `${h(team.total)} of ${h(team.expected)}` : tab === 'approve' ? queue && (waiting ? `${waiting} timesheet${waiting === 1 ? '' : 's'} to approve` : 'Nothing to approve') : week && `${h(week.total)} of ${h(week.expected)}`
  const subtitle = tab === 'team' ? 'Hours logged by the people you can see.' : tab === 'approve' ? 'Approve a week, or send it back with a note.'
    : timer ? `Timer running on ${timer.taskTitle}.` : week?.daysAway ? `Your target is lower this week: ${days(week.daysAway)} off.` : 'Type your hours, or use the timer on a task.'

  return (
    <Page eyebrow={tab === 'approve' ? 'Time' : `Week ${weekNumber(weekStart)} · ${weekLabel(weekStart)}`} title={title || undefined} subtitle={subtitle}
      actions={<>
        {timer && <StopButton timer={timer} className="btn light" onStopped={() => { setTimer(null); reload() }} />}
        <button className={timer ? 'btn on-dark-ghost' : 'btn light'} onClick={() => create.time()}><Icon name="clock" />Log time</button>
      </>}>
      <div className={'tm-tools' + (lead ? '' : ' solo')}>
        {lead && <Segmented<Tab> label="Time view" value={tab} onChange={go} options={[{ value: 'mine', label: 'My week' }, { value: 'team', label: 'Team' }, { value: 'approve', label: <>To approve{waiting > 0 && <span className="count">{waiting}</span>}</> }]} />}
        {tab !== 'approve' && <span className="tm-bar-end"><WeekPicker weekStart={weekStart} onChange={setWeek} />
          {can(me, 'data.export') && <button className="btn ghost tm-export" onClick={() => setExporting(true)}><Icon name="download" size={16} />Export</button>}</span>}
      </div>
      {tab === 'mine' && (week ? <MyTimesheet key={weekStart} week={week} weekStart={weekStart} timer={timer} setTimer={setTimer} setWeek={setWeekData} reload={reload} /> : error ? <ErrorState error={error} retry={reload} /> : <Wait />)}
      {tab === 'team' && (team ? <TeamHours team={team} weekStart={weekStart} /> : teamError ? <ErrorState error={teamError} retry={reloadTeam} /> : <Wait />)}
      {tab === 'approve' && (queue ? <Review queue={queue} reload={reloadQueue} /> : queueError ? <ErrorState error={queueError} retry={reloadQueue} /> : <Wait />)}
      {exporting && <ExportModal weekStart={weekStart} onClose={() => setExporting(false)} />}
    </Page>
  )
}

/** Links in emails and notifications point here; approvals are a tab of the Time page. */
export function TimesheetReview() {
  const { id } = useParams()
  return <Navigate to={`/time?tab=approve${id ? `&sheet=${id}` : ''}`} replace />
}

const Wait = () => <div className="stack" role="group" aria-busy="true" aria-label="Loading"><div className="skeleton" style={{ minHeight: 76 }} /><div className="skeleton" style={{ height: 440 }} /></div>

/* ---------------- My week ---------------- */
const asOption = (t: Task) => ({ value: t.id, label: t.title, hint: `${t.key} · ${t.projectName}`, icon: <Dot color={t.projectColor} /> })
const blank = (t: Task): WeekRow => ({ taskId: t.id, title: t.title, projectName: t.projectName, projectColor: t.projectColor, perDay: [0, 0, 0, 0, 0, 0, 0], total: 0, entries: [] })
/** By project, then task, so a row keeps its place when its hours change. */
const byName = (a: WeekRow, b: WeekRow) => Number(!a.taskId) - Number(!b.taskId) || a.projectName.localeCompare(b.projectName) || a.title.localeCompare(b.title) || (a.taskId ?? '').localeCompare(b.taskId ?? '')

function MyTimesheet({ week, weekStart, timer, setTimer, setWeek, reload }: {
  week: MyWeek; weekStart: string; timer: Timer | null; setTimer: (t: Timer) => void; setWeek: React.Dispatch<React.SetStateAction<MyWeek | null>>; reload: () => void
}) {
  const { me } = useAuth()
  const confirm = useConfirm()
  const toast = useToast()
  const { on: ai } = useAi()
  const { run } = useAction()
  const { send, busy: sending } = useSendTimesheet()
  const { perDay: target } = useDailyTarget()
  // Your own open tasks and a hundred others; typing in the box asks for the rest.
  const { data: own } = useData<Task[]>('/tasks?mine=true&open=true')
  const { data: others } = useData<Task[]>('/tasks?open=true&take=100')
  const [found, setFound] = useState<Task[]>([])
  const tasks = useMemo(() => own && [...new Map([...own, ...(others ?? []), ...found].map(t => [t.id, t])).values()], [own, others, found])
  const findTasks = useCallback(async (q: string) => { const list = await get<Task[]>(`/tasks?open=true&take=30&q=${encodeURIComponent(q)}`); setFound(old => [...old, ...list]); return list.map(asOption) }, [])
  const [extra, setExtra] = useState<WeekRow[]>([])
  const [saving, setSaving] = useState(false)
  const line = useRef(Promise.resolve()), left = useRef(0)
  const ready = week.weekStart === weekStart // until the new week arrives, the old one is shown but can't be typed in
  const thisWeek = weekStart === weekStartOf(todayIso())

  const rows = useMemo(() => {
    const started = thisWeek && !week.locked ? (tasks ?? []).filter(t => t.assigneeMemberId === me?.memberId && t.status === 'InProgress').slice(0, 5).map(blank) : []
    const have = new Set(week.rows.map(r => r.taskId)), all = [...week.rows]
    for (const r of [...extra, ...started]) if (!have.has(r.taskId)) { have.add(r.taskId); all.push(r) }
    return all.sort(byName)
  }, [week, extra, tasks, thisWeek, me])

  const choices = useMemo(() => {
    const used = new Set(rows.map(r => r.taskId)), mine = (t: Task) => Number(t.assigneeMemberId !== me?.memberId)
    return [...(tasks ?? [])].filter(t => !used.has(t.id)).sort((a, b) => mine(a) - mine(b) || a.title.localeCompare(b.title))
      .map(asOption)
      .concat(used.has(null) ? [] : [{ value: 'none', label: 'Other work', hint: 'Not for a task', icon: <Dot color="#D8D8D3" /> }])
  }, [rows, tasks, me])

  const add = (id: string) => {
    const t = tasks?.find(x => x.id === id)
    setExtra(x => [...x, t ? blank(t) : { taskId: null, title: 'Other work', projectName: 'No project', projectColor: '#E6E6E2', perDay: [0, 0, 0, 0, 0, 0, 0], total: 0, entries: [] }])
    setTimeout(() => document.querySelector<HTMLInputElement>(`[data-row="${t?.id ?? 'none'}"] input:not(:disabled)`)?.focus(), 60)
  }
  const copyLast = () => run(async () => {
    const last = await get<MyWeek>(`/time/week?weekStart=${addDays(weekStart, -7)}`)
    const fresh = last.rows.filter(r => r.taskId && !rows.some(x => x.taskId === r.taskId)).map(r => ({ ...r, perDay: [0, 0, 0, 0, 0, 0, 0], total: 0, entries: [] }))
    setExtra(x => [...x, ...fresh]); toast(fresh.length ? `${fresh.length} task${fresh.length === 1 ? '' : 's'} added from last week.` : 'Nothing more to add from last week.')
  })

  /** Makes one day of one task come to the hours typed. More: the difference is added. Less: typed entries go first, and their notes are kept. */
  const write = async (taskId: string | null, i: number, value: number) => {
    const date = addDays(weekStart, i), mins = (x: number) => Math.round(x * 60)
    const entries = ((await get<MyWeek>(`/time/week?weekStart=${weekStart}`)).rows.find(r => r.taskId === taskId)?.entries ?? []).filter(e => e.day === i)
    let over = entries.reduce((n, e) => n + mins(e.hours), 0) - mins(value)
    if (over === 0) return
    if (over < 0) { await post('/time', { taskId, date, hours: -over / 60 }); return }
    const rank = (e: { source: string; note: string }) => (e.source === 'Timer' ? 2 : e.note ? 1 : 0)
    const drop: string[] = []; let keep: { hours: number; note: string; projectId: string | null } | null = null, timed = false
    for (const e of entries.sort((a, b) => rank(a) - rank(b))) {
      if (over <= 0) break
      drop.push(e.id); timed ||= e.source === 'Timer'
      if (mins(e.hours) > over) keep = { hours: (mins(e.hours) - over) / 60, note: e.note, projectId: e.projectId }
      over -= mins(e.hours)
    }
    if (timed && !await confirm({ title: 'Replace time from the timer?', body: `Part of ${fmtDay(date)} was measured with the timer. It will be replaced by the hours you typed.`, confirm: 'Replace' })) return
    if (keep) await post('/time', { taskId, date, ...keep }) // added before anything is removed, so a lost connection never loses hours
    for (const id of drop) await del(`/time/${id}`)
  }
  const setCell = (row: WeekRow, i: number, value: number) => {
    const day = week.dayTotals[i] - row.perDay[i] + value
    if (day > 24) { toast('A day has only 24 hours.', true); return }
    setWeek(w => {
      if (!w) return w
      const swap = (list: number[], x: number) => list.map((v, j) => (j === i ? x : v)), diff = value - row.perDay[i]
      const next = { ...row, perDay: swap(row.perDay, value), total: row.total + diff }
      return { ...w, rows: w.rows.some(r => r.taskId === row.taskId) ? w.rows.map(r => (r.taskId === row.taskId ? next : r)) : [...w.rows, next], dayTotals: swap(w.dayTotals, day), total: w.total + diff }
    })
    setExtra(x => (x.some(r => r.taskId === row.taskId) ? x : [...x, { ...row, perDay: [0, 0, 0, 0, 0, 0, 0], total: 0, entries: [] }])) // an emptied row stays until you leave
    left.current++; setSaving(true)
    line.current = line.current.then(() => write(row.taskId, i, value)).catch(e => toast(e instanceof ApiError ? e.message : "Those hours weren't saved. Please try again.", true))
      .then(() => { if (--left.current === 0) { setSaving(false); reload() } })
  }

  const status = week.timesheetStatus, pct = week.expected ? Math.round((week.total / week.expected) * 100) : 0
  const canSend = ready && (status === 'Draft' || status === 'Returned')
  return <>
    <section className={`tm-status ${status === 'Draft' && thisWeek ? 'plain' : SHEET_TONE[status]}`} aria-label="Timesheet status">
      <span className="tile-icon"><Icon size={16} name={week.locked ? 'lock' : status === 'Returned' ? 'edit' : 'calendar'} /></span>
      <span className="tm-status-text"><b>{status === 'Draft' && thisWeek ? 'This week is still open' : SHEET_LABEL[status]}</b>
        <span>{status === 'Submitted' ? 'This week is locked while it is reviewed.' : status === 'Approved' ? 'This week is closed. Nothing more to do.' : status === 'Returned' ? <>{week.reviewNote ? <>“{week.reviewNote}” </> : ''}Fix the hours and send it again.</> : week.total > 0 ? 'When your hours are right, send the week to your manager.' : thisWeek ? 'Type your hours as you go. Send them when the week is done.' : 'Type your hours below, then send the week to your manager.'}</span></span>
      {canSend && <button className="btn" disabled={sending || saving || week.total === 0} onClick={() => send(weekStart, week.total, week.expected)}>Send for approval</button>}
    </section>
    <section className="panel white tm-sheet-panel" aria-label="Timesheet">
      <div className="tm-sheet-head"><h2>Timesheet</h2>{week.total > 0 && <span className="tm-goal"><Bar value={pct} grey label="Hours logged of weekly target" /><span className="small">{pct}%</span></span>}
        <span className="small muted tm-saved" role="status">{saving ? 'Saving' : ''}</span></div>
      <WeekGrid week={week} rows={rows} weekStart={weekStart} target={target} onSet={ready && !week.locked ? setCell : undefined}
        side={thisWeek && !week.locked ? r => r.taskId && (timer?.taskId === r.taskId ? <span className="timer-live tm-on" title="Timer running"><span className="pulse" /></span>
          : <button type="button" className="round-btn tm-play" aria-label={`Start timer on ${r.title}`} title="Start timer" onClick={() => run(async () => { setTimer(await post<Timer>('/timer/start', { taskId: r.taskId })); reload() }, 'Timer started.')}><Icon name="play" size={14} /></button>) : undefined}
        empty={week.locked ? 'No hours were logged this week.' : 'No rows yet. Add a task below, then type your hours.'} />
      {!week.locked && <div className="tm-add"><Select label="Add a task to the timesheet" value="" placeholder="Add a task" options={choices} find={findTasks} onChange={add} search small disabled={!ready} />
        <button type="button" className="btn ghost small" disabled={!ready} onClick={copyLast}>Add last week's tasks</button>
        {ai && <Link to={`/assistant?do=hours${thisWeek ? '' : `&week=${weekStart}`}`} className="btn ghost small"><Icon name="spark" size={15} />Fill missing hours</Link>}
        <span className="small muted tm-tip">You can type 2, 1.5 or 1:30.</span></div>}
    </section>
    {week.byProject.length > 0 && <Section title="By project" action={<span className="small muted">{h(week.timerHours)} from the timer, {h(week.total - week.timerHours)} typed in</span>}><Split parts={week.byProject} /></Section>}
    <p className="small muted tm-p tm-privacy"><Icon name="shield" size={14} />Only the time you type or measure with the timer is counted. Your screen, keystrokes and apps are never recorded.</p>
  </>
}

/* ---------------- The week, task by day ---------------- */
const clash = (d: string) => { const t = todayIso(); return d === t ? 'today' : d > t ? 'ahead' : '' }

/** The timesheet. With onSet every past day can be typed in; without it the hours are only shown. On phones one day shows at a time. */
export function WeekGrid({ week, rows = week.rows, weekStart = week.weekStart, target, onSet, side, empty = 'No hours were logged this week.' }: {
  week: MyWeek; rows?: WeekRow[]; weekStart?: string; target?: number[]; onSet?: (row: WeekRow, day: number, hours: number) => void; side?: (row: WeekRow) => ReactNode; empty?: string
}) {
  const phone = usePhone()
  const dates = Array.from({ length: 7 }, (_, i) => addDays(weekStart, i))
  const [day, setDay] = useState(() => Math.max(0, dates.indexOf(todayIso())))
  const box = useRef<HTMLDivElement>(null)
  const jump = (r: number, c: number) => { const next = box.current?.querySelector<HTMLInputElement>(`[data-at="${r}-${c}"]`); if (next) next.focus(); return !!next }
  const twice = useMemo(() => repeats(rows.map(r => ({ title: r.title, projectId: r.projectName }))), [rows])
  const name = (r: WeekRow) => <span className="tm-name">{r.taskId ? <Link to={`/tasks/${r.taskId}`}><b title={r.title}><TaskName t={r} twice={twice} /></b></Link> : <b>{r.title}</b>}<small><i className="dot-sq" style={{ background: r.projectColor }} /><span>{r.projectName}</span></small></span>
  const cell = (r: WeekRow, ri: number, i: number) => onSet && clash(dates[i]) !== 'ahead'
    ? <Cell value={r.perDay[i]} label={`${r.title}, ${fmtDay(dates[i])}`} at={`${ri}-${i}`} onSet={v => onSet(r, i, v)} onMove={by => jump(ri + by, i)} />
    : <span className={'tm-fixed' + (r.perDay[i] ? '' : ' none')}>{r.perDay[i] ? num(r.perDay[i]) : '–'}</span>
  const key = (r: WeekRow) => r.taskId ?? 'none'

  if (phone) return (
    <div ref={box} className="tm-day">
      <div className="tm-day-pick" role="radiogroup" aria-label="Day">{dates.map((d, i) => <button key={d} type="button" role="radio" aria-checked={i === day} className={clash(d)} aria-label={`${fmtDay(d)}, ${h(week.dayTotals[i])}`} onClick={() => setDay(i)}>
        <small>{shortDay(d)}</small><b>{parseDate(d).getDate()}</b><span>{week.dayTotals[i] ? num(week.dayTotals[i]) : '–'}</span></button>)}</div>
      <div className="tm-day-rows">{rows.length === 0 && <p className="muted tm-p">{empty}</p>}
        {rows.map((r, ri) => <div key={key(r)} data-row={key(r)} className="tm-day-row">{name(r)}{side?.(r)}{cell(r, ri, day)}</div>)}</div>
      <div className="tm-day-total"><span>{fmtDay(dates[day])}</span><b>{h(week.dayTotals[day])}{target && target[day] > 0 && <small> of {h(target[day])}</small>}</b></div>
      {clash(dates[day]) === 'ahead' && onSet && <p className="small muted tm-p">You can fill this day in when it comes.</p>}
    </div>
  )
  return (
    <div ref={box} className="tm-grid-wrap">
      <table className="tm-grid">
        <thead><tr><th scope="col">Task</th>{dates.map((d, i) => <th key={d} scope="col" className={`${clash(d)}${target && !target[i] ? ' off' : ''}`}><small>{shortDay(d)}</small><b>{parseDate(d).getDate()}</b></th>)}<th scope="col" className="tot">Total</th></tr></thead>
        <tbody>
          {rows.length === 0 && <tr><td colSpan={9} className="tm-none">{empty}</td></tr>}
          {rows.map((r, ri) => <tr key={key(r)} data-row={key(r)}><th scope="row"><span className="tm-task-cell">{name(r)}{side?.(r)}</span></th>
            {r.perDay.map((_, i) => <td key={i} className={clash(dates[i])}>{cell(r, ri, i)}</td>)}<td className="tot">{r.total ? h(r.total) : '–'}</td></tr>)}
        </tbody>
        <tfoot><tr><th scope="row">Day total</th>{week.dayTotals.map((x, i) => <td key={i} className={clash(dates[i])}><b>{x ? num(x) : '–'}</b>{target && <small>{target[i] ? `of ${num(target[i])}` : 'off'}</small>}</td>)}
          <td className="tot"><b>{h(week.total)}</b><small>of {num(week.expected)}</small></td></tr></tfoot>
      </table>
    </div>
  )
}

function Cell({ value, label, at, onSet, onMove }: { value: number; label: string; at: string; onSet: (v: number) => void; onMove: (by: number) => boolean }) {
  const [text, setText] = useState<string | null>(null)
  const undo = useRef(false)
  const toast = useToast()
  const bad = text !== null && readHours(text) === null
  const done = () => {
    const typed = text, back = undo.current; setText(null); undo.current = false
    if (typed === null || back) return
    const v = readHours(typed)
    if (v === null || v > 16) { toast(v === null ? 'Type hours like 2, 1.5 or 1:30.' : 'Up to 16 hours a day on one task.', true); return }
    if (Math.round(v * 60) !== Math.round(value * 60)) onSet(Math.round(v * 6000) / 6000)
  }
  return <input className="tm-cell" data-at={at} aria-label={label} aria-invalid={bad || undefined} inputMode="decimal" autoComplete="off" maxLength={8} placeholder="0"
    value={text ?? (value ? num(value) : '')} onFocus={e => e.target.select()} onChange={e => setText(e.target.value)} onBlur={done}
    onKeyDown={e => {
      if (e.key === 'Escape') { undo.current = true; e.currentTarget.blur() }
      if (e.key === 'Enter') { e.preventDefault(); if (!onMove(1)) e.currentTarget.blur() }
      if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); onMove(e.key === 'ArrowDown' ? 1 : -1) }
    }} />
}

/* ---------------- Team ---------------- */
function TeamHours({ team, weekStart }: { team: TeamWeek; weekStart: string }) {
  const { byId } = useDirectory()
  const { params, setParams } = useWeekParam()
  const phone = usePhone()
  const person = params.get('person')
  const show = (id: string | null) => setParams(p => { const n = new URLSearchParams(p); if (id) n.set('person', id); else n.delete('person'); return n }, { replace: !id })
  const { rows } = team, open = weekStart >= weekStartOf(todayIso()) // nobody is behind while the week still runs
  const [q, setQ] = useState('')
  const [some, more] = useShown(useMemo(() => matches(rows, q, r => byId(r.memberId)?.name ?? ''), [rows, q, byId]), 50, q, 'people')
  const { remind, busy } = useRemind(), due = rows.filter(r => r.canRemind).map(r => r.memberId)
  const pill = (r: TeamRow) => r.timesheetStatus === 'Submitted' ? <Link to={`/time?tab=approve&sheet=${r.timesheetId}`} className="pill lavender tm-pill-link">Waiting for approval<Icon name="right" size={13} /></Link> : <Pill tone={r.timesheetStatus === 'Draft' && open ? 'sand' : SHEET_TONE[r.timesheetStatus]}>{SHEET_LABEL[r.timesheetStatus]}</Pill>
  const who = (r: TeamRow) => { const m = byId(r.memberId); return <button type="button" className="tm-open" onClick={() => show(r.memberId)}><Avatar name={m?.name} color={m?.avatarColor} size={32} /><span>{m?.name}</span></button> }
  const total = (r: TeamRow) => <span className="tm-goal"><Bar value={r.expected ? (r.total / r.expected) * 100 : 0} grey label={`Hours of ${byId(r.memberId)?.name ?? 'this person'}`} /><span className="small">{h(r.total)} of {h(r.expected)}</span></span>
  return <>
    <section className="panel white" aria-label="Team hours">
      <div className="spread"><h2>Team hours</h2><span className="chips">
        {team.overtime > 0 && <Pill tone="coral">{team.overtime} over the limit</Pill>}{team.toReview > 0 && <Link to="/time?tab=approve" className="pill lavender tm-pill-link">{team.toReview} to approve<Icon name="right" size={13} /></Link>}<Pill tone={!team.missing ? 'mint' : open ? 'sand' : 'yellow'}>{team.missing ? `${team.missing} not sent` : 'All sent'}</Pill>
        {due.length > 0 ? <button type="button" className="btn small" disabled={busy} onClick={() => remind(weekStart, due)}><Icon name="bell" size={15} />Send reminder</button>
          : rows.some(r => r.remindedToday && (r.timesheetStatus === 'Draft' || r.timesheetStatus === 'Returned')) && <span className="small muted">Reminded today</span>}</span></div>
      {rows.length > 9 && <SearchBox label="Find a person" placeholder="Find a person" value={q} onChange={setQ} />}
      {rows.length === 0 ? <Empty title="No one to show">Hours appear here for the people you can see under your privacy settings.</Empty>
        : some.length === 0 ? <p className="muted tm-p">No one matches “{q.trim()}”.</p>
        : phone ? <div className="tm-list">{some.map(r => <div key={r.memberId} className="tm-team-card"><span className="spread">{who(r)}{r.overtime && <Pill tone="coral">Overtime</Pill>}</span>{total(r)}<span>{pill(r)}</span></div>)}</div>
          : <div className="tm-grid-wrap"><table className="tm-grid team"><thead><tr><th scope="col">Person</th>{Array.from({ length: 7 }, (_, i) => { const d = addDays(weekStart, i); return <th key={d} scope="col" className={clash(d)}><small>{shortDay(d)}</small><b>{parseDate(d).getDate()}</b></th> })}<th scope="col" className="wide">Week</th><th scope="col" className="state">Timesheet</th></tr></thead>
            <tbody>{some.map(r => <tr key={r.memberId}><th scope="row">{who(r)}</th>{r.perDay.map((x, i) => <td key={i} className={clash(addDays(weekStart, i))}><span className={'tm-fixed' + (x ? '' : ' none')}>{x ? num(x) : '–'}</span></td>)}
              <td className={'wide' + (r.overtime ? ' over' : '')}>{total(r)}</td><td className="state">{pill(r)}</td></tr>)}</tbody></table></div>}
      {more}
    </section>
    {person && <PersonWeek memberId={person} weekStart={weekStart} onClose={() => show(null)} />}
  </>
}

function PersonWeek({ memberId, weekStart, onClose }: { memberId: string; weekStart: string; onClose: () => void }) {
  const { byId } = useDirectory()
  const { data: week, error, reload } = useData<MyWeek>(`/time/week?weekStart=${weekStart}&memberId=${memberId}`)
  const m = byId(memberId)
  return <Modal title={`${m?.name ?? 'Hours'}, ${weekLabel(weekStart)}`} size="wide" onClose={onClose} footer={<Link to={`/tasks?assignee=${memberId}`} className="btn ghost">Open their tasks</Link>}>
    <div className="tm-modal-week">{week ? <><WeekFacts week={week} /><WeekGrid week={week} /></> : error ? <ErrorState error={error} retry={reload} /> : <div className="skeleton" aria-busy="true" style={{ height: 300 }} />}</div>
  </Modal>
}

const WeekFacts = ({ week }: { week: MyWeek }) => <div className="chips"><Pill tone={week.expected && week.total > week.expected * 1.125 ? 'coral' : 'lavender'}>{h(week.total)} of {h(week.expected)}</Pill>
  {week.daysAway > 0 && <Pill tone="pink">{days(week.daysAway)} off</Pill>}<Pill>{h(week.timerHours)} timer, {h(week.total - week.timerHours)} typed</Pill></div>

/* ---------------- To approve ---------------- */
function Review({ queue, reload }: { queue: Waiting[]; reload: () => void }) {
  const { byId } = useDirectory()
  const { params, setParams } = useWeekParam()
  const { run, busy } = useAction()
  const [note, setNote] = useState('')
  const asked = params.get('sheet'), gone = asked && !queue.some(q => q.id === asked)
  const open = queue.find(q => q.id === asked) ?? queue[0]
  const { data: week, error } = useData<MyWeek>(open ? `/time/week?weekStart=${open.weekStart}&memberId=${open.memberId}` : null, [open?.id])
  const [q, setQ] = useState('')
  const [some, more] = useShown(matches(queue, q, w => byId(w.memberId)?.name ?? ''), 50, q, 'timesheets')
  const pick = (id: string | null) => { setNote(''); setParams(p => { const n = new URLSearchParams(p); if (id) n.set('sheet', id); else n.delete('sheet'); return n }, { replace: true }) }
  const name = byId(open?.memberId)?.name ?? ''
  const decide = (what: 'approve' | 'return') => run(async () => { await post(`/timesheets/${open.id}/${what}`, { note }); pick(null); reload() }, what === 'approve' ? `Approved. ${name} will be told.` : 'Sent back with your note.')

  if (!queue.length) return <Empty title="You're all caught up" action={<Link to="/time?tab=team" className="btn">See team hours</Link>}>When someone who reports to you sends a timesheet, it shows up here.</Empty>
  return <>
    {gone && <p className="tm-note" role="status">That timesheet has already been checked. Here is the next one.</p>}
    <div className="tm-review">
      <section className="panel" aria-label="Waiting"><h2>Waiting</h2>{queue.length > 9 && <SearchBox label="Find a person" placeholder="Find a person" value={q} onChange={setQ} />}<div className="tm-queue">
        {some.length === 0 && <p className="small muted tm-p">No one matches “{q.trim()}”.</p>}{some.map(q => { const m = byId(q.memberId); return <button key={q.id} type="button" className={'convo' + (open.id === q.id ? ' on' : '')} aria-pressed={open.id === q.id} onClick={() => pick(q.id)}>
          <Avatar name={m?.name} color={m?.avatarColor} size={36} /><span className="tm-name"><b>{m?.name}</b><small>{weekLabel(q.weekStart)}</small></span><b className="num">{h(q.hours)}</b></button> })}{more}</div></section>
      <section className="panel white" aria-label="Timesheet to check">
        <div className="spread"><h2>{name}</h2><span className="muted">{weekLabel(open.weekStart)}</span></div>
        <div className="tm-review-week">{week && week.weekStart === open.weekStart ? <><WeekFacts week={week} /><WeekGrid key={open.id} week={week} /></> : error ? <ErrorState error={error} /> : <div className="skeleton" aria-busy="true" style={{ height: 260 }} />}</div>
        <Field label="Note" hint="Needed when you send it back.">{id => <textarea id={id} className="textarea short" value={note} onChange={e => setNote(e.target.value)} maxLength={300} placeholder="e.g. Please split Tuesday across the two tasks" />}</Field>
        <div className="chips"><button className="btn" disabled={busy} onClick={() => decide('approve')}><Icon name="check" />Approve</button>
          <button className="btn ghost" disabled={busy || !note.trim()} onClick={() => decide('return')}>Send back</button></div>
      </section>
    </div>
  </>
}

/* ---------------- Export ---------------- */
function ExportModal({ weekStart, onClose }: { weekStart: string; onClose: () => void }) {
  const t = todayIso(), first = t.slice(0, 8) + '01', x = parseDate(first), now = weekStartOf(t)
  const presets = ([...(weekStart === now ? [] : [['Week shown', weekStart, addDays(weekStart, 6)]]), ['This week', now, t], ['This month', first, t], ['Last month', iso(new Date(x.getFullYear(), x.getMonth() - 1, 1)), addDays(first, -1)]]) as [string, string, string][]
  const [[from, to], setRange] = useState([presets[0][1], presets[0][2]])
  const { run, busy } = useAction()
  return (
    <Modal title="Export hours" onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button>
      <button className="btn" disabled={busy || !from || !to || to < from} onClick={() => run(async () => { await download(`/time/export.csv?from=${from}&to=${to}`, 'hours.csv'); onClose() }, 'Hours downloaded.')}><Icon name="download" size={16} />Download CSV</button></>}>
      <div className="chips">{presets.map(([n, a, b]) => <button key={n} type="button" className={'chip' + (a === from && b === to ? ' on' : '')} aria-pressed={a === from && b === to} onClick={() => setRange([a, b])}>{n}</button>)}</div>
      <div className="form-grid two">
        <Field label="From">{id => <DatePicker id={id} value={from} required max={t} onChange={a => setRange([a, a > to ? a : to])} />}</Field>
        <Field label="To">{id => <DatePicker id={id} value={to} required min={from} from={from} onChange={b => setRange([from, b])} />}</Field>
      </div>
      <p className="muted tm-p">{fmtDate(from)} to {fmtDate(to)}. The file opens in Excel or Google Sheets and has only the people whose hours you're allowed to see.</p>
    </Modal>
  )
}
