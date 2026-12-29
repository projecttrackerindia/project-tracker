import { useMemo, useRef, useState, type ReactNode } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { post, put } from '../api'
import { MonthGrid, Popover, Segmented } from '../controls'
import { addDays, dueLabel, fmtDate, parseDate, todayIso, useAction, useAuth, useData, useDirectory } from '../lib'
import { Page } from '../Shell'
import { useSaveTask } from '../task-parts'
import type { Project, Task } from '../types'
import { Avatar, Empty, ErrorState, Icon, Pill } from '../ui'
import { PriorityMark, statuses, statusOf } from '../work'
import { mayManage } from './Tasks'

/** Something late that was here when the page was opened. `said` is the answer it got; it keeps its place until the page is left, so nothing moves under the pointer. */
interface Answer<T> { item: T; said: string }
const daysLate = (d: string) => Math.max(1, Math.round((parseDate(todayIso()).getTime() - parseDate(d).getTime()) / 86400000))
const byDue = <T extends { id: string }>(due: (x: T) => string | null) => (a: T, b: T) => (due(a) ?? '').localeCompare(due(b) ?? '') || a.id.localeCompare(b.id)

/** Everything late in one list, oldest first, each settled with one press. */
export default function Late() {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const [params, setParams] = useSearchParams()
  const { data: tasks, error, reload } = useData<Task[]>('/tasks?overdue=true&take=300')
  const { data: projects } = useData<Project[]>('/projects')
  const [doneTasks, setDoneTasks] = useState<Record<string, Answer<Task>>>({})
  const [doneProjects, setDoneProjects] = useState<Record<string, Answer<Project>>>({})
  const [wait, setWait] = useState<Record<string, boolean>>({})
  const { run } = useAction()
  const save = useSaveTask()
  const mine = params.get('who') === 'me'
  const waiting = statuses().find(s => s.group === 'Waiting'), cancelled = statuses().find(s => s.group === 'Cancelled')

  const rows = useMemo(() => [...(tasks ?? []).filter(t => t.canEdit && t.isLate && !doneTasks[t.id]), ...Object.values(doneTasks).map(a => a.item)].filter(t => !mine || t.assigneeMemberId === me?.memberId).sort(byDue<Task>(t => t.dueDate)), [tasks, doneTasks, mine, me])
  const lateProjects = useMemo(() => [...(projects ?? []).filter(p => p.health === 'Late' && mayManage(p, me) && !doneProjects[p.id]), ...Object.values(doneProjects).map(a => a.item)].filter(p => !mine || p.leadMemberId === me?.memberId).sort(byDue<Project>(p => p.endDate)), [projects, doneProjects, mine, me])

  const once = (id: string, fn: () => Promise<void>) => { setWait(w => ({ ...w, [id]: true })); void run(fn).finally(() => setWait(w => ({ ...w, [id]: false }))) }
  const answer = (t: Task, body: Record<string, unknown>, said: string) => once(t.id, async () => { await save(t.id, body); setDoneTasks(o => ({ ...o, [t.id]: { item: t, said } })) })
  const undo = (t: Task) => once(t.id, async () => { await save(t.id, { status: t.statusKey, dueDate: t.dueDate }); setDoneTasks(({ [t.id]: _, ...rest }) => rest); reload() })
  const saveProject = (p: Project, endDate: string | null) => put(`/projects/${p.id}`, { name: p.name, goal: p.goal, color: p.color, leadMemberId: p.leadMemberId, memberIds: p.memberIds, startDate: p.startDate, endDate, hoursBudget: p.hoursBudget, visibility: p.visibility, sameNameOk: true })
  const settle = (p: Project, how: () => Promise<unknown>, said: string) => once(p.id, async () => { await how(); setDoneProjects(o => ({ ...o, [p.id]: { item: p, said } })) })
  const undoProject = (p: Project) => once(p.id, async () => { if (doneProjects[p.id].said === 'Archived') await post(`/projects/${p.id}/archive?restore=true`); else await saveProject(p, p.endDate); setDoneProjects(({ [p.id]: _, ...rest }) => rest) })

  const all = rows.length + lateProjects.length, left = rows.filter(t => !doneTasks[t.id]).length + lateProjects.filter(p => !doneProjects[p.id]).length
  const ready = !!tasks && !!projects
  return (
    <Page back={{ to: '/', label: 'Home' }} title="Late work" subtitle={ready ? (left ? `${left} to settle, oldest first` : 'Nothing is late') : undefined}>
      <div className="late-bar"><Segmented label="Whose work" value={mine ? 'me' : 'all'} onChange={v => setParams(v === 'me' ? { who: 'me' } : {}, { replace: true })} options={[{ value: 'all', label: 'Everyone' }, { value: 'me', label: 'Mine' }]} />
        {ready && all > 0 && <span className={'late-count' + (left ? '' : ' all')} role="status">{left ? <><b>{all - left}</b> of {all} settled</> : <><Icon name="check" size={16} />All {all} settled</>}</span>}</div>
      {!ready ? (error ? <ErrorState error={error} retry={reload} /> : <div className="skeleton late-wait" aria-busy="true" aria-label="Loading" />)
        : !all ? <Empty title="Nothing is late" action={<Link to="/tasks" className="btn">All tasks</Link>}>{mine ? 'None of your tasks or projects are past their date.' : 'No task or project you can change is past its date.'}</Empty> : <>
          {rows.length > 0 && <section aria-label="Late tasks" className="late-group"><h2>Tasks <span>{rows.length}</span></h2><ul className="tl">{rows.map(t => { const who = byId(t.assigneeMemberId), a = doneTasks[t.id]; return (
            <Line key={t.id} name={t.title} to={`/tasks/${t.id}`} busy={!!wait[t.id]} said={a?.said} onUndo={() => undo(t)}
              small={<><i className="dot-sq" style={{ background: t.projectColor }} />{t.projectName} · {statusOf(t.statusKey).name}</>} mark={<PriorityMark p={t.priority} />}
              who={who ? <span title={who.name}><Avatar name={who.name} color={who.avatarColor} size={28} /></span> : <span className="no-one" title="No one yet"><Icon name="user" size={13} /></span>} late={dueLabel(t).text}>
              <button type="button" className="btn small" disabled={wait[t.id]} onClick={() => answer(t, { status: 'Done' }, `Moved to ${statusOf('Done').name}`)}><Icon name="check" size={15} />Done</button>
              <NewDate name={t.title} disabled={!!wait[t.id]} onPick={d => answer(t, { dueDate: d }, `Now due ${fmtDate(d)}`)} />
              {waiting && <button type="button" className="btn small ghost" title="Held up by someone else. It won't count as late." disabled={wait[t.id]} onClick={() => answer(t, { status: waiting.key }, `Moved to ${waiting.name}`)}>{waiting.name}</button>}
              {cancelled && <button type="button" className="btn small ghost" title="Not needed any more. It stays findable." disabled={wait[t.id]} onClick={() => answer(t, { status: cancelled.key }, `Moved to ${cancelled.name}`)}>Cancel it</button>}
            </Line>) })}</ul></section>}
          {lateProjects.length > 0 && <section aria-label="Late projects" className="late-group"><h2>Projects <span>{lateProjects.length}</span></h2><ul className="tl">{lateProjects.map(p => { const who = byId(p.leadMemberId), a = doneProjects[p.id], n = daysLate(p.endDate!); return (
            <Line key={p.id} name={p.name} to={`/tasks?project=${p.id}`} busy={!!wait[p.id]} said={a?.said} onUndo={() => undoProject(p)}
              small={<><i className="dot-sq" style={{ background: p.color }} />{p.openTasks + p.doneTasks ? `${p.openTasks} open, ${p.doneTasks} done` : 'No tasks'}</>}
              who={who ? <span title={who.name}><Avatar name={who.name} color={who.avatarColor} size={28} /></span> : <span className="no-one" title="No lead yet"><Icon name="user" size={13} /></span>} late={n === 1 ? '1 day late' : `${n} days late`}>
              <NewDate name={p.name} disabled={!!wait[p.id]} onPick={d => settle(p, () => saveProject(p, d), `Now finishes ${fmtDate(d)}`)} />
              <button type="button" className="btn small ghost" title="It leaves the lists. Tasks and hours are kept, and it can come back." disabled={wait[p.id]} onClick={() => settle(p, () => post(`/projects/${p.id}/archive`), 'Archived')}>Archive</button>
            </Line>) })}</ul></section>}
        </>}
    </Page>
  )
}

function Line({ name, to, small, mark, who, late, said, busy, onUndo, children }: { name: string; to: string; small: ReactNode; mark?: ReactNode; who: ReactNode; late: string; said?: string; busy: boolean; onUndo: () => void; children: ReactNode }) {
  return <li className={'late-row' + (said ? ' settled' : '')} aria-busy={busy || undefined}>
    <span className="late-name"><Link to={to} title={name}>{name}</Link><small>{small}</small></span>
    <span className="late-tags">{mark}<Pill tone={said ? 'sand' : 'coral'}>{late}</Pill>{who}</span>
    <span className="late-acts">{said ? <><b role="status"><Icon name="check" size={16} />{said}</b><button type="button" className="text-btn" disabled={busy} aria-label={`Undo for ${name}`} onClick={onUndo}>Undo</button></> : children}</span>
  </li>
}

function NewDate({ name, disabled, onPick }: { name: string; disabled: boolean; onPick: (d: string) => void }) {
  const btn = useRef<HTMLButtonElement>(null), [open, setOpen] = useState(false)
  const today = todayIso(), monday = addDays(today, ((8 - parseDate(today).getDay()) % 7) || 7)
  const pick = (d: string) => { setOpen(false); onPick(d) }
  return <><button ref={btn} type="button" className="btn small ghost" disabled={disabled} aria-haspopup="dialog" aria-expanded={open} aria-label={`New date for ${name}`} onClick={() => setOpen(o => !o)}>New date</button>
    {open && <Popover anchor={btn} onClose={() => setOpen(false)} width={312} align="end" label="Choose a new date"><MonthGrid value="" min={today} onPick={pick} autoFocus />
      <div className="mini-quick">{([['Today', today], ['Next Monday', monday], ['In two weeks', addDays(today, 14)]] as const).map(([n, d]) => <button key={n} type="button" className="chip small" onClick={() => pick(d)}>{n}</button>)}</div></Popover>}</>
}
