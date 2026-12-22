import { useMemo, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { api, patch } from '../api'
import { Page } from '../Shell'
import { dueLabel, hrs, isLead, STATUS_LABEL, useAction, useAuth, useData, useDirectory } from '../lib'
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
  const { byId } = useDirectory()
  const { data: tasks, setData, error, loading, reload } = useData<Task[]>(`/tasks?${query}`)
  const { data: projects } = useData<Project[]>('/projects')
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
      actions={<Link to={`/tasks/new${project ? `?project=${project.id}` : ''}`} className="btn light"><Icon name="plus" />New task</Link>} compact>
      <FilterBar projects={projects ?? []} view="list" />
      {loading && !tasks ? <Loading /> : error ? <ErrorState error={error} retry={reload} /> : tasks!.length === 0 ? (
        <Empty title={query ? 'No tasks match these filters' : 'No tasks yet'}
          action={<Link to={`/tasks/new${project ? `?project=${project.id}` : ''}`} className="btn"><Icon name="plus" />Add a task</Link>}>
          {query ? 'Try removing a filter.' : 'Tasks are the pieces of work in a project. Give each one an owner and a due date.'}
        </Empty>
      ) : groups.map(g => (
        <section key={g.s} className="panel" aria-label={STATUS_LABEL[g.s]}>
          <div className="spread"><h2 style={{ fontSize: 20 }}>{STATUS_LABEL[g.s]} <span className="muted" style={{ fontWeight: 500 }}>{g.items.length}</span></h2></div>
          {g.items.map(t => {
            const due = dueLabel(t); const who = byId(t.assigneeMemberId)
            return (
              <div key={t.id} className="list-row" style={{ gridTemplateColumns: 'auto minmax(0,1fr) auto auto auto' }}>
                <input type="checkbox" aria-label={`Mark ${t.title} done`} checked={t.status === 'Done'} style={{ width: 20, height: 20 }}
                  onChange={e => setStatus(t, e.target.checked ? 'Done' : 'ToDo')} disabled={!isLead(me) && t.assigneeMemberId !== me?.memberId} />
                <Link to={`/tasks/${t.id}`} style={{ textDecoration: 'none', minWidth: 0 }}>
                  <div style={{ fontWeight: 600, overflow: 'hidden', textOverflow: 'ellipsis' }}>{t.title}</div>
                  <div className="small muted"><span style={{ display: 'inline-block', width: 8, height: 8, borderRadius: 2, background: t.projectColor, marginRight: 6 }} />{t.key} · {t.projectName}
                    {t.checklistTotal > 0 && ` · ${t.checklistDone}/${t.checklistTotal}`}{t.loggedHours > 0 && ` · ${hrs(t.loggedHours)}${t.estimateHours ? ` of ${hrs(t.estimateHours)}` : ''}`}</div>
                </Link>
                {t.priority === 'High' ? <Pill tone="coral">High</Pill> : <span />}
                <Pill tone={due.tone}>{due.text}</Pill>
                {who ? <Avatar name={who.name} color={who.avatarColor} /> : <span className="avatar" style={{ width: 32, height: 32, border: '1px dashed #bbb' }} title="No one assigned" />}
              </div>
            )
          })}
        </section>
      ))}
      <p className="small muted">Tip: press <kbd>/</kbd> to search from anywhere.</p>
    </Page>
  )
}

export { STATUSES, STATUS_TONE }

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
