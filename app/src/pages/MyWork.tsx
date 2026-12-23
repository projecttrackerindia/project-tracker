import { useMemo, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { patch, post } from '../api'
import { MonthGrid, Popover } from '../controls'
import { days, h, num, SHEET_LABEL, SHEET_TONE, useDailyTarget, useSendTimesheet } from '../hours'
import { addDays, ago, can, dueLabel, firstName, fmtDay, parseDate, shortDay, todayIso, useAction, useAuth, useData, useToast } from '../lib'
import { useCreate } from '../popups'
import { Page } from '../Shell'
import type { MyWork as MyWorkData, Task, Timer } from '../types'
import { ErrorState, Icon, Section } from '../ui'
import { TimerCard } from '../timer'

const RANK = { High: 0, Normal: 1, Low: 2 }
const inOrder = (a: Task, b: Task) => (a.dueDate ?? '9').localeCompare(b.dueDate ?? '9') || RANK[a.priority] - RANK[b.priority] || a.title.localeCompare(b.title)

export default function MyWork() {
  const { me } = useAuth()
  const { data: d, error, reload } = useData<MyWorkData>('/my-work')
  const { data: open, setData: setOpen, reload: reloadTasks } = useData<Task[]>('/tasks?mine=true&open=true')
  const { data: timer, setData: setTimer } = useData<Timer | null>('/timer')
  const target = useDailyTarget()
  const create = useCreate()
  const toast = useToast()
  const { run } = useAction()
  const { send, busy: sending } = useSendTimesheet()
  // Ticked tasks stay where they are until you leave the page, so nothing slides under the pointer and a slip can be undone.
  const [done, setDone] = useState<Record<string, Task>>({})

  const groups = useMemo(() => {
    const today = d?.today ?? todayIso(), sunday = addDays(d?.weekStart ?? today, 6)
    const all = [...(open ?? []).filter(t => !done[t.id]), ...Object.values(done)].sort(inOrder)
    const by = (f: (due: string) => boolean) => all.filter(t => t.dueDate && f(t.dueDate))
    return [['Today', by(x => x <= today)], ['This week', by(x => x > today && x <= sunday)], ['Later', by(x => x > sunday && x > today)], ['No date', all.filter(t => !t.dueDate)]].filter(g => g[1].length) as [string, Task[]][]
  }, [open, done, d])

  const actions = <><button className="btn light" onClick={() => create.time()}><Icon name="clock" />Log time</button>
    {can(me, 'tasks.create') && <button className="btn on-dark-ghost" onClick={() => create.task({ assigneeMemberId: me?.memberId })}><Icon name="plus" />New task</button>}</>
  if (!d || !open) return <Page title={error ? 'My work' : undefined} actions={actions}>{error ? <ErrorState error={error} retry={reload} /> : <div className="tm-cols top" role="group" aria-busy="true" aria-label="Loading"><div className="skeleton" style={{ height: 460 }} /><div className="skeleton" style={{ height: 460 }} /></div>}</Page>

  const tick = (t: Task) => {
    const was = done[t.id]
    setDone(x => { const n = { ...x }; if (was) delete n[t.id]; else n[t.id] = t; return n })
    if (was) setOpen(l => (l?.some(x => x.id === t.id) ? l : [...(l ?? []), was]))
    run(async () => {
      try { await patch(`/tasks/${t.id}`, { status: was ? was.status : 'Done' }); reload() }
      catch (e) { setDone(x => { const n = { ...x }; if (was) n[t.id] = was; else delete n[t.id]; return n }); throw e }
    }, was ? 'Task is open again.' : 'Task done.')
  }
  const move = (t: Task, due: string) => run(async () => {
    const n = await patch<Task>(`/tasks/${t.id}`, due ? { dueDate: due } : { clearDueDate: true }); setOpen(l => l && l.map(x => (x.id === t.id ? n : x)))
  }, due ? `Due ${fmtDay(due)}.` : 'Due date removed.')
  const start = (t: Task) => run(async () => { setTimer(await post<Timer>('/timer/start', { taskId: t.id })); reloadTasks() }, 'Timer started.')

  const sheet = d.timesheet.status, left = Math.max(0, d.week.expected - d.week.logged)
  const count = open.filter(t => !done[t.id]).length, lateCount = open.filter(t => t.isLate && !done[t.id]).length
  return (
    <Page eyebrow={fmtDay(d.today)} title={`${d.greeting}, ${firstName(me?.name)}.`}
      subtitle={count ? `${count} open task${count === 1 ? '' : 's'}${lateCount ? `, ${lateCount} late` : ''}.` : 'Nothing is waiting for you right now.'} actions={actions}>
      <div className="tm-cols top">
        <div className="stack tm-side">
          <Section title="My tasks" action={<Link to="/tasks?mine=1" className="btn ghost small">Open as a list</Link>}>
            {groups.length === 0 && <div className="tm-calm"><span className="tile-icon mint"><Icon name="check" /></span><b>You're clear</b><span className="muted">When someone gives you a task, it shows up here. You can also add your own.</span>
              {can(me, 'tasks.create') && <button className="btn small" onClick={() => create.task({ assigneeMemberId: me?.memberId })}><Icon name="plus" size={16} />Add a task</button>}</div>}
            {groups.map(([name, list]) => <div key={name} className="tm-group"><h3>{name}<span>{list.length}</span></h3>
              <div className="tm-list">{list.map(t => <TaskLine key={t.id} t={t} done={!!done[t.id]} running={timer?.taskId === t.id} onTick={() => tick(t)} onDue={x => move(t, x)} onStart={() => start(t)} />)}</div></div>)}
          </Section>
          <Section title="Mentions and comments" action={<Link to="/notifications" className="btn ghost small">All notifications</Link>}>
            {d.forYou.length === 0 ? <p className="muted tm-p">No new mentions or comments.</p> : <div className="tm-list">{d.forYou.map(n => (
              <Link key={n.id} to={n.link || '/notifications'} className="tm-row two" onClick={() => { post(`/notifications/${n.id}/read`).then(() => dispatchEvent(new Event('pt:unread')), () => toast('Could not mark it as read.', true)) }}>
                <span className="tm-name"><b>{n.title}</b>{n.body && <small>{n.body}</small>}</span><span className="small muted">{ago(n.createdAt)}</span></Link>))}</div>}
          </Section>
        </div>
        <div className="stack tm-side">
          {timer && <TimerCard timer={timer} onStopped={() => { setTimer(null); reload() }} />}
          <section className="panel tm-hours" aria-label="My hours this week">
            <div className="spread"><h2>My week</h2><Link to="/time" className="btn ghost small">Timesheet</Link></div>
            <p className="tm-p"><b className="big-num">{h(d.week.logged)}</b> of {h(d.week.expected)}{d.week.daysAway ? `, with ${days(d.week.daysAway)} off` : ''}</p>
            <DayBars perDay={d.week.perDay} target={target.each} work={target.perDay} weekStart={d.weekStart} />
            <p className="small muted tm-p">{left > 0 ? `${h(left)} to go this week.` : 'Target reached.'} {d.doneThisWeek > 0 && `${d.doneThisWeek} task${d.doneThisWeek === 1 ? '' : 's'} done, ${d.onTimePercent}% on time.`}</p>
          </section>
          <section className={`tm-sheet ${SHEET_TONE[sheet]}`} aria-label="My timesheet">
            <span className="label">This week's timesheet</span><b className="tm-sheet-state">{SHEET_LABEL[sheet]}</b>
            {sheet === 'Returned' && d.timesheet.note && <blockquote>{d.timesheet.note}</blockquote>}
            <span className="small">{sheet === 'Approved' ? 'All done for this week.' : sheet === 'Submitted' ? 'Your hours are locked while they are checked.' : sheet === 'Returned' ? 'Fix the hours, then send it again.' : d.week.logged > 0 ? 'Send it when your hours are in.' : 'Log some hours first, then send it.'}</span>
            {(sheet === 'Draft' || sheet === 'Returned') && <span className="chips">
              {d.week.logged > 0 && <button className="btn small" disabled={sending} onClick={() => send(d.weekStart, d.week.logged, d.week.expected)}>Send for approval</button>}
              <Link to="/time" className="btn light small">{sheet === 'Returned' ? 'Fix hours' : 'Fill in hours'}</Link></span>}
          </section>
        </div>
      </div>
    </Page>
  )
}

function TaskLine({ t, done, running, onTick, onDue, onStart }: { t: Task; done: boolean; running: boolean; onTick: () => void; onDue: (d: string) => void; onStart: () => void }) {
  const btn = useRef<HTMLButtonElement>(null)
  const [open, setOpen] = useState(false)
  const due = done ? { text: 'Done', tone: 'mint' } : dueLabel(t)
  const pick = (d: string) => { setOpen(false); btn.current?.focus(); if (d !== (t.dueDate ?? '')) onDue(d) }
  const today = todayIso(), monday = addDays(today, ((8 - parseDate(today).getDay()) % 7) || 7)
  return (
    <div className={'tm-row tm-task' + (done ? ' done' : '')}>
      <button type="button" role="checkbox" aria-checked={done} aria-label={`Done: ${t.title}`} className="tm-tick" onClick={onTick}><span>{done && <Icon name="check" size={14} stroke={3} />}</span></button>
      <Link to={`/tasks/${t.id}`} className="tm-name"><b>{t.title}</b><small><i className="dot-sq" style={{ background: t.projectColor }} /><span>{t.projectName}{t.checklistTotal ? ` · ${t.checklistDone} of ${t.checklistTotal} steps` : ''}{t.priority === 'High' ? ' · High priority' : ''}</span></small></Link>
      <span className="tm-end">
        <button ref={btn} type="button" className={`pill ${due.tone} tm-due`} disabled={done} aria-haspopup="dialog" aria-expanded={open} aria-label={`${due.text}. Change the due date of ${t.title}`} onClick={() => setOpen(o => !o)}>{t.dueDate || done ? due.text : 'Add a date'}{!done && <Icon name="down" size={13} />}</button>
        <button type="button" className="round-btn tm-play" disabled={done || running} aria-label={running ? `Timer running on ${t.title}` : `Start timer on ${t.title}`} title={running ? 'Timer running' : 'Start timer'} onClick={onStart}>{running ? <span className="timer-live"><span className="pulse" /></span> : <Icon name="play" size={16} />}</button>
      </span>
      {open && <Popover anchor={btn} onClose={() => setOpen(false)} width={312} align="end" label="Change the due date">
        <MonthGrid value={t.dueDate ?? ''} min={t.startDate ?? undefined} onPick={pick} />
        <div className="mini-quick">{([['Today', today], ['Tomorrow', addDays(today, 1)], ['Next Monday', monday]] as const).filter(([, x]) => !t.startDate || x >= t.startDate).map(([n, x]) => <button key={n} type="button" className="chip small" onClick={() => pick(x)}>{n}</button>)}
          {t.dueDate && <button type="button" className="chip small" onClick={() => pick('')}>No date</button>}</div>
      </Popover>}
    </div>
  )
}

/** Hours per day against the daily target. */
function DayBars({ perDay, target, work, weekStart }: { perDay: number[]; target: number; work: number[]; weekStart: string }) {
  const max = Math.max(target * 1.2, ...perDay, 1), today = todayIso()
  return (
    <div className="tm-bars" role="img" aria-label={`Hours per day: ${perDay.map((x, i) => `${shortDay(addDays(weekStart, i))} ${h(x)}`).join(', ')}. Daily target ${h(target)}.`}>
      <div className="tm-plot">
        {target > 0 && <span className="tm-target" style={{ bottom: `${(target / max) * 100}%` }}><small>{h(target)} target</small></span>}
        {perDay.map((x, i) => <span key={i} className={'tm-bar' + (x === 0 ? ' none' : '') + (work[i] ? '' : ' off')}><i style={{ height: `${(x / max) * 100}%` }}>{x > 0 && <b>{num(x)}</b>}</i></span>)}
      </div>
      <div className="tm-bar-days">{perDay.map((_, i) => { const day = addDays(weekStart, i); return <span key={i} className={day === today ? 'on' : ''}>{shortDay(day)}</span> })}</div>
    </div>
  )
}
