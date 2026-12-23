import { useMemo, useState } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { api, patch, post, put } from '../api'
import { useAi } from '../ai'
import { Page } from '../Shell'
import { dueLabel, hrs, isAdmin, isLead, STATUS_LABEL, useAction, useAuth, useData, useDirectory } from '../lib'
import type { Project, Task, TaskStatus } from '../types'
import { Avatar, Empty, ErrorState, Field, Icon, Loading, Modal, Pill } from '../ui'

const STATUSES: TaskStatus[] = ['ToDo', 'InProgress', 'InReview', 'Done']
const STATUS_TONE: Record<TaskStatus, string> = { ToDo: 'sand', InProgress: 'lavender', InReview: 'yellow', Done: 'mint' }

export function useTaskFilters() {
  const [params, setParams] = useSearchParams()
  const set = (k: string, v: string | null) => { const p = new URLSearchParams(params); if (v) p.set(k, v); else p.delete(k); setParams(p, { replace: true }) }
  const query = new URLSearchParams()
  if (params.get('project')) query.set('projectId', params.get('project')!)
  if (params.get('assignee')) query.set('assigneeId', params.get('assignee')!)
  if (params.get('mine')) query.set('mine', 'true')
  if (params.get('overdue')) query.set('overdue', 'true')
  if (params.get('dueThisWeek')) query.set('dueThisWeek', 'true')
  if (params.get('status')) query.set('status', params.get('status')!)
  return { params, set, query: query.toString() }
}

export function FilterBar({ projects, view }: { projects: Project[]; view: 'list' | 'board' }) {
  const { params, set } = useTaskFilters()
  const { byId } = useDirectory()
  const { me } = useAuth()
  const assignee = byId(params.get('assignee'))
  const keep = params.toString()
  return (
    <div className="spread">
      <div className="chips" style={{ alignItems: 'center' }}>
        <select className="select" style={{ width: 220, height: 40 }} aria-label="Project" value={params.get('project') ?? ''} onChange={e => set('project', e.target.value || null)}>
          <option value="">All projects</option>
          {projects.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}
        </select>
        <button className={'chip' + (params.get('mine') ? ' on' : '')} aria-pressed={!!params.get('mine')} onClick={() => set('mine', params.get('mine') ? null : '1')}>Only my tasks</button>
        <button className={'chip' + (params.get('overdue') ? ' on' : '')} aria-pressed={!!params.get('overdue')} onClick={() => set('overdue', params.get('overdue') ? null : '1')}>Late</button>
        <button className={'chip' + (params.get('dueThisWeek') ? ' on' : '')} aria-pressed={!!params.get('dueThisWeek')} onClick={() => set('dueThisWeek', params.get('dueThisWeek') ? null : '1')}>Due this week</button>
        {view === 'list' && STATUSES.map(s => <button key={s} className={'chip' + (params.get('status') === s ? ' on' : '')} onClick={() => set('status', params.get('status') === s ? null : s)}>{STATUS_LABEL[s]}</button>)}
        {assignee && <button className="chip on" onClick={() => set('assignee', null)}>{assignee.name} ✕</button>}
      </div>
      <div className="chips">
        <Link to={`/tasks?${keep}`} className={'chip' + (view === 'list' ? ' on' : '')} style={{ textDecoration: 'none' }}><Icon name="list" size={14} /> List</Link>
        <Link to={`/board?${keep}`} className={'chip' + (view === 'board' ? ' on' : '')} style={{ textDecoration: 'none' }}><Icon name="board" size={14} /> Board</Link>
        {isLead(me) && params.get('project') && <ImportButton projectId={params.get('project')!} />}
      </div>
    </div>
  )
}

function ImportButton({ projectId }: { projectId: string }) {
  const [open, setOpen] = useState(false)
  const [csv, setCsv] = useState('')
  const [result, setResult] = useState<{ added: number; errors: string[] } | null>(null)
  const { run, busy } = useAction()
  return <>
    <button className="chip" onClick={() => { setOpen(true); setResult(null) }}><Icon name="upload" size={14} /> Import</button>
    {open && <Modal title="Import tasks from a spreadsheet" onClose={() => setOpen(false)}
      footer={<><button className="btn ghost" onClick={() => setOpen(false)}>Close</button>
        <button className="btn" disabled={busy || !csv} onClick={() => run(async () => setResult(await api<{ added: number; errors: string[] }>(`/projects/${projectId}/import`, { method: 'POST', json: { csv } })))}>Import</button></>}>
      <p className="muted" style={{ margin: 0 }}>In Excel or Google Sheets, use these columns: <b>Title, Assignee email, Due date, Estimate hours, Priority</b>. Then choose File → Download → CSV and pick the file here.</p>
      <input type="file" accept=".csv,text/csv" aria-label="CSV file" onChange={async e => { const f = e.target.files?.[0]; if (f) setCsv(await f.text()) }} />
      {csv && <p className="small muted" style={{ margin: 0 }}>{csv.split(/\r?\n/).filter(Boolean).length} rows ready.</p>}
      {result && <div className="card mint"><b>{result.added} tasks added.</b>{result.errors.map((e, i) => <div key={i} className="small">{e}</div>)}</div>}
    </Modal>}
  </>
}

export default function Tasks() {
  const { query, params } = useTaskFilters()
  const { me } = useAuth()
  const { on: assistant } = useAi()
  const { byId } = useDirectory()
  const { data: tasks, setData, error, loading, reload } = useData<Task[]>(`/tasks?${query}`)
  const { data: projects, reload: reloadProjects } = useData<Project[]>('/projects')
  const { run } = useAction()
  const project = projects?.find(p => p.id === params.get('project'))

  const groups = useMemo(() => STATUSES.map(s => ({ s, items: (tasks ?? []).filter(t => t.status === s) })).filter(g => g.items.length), [tasks])
  const late = (tasks ?? []).filter(t => t.isLate).length

  const setStatus = (t: Task, status: TaskStatus) => run(async () => {
    const updated = await patch<Task>(`/tasks/${t.id}`, { status })
    setData(list => list?.map(x => (x.id === t.id ? updated : x)) ?? null)
  })

  return (
    <Page eyebrow={project ? project.key : 'Tasks'} title={project ? project.name : params.get('mine') ? 'Your tasks' : 'All tasks'}
      subtitle={tasks ? `${tasks.filter(t => t.status !== 'Done').length} open · ${late} late` : ' '}
      actions={<>
        <Link to={`/tasks/new${project ? `?project=${project.id}` : ''}`} className="btn light"><Icon name="plus" />New task</Link>
        {project && (isAdmin(me) || project.leadMemberId === me?.memberId) && <ProjectActions project={project} onChanged={reloadProjects} />}
        {project && <Link to={`/messages?p=${project.id}&call=1`} className="btn on-dark-ghost">Call team</Link>}
        {!project && isLead(me) && <ArchivedProjects onChanged={reloadProjects} />}
      </>} compact>
      <FilterBar projects={projects ?? []} view="list" />
      {(projects?.length ?? 0) > 0 && <QuickAdd projects={projects!} projectId={project?.id} mine={!!params.get('mine')} onAdded={t => setData(l => [t, ...(l ?? [])])} />}
      {loading && !tasks ? <Loading /> : error ? <ErrorState error={error} retry={reload} /> : tasks!.length === 0 ? (
        <Empty title={query ? 'No tasks match these filters' : 'No tasks yet'}
          action={<div className="chips"><Link to={`/tasks/new${project ? `?project=${project.id}` : ''}`} className="btn"><Icon name="plus" />Add a task</Link>
            {assistant && project && query === `projectId=${project.id}` && <Link to={`/assistant?do=plan&project=${project.id}`} className="btn ghost">Plan it with the assistant</Link>}</div>}>
          {query ? 'Try removing a filter.' : 'Tasks are the pieces of work in a project. Give each one an owner and a due date.'}
        </Empty>
      ) : groups.map(g => (
        <section key={g.s} className="panel" aria-label={STATUS_LABEL[g.s]}>
          <div className="spread"><h2 style={{ fontSize: 20 }}>{STATUS_LABEL[g.s]} <span className="muted" style={{ fontWeight: 500 }}>{g.items.length}</span></h2></div>
          {g.items.map(t => {
            const due = dueLabel(t); const who = byId(t.assigneeMemberId)
            return (
              <div key={t.id} className="list-row task-line">
                <input type="checkbox" aria-label={`Mark ${t.title} done`} checked={t.status === 'Done'} style={{ width: 20, height: 20 }}
                  onChange={e => setStatus(t, e.target.checked ? 'Done' : 'ToDo')} disabled={!isLead(me) && t.assigneeMemberId !== me?.memberId} />
                <Link to={`/tasks/${t.id}`} style={{ textDecoration: 'none', minWidth: 0 }}>
                  <div style={{ fontWeight: 600, overflow: 'hidden', textOverflow: 'ellipsis' }}>{t.title}</div>
                  <div className="small muted"><span style={{ display: 'inline-block', width: 8, height: 8, borderRadius: 2, background: t.projectColor, marginRight: 6 }} />{t.key} · {t.projectName}
                    {t.checklistTotal > 0 && ` · ${t.checklistDone}/${t.checklistTotal}`}{t.loggedHours > 0 && ` · ${hrs(t.loggedHours)}${t.estimateHours ? ` of ${hrs(t.estimateHours)}` : ''}`}</div>
                </Link>
                <span className="task-pills">{t.priority === 'High' && <Pill tone="coral">High</Pill>}<Pill tone={due.tone}>{due.text}</Pill></span>
                {who ? <Avatar name={who.name} color={who.avatarColor} /> : <span className="avatar" style={{ width: 32, height: 32, border: '1px dashed #bbb' }} title="No one assigned" />}
              </div>
            )
          })}
        </section>
      ))}
      <p className="small muted hide-phone">Tip: press <kbd>/</kbd> to search from anywhere.</p>
    </Page>
  )
}

export { STATUSES, STATUS_TONE }

function ArchivedProjects({ onChanged }: { onChanged: () => void }) {
  const [open, setOpen] = useState(false)
  const { data, reload } = useData<Project[]>(open ? '/projects?archived=true' : null)
  const { me } = useAuth()
  const { run, busy } = useAction()
  return <>
    <button className="btn on-dark-ghost" onClick={() => setOpen(true)}>Archived</button>
    {open && <Modal title="Archived projects" onClose={() => setOpen(false)}>
      {!data ? <Loading rows={2} /> : data.length === 0 ? <p className="muted" style={{ margin: 0 }}>Nothing archived. Archived projects keep their tasks and hours.</p> : data.map(p => (
        <div key={p.id} className="card spread" style={{ border: '1px solid var(--line)' }}>
          <span><b>{p.name}</b> <span className="small muted">· {p.openTasks + p.doneTasks} tasks · {hrs(p.loggedHours)}</span></span>
          {(isAdmin(me) || p.leadMemberId === me?.memberId) && <button className="btn small ghost" disabled={busy}
            onClick={() => run(async () => { await post(`/projects/${p.id}/archive?restore=true`); reload(); onChanged() }, `${p.name} is back.`)}>Restore</button>}
        </div>))}
    </Modal>}
  </>
}

/** Type a title and press Enter: the fastest way to capture work. */
function QuickAdd({ projects, projectId, mine, onAdded }: { projects: Project[]; projectId?: string; mine: boolean; onAdded: (t: Task) => void }) {
  const { me } = useAuth()
  const [title, setTitle] = useState('')
  const [pid, setPid] = useState(projectId ?? projects[0]?.id ?? '')
  const { run, busy } = useAction()
  const target = projectId ?? pid
  return (
    <form className="card" style={{ display: 'flex', gap: 10, alignItems: 'center', flexWrap: 'wrap', border: '1px dashed #cfcfc8' }}
      onSubmit={e => { e.preventDefault(); if (!title.trim()) return
        run(async () => { onAdded(await post<Task>('/tasks', { projectId: target, title: title.trim(), assigneeMemberId: mine ? me?.memberId : null })); setTitle('') }, 'Task added.') }}>
      <Icon name="plus" />
      <input className="input" style={{ flex: '1 1 260px', border: 0, height: 40, paddingLeft: 0 }} value={title} onChange={e => setTitle(e.target.value)}
        placeholder={mine ? 'Add a task for yourself and press Enter' : 'Add a task and press Enter'} aria-label="Quick add a task" maxLength={200} />
      {!projectId && <select className="select" style={{ width: 200, height: 40 }} value={pid} onChange={e => setPid(e.target.value)} aria-label="Project for the new task">
        {projects.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}</select>}
      <button className="btn small" disabled={busy || !title.trim()}>Add</button>
    </form>
  )
}

function ProjectActions({ project, onChanged }: { project: Project; onChanged: () => void }) {
  const [open, setOpen] = useState(false)
  const { run, busy } = useAction()
  const nav = useNavigate()
  const { members } = useDirectory()
  const [v, setV] = useState({ name: project.name, goal: project.goal, startDate: project.startDate ?? '', endDate: project.endDate ?? '', hoursBudget: project.hoursBudget?.toString() ?? '', leadMemberId: project.leadMemberId ?? '' })
  return <>
    <button className="btn on-dark-ghost" onClick={() => setOpen(true)}>Edit project</button>
    {open && <Modal title="Edit project" onClose={() => setOpen(false)} footer={<>
      <button className="btn ghost" style={{ marginRight: 'auto' }} disabled={busy} onClick={() => {
        if (confirm(`Archive “${project.name}”? It disappears from lists, but its tasks and hours are kept.`))
          run(async () => { await post(`/projects/${project.id}/archive`); onChanged(); nav('/tasks') }, 'Project archived.')
      }}>Archive</button>
      <button className="btn ghost" onClick={() => setOpen(false)}>Cancel</button>
      <button className="btn" disabled={busy || !v.name.trim()} onClick={() => run(async () => {
        await put(`/projects/${project.id}`, { ...v, memberIds: project.memberIds, color: project.color, startDate: v.startDate || null, endDate: v.endDate || null, hoursBudget: v.hoursBudget ? Number(v.hoursBudget) : null, leadMemberId: v.leadMemberId || null })
        onChanged(); setOpen(false)
      }, 'Project saved.')}>Save</button></>}>
      <Field label="Project name">{id => <input id={id} className="input" value={v.name} onChange={e => setV({ ...v, name: e.target.value })} maxLength={120} />}</Field>
      <Field label="Goal">{id => <textarea id={id} className="textarea" value={v.goal} onChange={e => setV({ ...v, goal: e.target.value })} maxLength={300} />}</Field>
      <div className="form-grid">
        <Field label="Start">{id => <input id={id} type="date" className="input" value={v.startDate} onChange={e => setV({ ...v, startDate: e.target.value })} />}</Field>
        <Field label="Finish by">{id => <input id={id} type="date" className="input" value={v.endDate} min={v.startDate || undefined} onChange={e => setV({ ...v, endDate: e.target.value })} />}</Field>
        <Field label="Hours budget">{id => <input id={id} type="number" min="1" className="input" value={v.hoursBudget} onChange={e => setV({ ...v, hoursBudget: e.target.value })} />}</Field>
        <Field label="Lead">{id => <select id={id} className="select" value={v.leadMemberId} onChange={e => setV({ ...v, leadMemberId: e.target.value })}>{members.map(m => <option key={m.id} value={m.id}>{m.name}</option>)}</select>}</Field>
      </div>
    </Modal>}
  </>
}

export function TaskForm({ initial, projects, onSubmit, busy, submitLabel }: {
  initial: Partial<Task>; projects: Project[]; busy: boolean; submitLabel: string
  onSubmit: (v: { projectId: string; title: string; description: string; priority: string; assigneeMemberId: string | null; startDate: string | null; dueDate: string | null; estimateHours: number | null }) => void
}) {
  const { members } = useDirectory()
  const [v, setV] = useState({
    projectId: initial.projectId ?? projects[0]?.id ?? '', title: initial.title ?? '', description: initial.description ?? '',
    priority: initial.priority ?? 'Normal', assigneeMemberId: initial.assigneeMemberId ?? '', startDate: initial.startDate ?? '',
    dueDate: initial.dueDate ?? '', estimateHours: initial.estimateHours?.toString() ?? '',
  })
  const up = (k: keyof typeof v) => (e: React.ChangeEvent<HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement>) => setV(x => ({ ...x, [k]: e.target.value }))
  return (
    <form className="stack" style={{ gap: 16 }} onSubmit={e => {
      e.preventDefault()
      onSubmit({ ...v, assigneeMemberId: v.assigneeMemberId || null, startDate: v.startDate || null, dueDate: v.dueDate || null, estimateHours: v.estimateHours ? Number(v.estimateHours) : null })
    }}>
      <Field label="What needs doing?">{id => <input id={id} className="input" value={v.title} onChange={up('title')} required maxLength={200} autoFocus placeholder="e.g. Add UPI payment option" />}</Field>
      <div className="form-grid">
        <Field label="Project">{id => <select id={id} className="select" value={v.projectId} onChange={up('projectId')} required>{projects.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}</select>}</Field>
        <Field label="Who's doing it">{id => <select id={id} className="select" value={v.assigneeMemberId} onChange={up('assigneeMemberId')}><option value="">No one yet</option>{members.map(m => <option key={m.id} value={m.id}>{m.name}{m.status === 'Invited' ? ' (invited)' : ''}</option>)}</select>}</Field>
        <Field label="Start">{id => <input id={id} type="date" className="input" value={v.startDate} onChange={up('startDate')} />}</Field>
        <Field label="Due">{id => <input id={id} type="date" className="input" value={v.dueDate} onChange={up('dueDate')} min={v.startDate || undefined} />}</Field>
        <Field label="Estimate (hours)">{id => <input id={id} type="number" min="0.5" step="0.5" max="1000" className="input" value={v.estimateHours} onChange={up('estimateHours')} />}</Field>
        <Field label="Priority">{id => <select id={id} className="select" value={v.priority} onChange={up('priority')}><option>Low</option><option>Normal</option><option>High</option></select>}</Field>
      </div>
      <Field label="Details" hint="Optional. Links, acceptance notes, anything that helps.">{id => <textarea id={id} className="textarea" value={v.description} onChange={up('description')} maxLength={5000} />}</Field>
      <button className="btn" style={{ alignSelf: 'flex-start' }} disabled={busy}>{submitLabel}</button>
    </form>
  )
}
