import { useMemo, useState, type CSSProperties } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { post } from '../api'
import { daysBetween } from '../calendar/data'
import { addDays, changed, dueLabel, fmtDate, fmtRange, todayIso, useAction, useData, useDirectory, useAuth } from '../lib'
import { PhasesModal, TemplateModal } from '../project-setup'
import { Page } from '../Shell'
import type { Phase, Phases, Project, Task } from '../types'
import { Avatar, Empty, ErrorState, Icon, Pill } from '../ui'
import { closed, PriorityMark, StatusDot, statusName } from '../work'
import { mayManage, ProjectMissing, ProjectStrip, useWorkHeader, Views } from './Tasks'

const late = (p: Phase) => (p.daysLate === 1 ? '1 day late' : `${p.daysLate} days late`)
/** In time today, started or overdue, and not finished. */
const isNow = (p: Phase, today: string) => !p.finished && (!p.startDate ? !!p.endDate && p.endDate < today : p.startDate <= today)
const words = (l: string[]) => (l.length < 2 ? l.join('') : `${l.slice(0, -1).join(', ')} and ${l.at(-1)}`)

/** A project over time: its phases, how far each one is, and what is in it. */
export default function Plan() {
  const { me } = useAuth()
  const { data: projects } = useData<Project[]>('/projects')
  const { id, project, missing, header } = useWorkHeader('plan', projects, null)
  const { data, setData, error, reload } = useData<Phases>(id ? `/projects/${id}/phases` : null)
  const [params, setParams] = useSearchParams()
  const [open, setOpen] = useState<'phases' | 'template' | null>(null)
  const { run, busy } = useAction()
  const today = todayIso(), manage = !!project && mayManage(project, me)
  const list = data?.phases ?? []
  const at = list.find(p => p.id === params.get('phase')) ?? list.find(p => isNow(p, today)) ?? list.find(p => !p.finished) ?? list[0]
  const pick = (p: Phase) => setParams(o => { const n = new URLSearchParams(o); n.set('phase', p.id); return n }, { replace: true })
  const convert = () => run(async () => { setData(await post<Phases>(`/projects/${id}/phases/from-task/${data!.plan!.taskId}`)); changed() }, 'The dates are phases now. The checklist stays as it was.')
  const now = list.filter(p => isNow(p, today)), behind = list.filter(p => p.daysLate > 0)

  if (missing || !id) return <Page {...header}><ProjectMissing /></Page>
  return (
    <Page {...header}>
      <ProjectStrip project={project} />
      <div className="work-bar plan-bar"><Views at="plan" />{manage && list.length > 0 && <div className="plan-acts">
        <button type="button" className="btn small ghost hide-phone" onClick={() => setOpen('template')}>Save as a template</button>
        <button type="button" className="btn small" onClick={() => setOpen('phases')}><Icon name="edit" size={15} />Edit phases</button></div>}</div>
      {!data ? (error ? <ErrorState error={error} retry={reload} /> : <div className="skeleton plan-wait" aria-busy="true" aria-label="Loading" />) : !list.length ? (
        <Empty title="No phases yet" action={manage && <div className="chips">
          {data.plan && <button type="button" className="btn" disabled={busy} onClick={convert}>Use the {data.plan.steps} dates from “{data.plan.title}”</button>}
          <button type="button" className={'btn' + (data.plan ? ' ghost' : '')} onClick={() => setOpen('phases')}><Icon name="plus" />Add phases</button></div>}>
          {manage ? 'Split the project into parts with their own dates, such as Design, Development and Testing. You then see at a glance what is on time.' : 'The project lead can split it into parts with their own dates.'}</Empty>
      ) : <>
        <section className="plan" aria-label="Phases">
          <div className="plan-say"><h2>{now.length ? `Now in ${words(now.map(p => p.name))}` : list.every(p => p.finished) ? 'All phases are finished' : `Next: ${(list.find(p => !p.finished) ?? list[0]).name}`}</h2>
            <p>{project ? `${project.doneTasks} of ${project.doneTasks + project.openTasks} tasks done.` : '\u00a0'}{behind.length > 0 && <b> {words(behind.map(p => p.name))} {behind.length === 1 ? `is ${late(behind[0])}` : 'are late'}.</b>}</p></div>
          <Lines list={list} at={at} today={today} onPick={pick} />
        </section>
        {at && <PhaseTasks key={at.id} project={id} phase={at} />}
      </>}
      {open === 'phases' && project && data && <PhasesModal project={project} data={data} onClose={() => setOpen(null)} onSaved={setData} />}
      {open === 'template' && project && <TemplateModal project={project} onClose={() => setOpen(null)} />}
    </Page>
  )
}

/** One line a phase, on one shared scale. Filled is done; the thin line is today. */
function Lines({ list, at, today, onPick }: { list: Phase[]; at?: Phase; today: string; onPick: (p: Phase) => void }) {
  const dates = list.flatMap(p => [p.startDate ?? p.endDate, p.endDate ?? p.startDate]).filter((d): d is string => !!d)
  const from = dates.reduce((a, d) => (d < a ? d : a), dates[0] ?? today), to = dates.reduce((a, d) => (d > a ? d : a), dates[0] ?? today)
  const all = daysBetween(from, to) + 1, spot = (d: string) => (daysBetween(from, d) / all) * 100
  const marks = useMemo(() => { const step = Math.max(1, Math.ceil(all / 5)); return dates.length ? Array.from({ length: Math.ceil(all / step) }, (_, i) => addDays(from, i * step)).filter(d => all < 2 || daysBetween(d, to) >= step * .4) : [] }, [all, from, to, dates.length])
  const inside = dates.length > 0 && today >= from && today <= to, mark = inside ? spot(today) + 50 / all : 0
  return <div className="plan-lines" style={{ '--now': `${mark}%` } as CSSProperties}>
    <div className="plan-scale" aria-hidden="true"><span className="plan-track">{marks.filter(d => !inside || Math.abs(spot(d) + 2 - mark) > 9).map(d => <small key={d} className={inside && Math.abs(spot(d) + 6 - mark) < 20 ? 'near' : ''} style={{ left: `${spot(d)}%` }}>{fmtDate(d)}</small>)}{inside && <em style={{ left: `${mark}%` }}>Today</em>}</span></div>
    {list.map(p => {
      const a = p.startDate ?? p.endDate, b = p.endDate ?? p.startDate, done = p.finished ? 100 : p.total ? (p.done / p.total) * 100 : 0, state = p.finished ? 'done' : p.daysLate > 0 ? 'late' : ''
      return <button key={p.id} type="button" className={`plan-line ${state}${p.id === at?.id ? ' on' : ''}`} aria-pressed={p.id === at?.id} onClick={() => onPick(p)}>
        <span className="plan-name"><b title={p.name}>{p.name}</b><small>{p.daysLate > 0 ? `Was due ${fmtDate(p.endDate)}` : fmtRange(p.startDate, p.endDate)}</small></span>
        <span className="plan-track" aria-hidden="true">{a && b && <i style={{ left: `${spot(a)}%`, width: `${Math.max(1.5, ((daysBetween(a, b) + 1) / all) * 100)}%` }}><u style={{ width: `${done}%` }} /></i>}{inside && <s />}</span>
        <span className="plan-n">{p.total ? `${p.done} of ${p.total}` : p.finished ? 'Finished' : 'No tasks'}</span>
      </button>
    })}
  </div>
}

const SOME = 30
function PhaseTasks({ project, phase }: { project: string; phase: Phase }) {
  const { data } = useData<Task[]>(`/tasks?projectId=${project}&phase=${phase.id}&take=${SOME}`)
  const { byId } = useDirectory()
  const all = `/tasks?project=${project}&phase=${phase.id}`
  return <section className="plan-tasks" aria-label={`Tasks in ${phase.name}`}>
    <div className="spread"><h2>{phase.name} <small>{phase.total ? `${phase.total} task${phase.total === 1 ? '' : 's'}` : ''}</small></h2><Link to={all} className="text-btn">Open in the list</Link></div>
    {!data ? <div className="tl" aria-busy="true">{Array.from({ length: Math.min(Math.max(phase.total, 1), 6) }, (_, i) => <div key={i} className="plan-task"><i className="wait" style={{ width: `${34 + ((i * 17) % 30)}%` }} /></div>)}</div>
      : !data.length ? <p className="muted flat">No tasks in this phase yet. Set the phase on a task, or choose many tasks in the list and set it for all of them.</p>
        : <ul className="tl">{data.map(t => { const who = byId(t.assigneeMemberId), due = dueLabel(t); return <li key={t.id}><Link to={`/tasks/${t.id}`} className={'plan-task' + (closed(t) ? ' done' : '')}>
          <b title={t.title}>{t.title}</b>{!closed(t) && <PriorityMark p={t.priority} />}{!closed(t) && t.dueDate && <Pill tone={due.tone}>{due.text}</Pill>}<span className="plan-status"><StatusDot of={t.statusKey} />{statusName(t)}</span>
          {who ? <Avatar name={who.name} color={who.avatarColor} size={26} /> : <span className="no-one" title="No one yet"><Icon name="user" size={13} /></span>}</Link></li> })}</ul>}
    {data && phase.total > data.length && <Link to={all} className="text-btn">See all {phase.total}</Link>}
  </section>
}
