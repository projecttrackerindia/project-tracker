import { useMemo, useRef, useState, type DragEvent, type ReactNode } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { api, patch, post } from '../api'
import { useAi } from '../ai'
import { DatePicker, Dot, Menu, MonthGrid, Popover, Select, useConfirm, type Option } from '../controls'
import { addDays, changed, dueLabel, fmtDate, hrs, askWho, can, canIn, parseDate, STATUS_LABEL, todayIso, useAction, useAuth, useData, useDirectory, useToast } from '../lib'
import { EditProjectModal, projectOptions, useCreate, useMemberOptions } from '../popups'
import { Page } from '../Shell'
import type { Me, Project, Task, TaskStatus } from '../types'
import { Avatar, Empty, ErrorState, Icon, Modal, Pill } from '../ui'

/* ---------------- Shared by the list, the board, projects and the task page ---------------- */
export const STATUSES: TaskStatus[] = ['ToDo', 'InProgress', 'InReview', 'Done']
export const STATUS_OPTIONS: Option[] = STATUSES.map(s => ({ value: s, label: STATUS_LABEL[s], icon: <span aria-hidden="true" className={`st-dot ${s}`} /> }))

export const mayManage = (p: Project, me: Me | null) => canIn(me, p, 'projects.edit')

/** People to pick from: you first, "No one yet" on top. */
export function useAssignees() {
  const { me } = useAuth()
  const all = useMemberOptions()
  return useMemo<Option[]>(() => [
    { value: '', label: 'No one yet', icon: <span className="no-one" aria-hidden="true"><Icon name="user" size={13} /></span> },
    ...all.filter(o => o.value === me?.memberId).map(o => ({ ...o, label: `${o.label} (you)` })), ...all.filter(o => o.value !== me?.memberId)], [all, me])
}

/** Soonest first, undated last; finished work with the newest on top. */
export const inOrder = (a: Task, b: Task) => a.status === 'Done' && b.status === 'Done'
  ? (b.completedAt ?? '').localeCompare(a.completedAt ?? '')
  : (a.dueDate ?? '9999').localeCompare(b.dueDate ?? '9999') || a.sortOrder - b.sortOrder

export function useTaskFilters(view: 'list' | 'board' = 'list') {
  const [params, setParams] = useSearchParams()
  const set = (x: Record<string, string | null>) => { const p = new URLSearchParams(params); for (const [k, v] of Object.entries(x)) if (v) p.set(k, v); else p.delete(k); setParams(p, { replace: true }) }
  const q = new URLSearchParams()
  const on = ['mine', 'assignee', 'overdue', 'dueThisWeek', ...(view === 'list' ? ['status'] : [])].filter(k => params.get(k))
  if (params.get('project')) q.set('projectId', params.get('project')!)
  if (params.get('mine')) q.set('mine', 'true'); else if (params.get('assignee')) q.set('assigneeId', params.get('assignee')!)
  if (params.get('overdue')) q.set('overdue', 'true')
  if (params.get('dueThisWeek')) q.set('dueThisWeek', 'true')
  if (view === 'list' && params.get('status')) q.set('status', params.get('status')!)
  return { params, set, on, query: q.toString() }
}

export function FilterBar({ projects, view }: { projects: Project[]; view: 'list' | 'board' }) {
  const { params, set, on } = useTaskFilters(view)
  const people = useMemberOptions('Everyone')
  const keep = params.toString(), project = params.get('project')
  const flip = (k: string, off?: string) => <T,>(label: T) => (
    <button type="button" className={'chip' + (params.get(k) ? ' on' : '')} aria-pressed={!!params.get(k)} onClick={() => set({ [k]: params.get(k) ? null : '1', ...(off ? { [off]: null } : {}) })}>{label as ReactNode}</button>)
  // On phones it joins the row of filters, so it doesn't take a line of its own.
  const group = (where: string) => view === 'list' && <Select small className={`group-by ${where}`} label="Group by" align="end" value={params.get('by') ?? 'status'} onChange={v => set({ by: v === 'status' ? null : v })}
    options={[{ value: 'status', label: 'By status' }, { value: 'due', label: 'By due date' }, { value: 'person', label: 'By person' }, { value: 'project', label: 'By project' }]} />
  return (
    <div className="work-bar">
      <nav className="views" aria-label="Views">
        <Link to={`/tasks?${keep}`} aria-current={view === 'list' ? 'page' : undefined}><Icon name="list" size={15} />List</Link>
        <Link to={`/board?${keep}`} aria-current={view === 'board' ? 'page' : undefined}><Icon name="board" size={15} />Board</Link>
        <Link to={`/calendar${project ? `?project=${project}` : ''}`}><Icon name="calendar" size={15} />Calendar</Link>
      </nav>
      {group('hide-phone')}
      <div className="filters" role="group" aria-label="Filters">
        <Select small label="Project" placeholder="Project" className={project ? 'on' : ''} value={project ?? ''} onChange={v => set({ project: v })} options={[{ value: '', label: 'All projects' }, ...projectOptions(projects)]} />
        <Select small label="Person" className={params.get('assignee') && !params.get('mine') ? 'on' : ''} value={params.get('mine') ? '' : params.get('assignee') ?? ''} onChange={v => set({ assignee: v, mine: null })} options={people} />
        {view === 'list' && <Select small label="Status" className={params.get('status') ? 'on' : ''} value={params.get('status') ?? ''} onChange={v => set({ status: v })} options={[{ value: '', label: 'Any status' }, ...STATUS_OPTIONS]} />}
        {flip('mine', 'assignee')('Only mine')}{flip('overdue', 'dueThisWeek')('Late')}{flip('dueThisWeek', 'overdue')('Due this week')}
        {on.length > 0 && <button type="button" className="clear-btn" onClick={() => set(Object.fromEntries(on.map(k => [k, null])))}><Icon name="x" size={14} />Clear</button>}
        {group('phone-only')}
      </div>
    </div>
  )
}

/* ---------------- A project at a glance ---------------- */
export function healthOf(p: Project): { text: string; tone: string } {
  if (p.openTasks + p.doneTasks === 0) return p.health === 'Late' ? { text: 'Late', tone: 'coral' } : { text: 'No tasks yet', tone: 'sand' }
  if (p.openTasks === 0) return { text: 'All done', tone: 'mint' }
  return p.health === 'Late' ? { text: 'Late', tone: 'coral' } : p.health === 'AtRisk' ? { text: 'At risk', tone: 'yellow' } : { text: 'On track', tone: 'mint' }
}
/** Share of the project's time that has passed, 0 to 100, or null without both dates. */
function timePassed(p: Project) {
  if (!p.startDate || !p.endDate) return null
  const a = parseDate(p.startDate).getTime(), b = parseDate(p.endDate).getTime() + 86400000
  return Math.round(Math.max(0, Math.min(1, (Date.now() - a) / (b - a))) * 100)
}
/** One line for the project: filled = work done, the mark = today. */
export function Timeline({ p }: { p: Project }) {
  const gone = timePassed(p), tone = p.openTasks === 0 ? 'mint' : p.health === 'Late' ? 'coral' : p.health === 'AtRisk' ? 'yellow' : 'mint'
  const words = `${p.progress}% of the work is done${gone === null ? '' : `, ${gone}% of the time has passed`}`
  return (
    <div className="tline" title={words}>
      <div className="tline-bar" role="img" aria-label={words}><span className={tone} style={{ width: `${p.progress}%` }} />{gone !== null && <i style={{ left: `${gone}%` }} />}</div>
      <div className="tline-text"><span>{p.startDate ? fmtDate(p.startDate) : 'No start'}</span><b>{p.progress}% done</b><span>{p.endDate ? fmtDate(p.endDate) : 'No finish'}</span></div>
    </div>
  )
}
export function Hours({ p }: { p: Project }) {
  const part = p.hoursBudget ? Math.min(100, (p.loggedHours / p.hoursBudget) * 100) : 0
  return (
    <div className="tline">
      <div className="tline-bar" aria-hidden="true"><span className={p.hoursBudget && p.loggedHours > p.hoursBudget ? 'coral' : p.budgetWarning ? 'yellow' : 'lavender'} style={{ width: `${part}%` }} /></div>
      <div className="tline-text"><span><b>{hrs(p.loggedHours)}</b> logged</span><span>{p.hoursBudget ? `of ${hrs(p.hoursBudget)}` : 'No budget'}</span></div>
    </div>
  )
}
export function Team({ p, max = 5 }: { p: Project; max?: number }) {
  const { byId } = useDirectory()
  const team = [...new Set([...(p.leadMemberId ? [p.leadMemberId] : []), ...p.memberIds])].map(byId).filter(m => m && m.status !== 'Removed')
  return <span className="avatars" role="img" aria-label={`Team: ${team.map(m => m!.name).join(', ') || 'no one yet'}`}>
    {team.slice(0, team.length > max ? max - 1 : max).map(m => <Avatar key={m!.id} name={m!.name} color={m!.avatarColor} size={30} />)}
    {team.length > max && <span className="avatar more" title={team.slice(max - 1).map(m => m!.name).join(', ')}>+{team.length - max + 1}</span>}</span>
}

/** Dates, work, hours and people of one project, the same above its list and its board. */
export function ProjectStrip({ project: p }: { project?: Project }) {
  const { byId } = useDirectory()
  if (!p) return <div className="strip skeleton" aria-busy="true" aria-label="Loading" />
  const health = healthOf(p)
  return (
    <section className="strip" aria-label="Project summary">
      <div><span className="strip-label">Health</span><span className="strip-line"><Pill tone={health.tone === 'sand' ? 'outline' : health.tone}>{health.text}</Pill><span className="small">{p.openTasks} open · {p.doneTasks} done</span></span></div>
      <div><span className="strip-label">Dates and work</span><Timeline p={p} /></div>
      <div><span className="strip-label">Hours</span><Hours p={p} /></div>
      <div><span className="strip-label">Team{byId(p.leadMemberId) && ` · led by ${byId(p.leadMemberId)!.name}`}</span><Team p={p} max={6} /></div>
    </section>
  )
}

/** Everything one can do with a project. `here` leaves out the view one is already on. */
export function ProjectMenu({ project: p, here, className = 'round-btn' }: { project: Project; here?: 'list' | 'board'; className?: string }) {
  const { me } = useAuth()
  const { on: assistant } = useAi()
  const { run } = useAction()
  const confirm = useConfirm()
  const nav = useNavigate()
  const [open, setOpen] = useState<'edit' | 'import' | null>(null)
  const archive = async () => {
    if (!await confirm({ title: `Archive “${p.name}”?`, body: 'It leaves your lists, but its tasks and hours are kept. You can bring it back from Projects, under Archived.', confirm: 'Archive' })) return
    run(async () => { await post(`/projects/${p.id}/archive`); if (here) nav('/projects'); changed() }, 'Project archived.')
  }
  return <>
    <Menu className={className} button={<Icon name="more" />} label={here ? 'More for this project' : `More for ${p.name}`} items={[
      here !== 'list' && { label: here ? 'Task list' : 'Open tasks', icon: 'list', to: `/tasks?project=${p.id}` },
      here !== 'board' && { label: 'Board', icon: 'board', to: `/board?project=${p.id}` },
      { label: 'Calendar', icon: 'calendar', to: `/calendar?project=${p.id}` },
      { label: 'Project chat', icon: 'chat', to: `/messages?p=${p.id}` },
      assistant && canIn(me, p, 'tasks.create') && { label: 'Plan with the assistant', icon: 'spark', to: `/assistant?do=plan&project=${p.id}` },
      canIn(me, p, 'tasks.create') && canIn(me, p, 'tasks.edit') && { label: 'Import tasks', icon: 'upload', onClick: () => setOpen('import') },
      mayManage(p, me) && { label: 'Edit project', icon: 'edit', onClick: () => setOpen('edit') },
      mayManage(p, me) && { label: 'Archive', icon: 'archive', onClick: archive },
    ]} />
    {open === 'edit' && <EditProjectModal project={p} onClose={() => setOpen(null)} />}
    {open === 'import' && <ImportModal project={p} onClose={() => setOpen(null)} />}
  </>
}

function ImportModal({ project, onClose }: { project: Project; onClose: () => void }) {
  const [file, setFile] = useState<{ name: string; csv: string; rows: number } | null>(null)
  const [over, setOver] = useState(false)
  const [result, setResult] = useState<{ added: number; errors: string[] } | null>(null)
  const { run, busy } = useAction()
  const toast = useToast()
  const take = async (f?: File) => {
    if (!f) return
    if (!/\.csv$/i.test(f.name) && f.type !== 'text/csv') return toast('Choose a CSV file. In Excel or Google Sheets, save or download the sheet as CSV first.', true)
    const csv = await f.text(), lines = csv.split(/\r?\n/).filter(l => l.replace(/[,\s"]/g, ''))
    setResult(null); setFile({ name: f.name, csv, rows: lines.length - (/^\uFEFF?"?title\b/i.test(lines[0] ?? '') ? 1 : 0) })
  }
  const drop = (e: DragEvent) => { e.preventDefault(); setOver(false); take(e.dataTransfer.files[0]) }
  const sample = () => {
    const url = URL.createObjectURL(new Blob(['Title,Assignee email,Due date,Estimate hours,Priority\nWrite release notes,,31/12/2026,3,Normal\n'], { type: 'text/csv' }))
    Object.assign(document.createElement('a'), { href: url, download: 'tasks-sample.csv' }).click(); setTimeout(() => URL.revokeObjectURL(url), 1000)
  }
  return (
    <Modal title="Import tasks" onClose={onClose} footer={result
      ? <><button type="button" className="btn ghost" onClick={() => { setFile(null); setResult(null) }}>Import another file</button><button type="button" className="btn" onClick={onClose}>Done</button></>
      : <><button type="button" className="btn ghost" onClick={onClose}>Cancel</button>
        <button type="button" className="btn" disabled={busy || !file?.rows} onClick={() => run(async () => { setResult(await api<{ added: number; errors: string[] }>(`/projects/${project.id}/import`, { method: 'POST', json: { csv: file!.csv } })); changed() })}>{busy ? 'Importing' : file?.rows ? `Import ${file.rows} task${file.rows === 1 ? '' : 's'}` : 'Import'}</button></>}>
      <p className="muted flat">Add many tasks to {project.name} from a spreadsheet saved as CSV, with these columns in this order: <b>Title, Assignee email, Due date, Estimate hours, Priority</b>. Only the title is needed. <button type="button" className="link-btn" onClick={sample}>Download a sample</button></p>
      {result ? <div className="card mint import-result" role="status"><b>{result.added} task{result.added === 1 ? '' : 's'} added.</b>{result.errors.map((e, i) => <div key={i} className="small">{e}</div>)}</div>
        : <label className={'drop' + (over ? ' over' : '') + (file ? ' has' : '')} onDragOver={e => { e.preventDefault(); setOver(true) }} onDragLeave={() => setOver(false)} onDrop={drop}>
          <input type="file" accept=".csv,text/csv" aria-label="CSV file" className="sr-only" onChange={e => { take(e.target.files?.[0]); e.target.value = '' }} />
          <span className="drop-icon"><Icon name={file ? 'check' : 'upload'} size={22} /></span>
          <b>{file ? file.name : 'Drop your CSV file here'}</b>
          <span className="small muted">{file ? (file.rows ? `${file.rows} row${file.rows === 1 ? '' : 's'} ready. Click to choose another file.` : 'No tasks found in this file. Click to choose another.') : 'or click to choose it from your computer'}</span>
        </label>}
    </Modal>
  )
}

/** The header is the same on the list and the board, so switching between them moves nothing. */
export function useWorkHeader(view: 'list' | 'board', projects: Project[] | null, tasks: Task[] | null) {
  const { params } = useTaskFilters(view)
  const create = useCreate()
  const id = params.get('project')
  const project = id ? projects?.find(p => p.id === id) : undefined
  const missing = !!id && !!projects && !project
  const header = {
    ...(id ? { back: { to: '/projects', label: 'Projects' } } : { eyebrow: 'All projects' }),
    title: missing ? 'Project not found' : id ? project?.name : 'Tasks',
    subtitle: id ? <span className="goal">{missing ? '\u00a0' : project ? project.goal || 'No goal written yet' : '\u00a0'}</span>
      : tasks ? `${tasks.filter(t => t.status !== 'Done').length} open · ${tasks.filter(t => t.isLate).length} late` : '\u00a0',
    actions: missing ? undefined : <>
      <button type="button" className="btn light" onClick={() => create.task({ projectId: id ?? undefined })}><Icon name="plus" />New task</button>
      {project && <Link to={`/messages?p=${project.id}&call=1`} className="btn on-dark-ghost">Call team</Link>}
      {project && <ProjectMenu project={project} here={view} className="icon-btn big" />}</>,
  }
  return { id, project, missing, header }
}
export const ProjectMissing = () => <Empty title="This project isn't in your list" action={<div className="chips"><Link to="/projects" className="btn">All projects</Link><Link to="/projects?show=archived" className="btn ghost">See archived</Link></div>}>It may have been archived. Its tasks and hours are kept.</Empty>

/* ---------------- The list ---------------- */
interface Group { key: string; name: string; icon?: ReactNode; items: Task[] }
function groupTasks(tasks: Task[], by: string, name: (id: string | null) => string): Group[] {
  const make = (key: string, title: string, items: Task[], icon?: ReactNode): Group => ({ key, name: title, icon, items: [...items].sort(inOrder) })
  if (by === 'project' || by === 'person') {
    const map = new Map<string, Task[]>()
    for (const t of tasks) { const k = (by === 'project' ? t.projectId : t.assigneeMemberId) ?? ''; map.set(k, [...(map.get(k) ?? []), t]) }
    return [...map].map(([k, items]) => { const l = [...items].sort((a, b) => +(a.status === 'Done') - +(b.status === 'Done') || inOrder(a, b))
      return { key: k || 'none', name: by === 'project' ? items[0].projectName : k ? name(k) : 'No one yet', items: l, icon: by === 'project' ? <Dot color={items[0].projectColor} /> : undefined } })
      .sort((a, b) => +(a.key === 'none') - +(b.key === 'none') || a.name.localeCompare(b.name))
  }
  if (by === 'due') {
    const today = todayIso(), week = addDays(today, 7), open = tasks.filter(t => t.status !== 'Done')
    return [
      make('late', 'Late', open.filter(t => t.dueDate && t.dueDate < today)), make('today', 'Today', open.filter(t => t.dueDate === today)),
      make('week', 'Next 7 days', open.filter(t => t.dueDate && t.dueDate > today && t.dueDate <= week)), make('later', 'Later', open.filter(t => t.dueDate && t.dueDate > week)),
      make('undated', 'No due date', open.filter(t => !t.dueDate)), make('Done', 'Done', tasks.filter(t => t.status === 'Done')),
    ].filter(g => g.items.length)
  }
  return STATUSES.map(s => make(s, STATUS_LABEL[s], tasks.filter(t => t.status === s), <span aria-hidden="true" className={`st-dot ${s}`} />)).filter(g => g.items.length)
}

export default function Tasks() {
  const { query, params, on, set } = useTaskFilters('list')
  const { me } = useAuth()
  const { on: assistant } = useAi()
  const { byId } = useDirectory()
  const { data: tasks, setData, error, reload } = useData<Task[]>(`/tasks?${query}`)
  const { data: projects, reload: reloadProjects } = useData<Project[]>('/projects')
  const { run } = useAction()
  const toast = useToast()
  const create = useCreate()
  const people = useAssignees()
  const [shut, setShut] = useState<Record<string, boolean>>({})
  const [fresh, setFresh] = useState('')
  const { id, project, missing, header } = useWorkHeader('list', projects, tasks)
  const by = params.get('by') ?? 'status'
  const groups = useMemo(() => groupTasks(tasks ?? [], by, k => byId(k)?.name ?? 'Someone who left'), [tasks, by, byId])

  /** Shows the change at once and puts it back if the server says no. */
  const change = (t: Task, body: Record<string, unknown>, look: Partial<Task>, said?: string) => run(async () => {
    const swap = (x: Task) => setData(l => l?.map(y => (y.id === t.id ? x : y)) ?? null)
    swap({ ...t, ...look })
    try { swap(await patch<Task>(`/tasks/${t.id}`, body)) } catch (e) { swap(t); throw e }
    if (body.status) reloadProjects()
    if (said) toast(said, false, { label: 'Open', to: `/tasks/${t.id}` })
  })
  const setStatus = (t: Task, status: TaskStatus) => change(t, { status }, { status, ...(status === 'Done' ? { isLate: false, completedAt: new Date().toISOString() } : {}) }, status === 'Done' ? 'Marked done.' : undefined)

  return (
    <Page {...header}>
      {missing ? <ProjectMissing /> : <>
        {id && <ProjectStrip project={project} />}
        <FilterBar projects={projects ?? []} view="list" />
        {(projects?.length ?? 0) > 0 && <QuickAdd projects={projects!} projectId={project?.id} assignee={params.get('mine') ? me?.memberId : params.get('assignee') ?? undefined}
          onAdded={t => { setData(l => [...(l ?? []), t]); setFresh(t.id); reloadProjects() }} />}
        {!tasks ? (error ? <ErrorState error={error} retry={reload} /> : <ListWait />) : tasks.length === 0 ? (
          projects?.length === 0 ? <Empty title="Start with a project" action={can(me, 'projects.create') && <button type="button" className="btn" onClick={create.project}><Icon name="plus" />New project</button>}>
            {can(me, 'projects.create') ? 'Tasks live inside projects. Create the first one, then add its tasks.' : `There are no projects for you yet. ${askWho(me, 'to add you to one')}`}</Empty>
            : on.length ? <Empty title="No tasks match" action={<button type="button" className="btn" onClick={() => set(Object.fromEntries(on.map(k => [k, null])))}>Clear filters</button>}>Nothing here with these filters on.</Empty>
              : <Empty title="No tasks yet" action={<div className="chips"><button type="button" className="btn" onClick={() => create.task({ projectId: id ?? undefined })}><Icon name="plus" />Add a task</button>
                {assistant && project && <Link to={`/assistant?do=plan&project=${project.id}`} className="btn ghost">Plan it with the assistant</Link>}</div>}>
                Tasks are the pieces of work in a project. Give each one an owner and a due date.</Empty>
        ) : groups.map(g => {
          const closed = shut[g.key] ?? (g.key === 'Done' && g.items.length > 5 && groups.length > 1)
          return (
            <section key={g.key} className={'group' + (closed ? ' closed' : '')} aria-label={g.name}>
              <h2><button type="button" className="group-head" aria-expanded={!closed} onClick={() => setShut(s => ({ ...s, [g.key]: !closed }))}>
                {g.icon}<span className="group-name">{g.name}</span><span className="group-n">{g.items.length}</span><Icon name="down" size={17} /></button></h2>
              {!closed && <ul className="tl">{g.items.map(t => <Row key={t.id} t={t} fresh={t.id === fresh} can={t.canEdit} people={people} showProject={!id} who={byId(t.assigneeMemberId)?.name}
                onStatus={s => setStatus(t, s)} onWho={v => change(t, v ? { assigneeMemberId: v } : { clearAssignee: true }, { assigneeMemberId: v || null })}
                onDue={d => change(t, d ? { dueDate: d } : { clearDueDate: true }, { dueDate: d || null, isLate: !!d && d < todayIso() })} />)}</ul>}
            </section>
          )
        })}
      </>}
    </Page>
  )
}

function Row({ t, can, people, who, showProject, fresh, onStatus, onWho, onDue }: {
  t: Task; can: boolean; people: Option[]; who?: string; showProject: boolean; fresh: boolean; onStatus: (s: TaskStatus) => void; onWho: (id: string) => void; onDue: (d: string) => void
}) {
  const at = people.find(o => o.value === (t.assigneeMemberId ?? ''))
  return (
    <li className={'tl-row' + (t.status === 'Done' ? ' done' : '') + (fresh ? ' fresh' : '')}>
      <input type="checkbox" aria-label={`Mark ${t.title} done`} checked={t.status === 'Done'} disabled={!can} onChange={e => onStatus(e.target.checked ? 'Done' : 'ToDo')} />
      <Link to={`/tasks/${t.id}`} className="tl-title"><span title={t.title}>{t.title}</span>
        <small>{showProject && <Dot color={t.projectColor} />}{t.key}{showProject && <> · {t.projectName}</>}{t.loggedHours > 0 && ` · ${hrs(t.loggedHours)}${t.estimateHours ? ` of ${hrs(t.estimateHours)}` : ''}`}</small></Link>
      <div className="tl-meta">
        <span className="tl-check">{t.checklistTotal > 0 && <span title={`${t.checklistDone} of ${t.checklistTotal} steps done`}><Icon name="check" size={14} />{t.checklistDone}/{t.checklistTotal}</span>}</span>
        <span className="tl-pri">{t.priority === 'High' ? <Pill tone="outline">High</Pill> : t.priority === 'Low' ? <span className="small muted">Low</span> : null}</span>
        {can ? <Select className="pick" label={`Status of ${t.title}`} value={t.status} options={STATUS_OPTIONS} onChange={v => onStatus(v as TaskStatus)} />
          : <span className="pick still"><span className={`st-dot ${t.status}`} />{STATUS_LABEL[t.status]}</span>}
        <DuePick t={t} can={can} onChange={onDue} />
        {can ? <Select className="pick-who" align="end" label={`Assignee of ${t.title}`} value={t.assigneeMemberId ?? ''} options={people} onChange={onWho} />
          : <span className="pick-who" title={who ?? 'No one yet'}>{at?.icon ?? people[0].icon}</span>}
      </div>
    </li>
  )
}

/** The due pill of a row: click it to choose another day. */
export function DuePick({ t, can, onChange }: { t: Task; can: boolean; onChange: (d: string) => void }) {
  const btn = useRef<HTMLButtonElement>(null)
  const [open, setOpen] = useState(false)
  const due = dueLabel(t), text = t.status === 'Done' && t.dueDate ? fmtDate(t.dueDate) : t.dueDate ? due.text : 'No date', tone = t.dueDate ? (t.status === 'Done' ? 'sand' : due.tone) : 'none'
  if (!can) return <span className="due-pick"><span className={`pill ${tone}`}>{text}</span></span>
  const pick = (d: string) => { setOpen(false); btn.current?.focus(); if (d !== (t.dueDate ?? '')) onChange(d) }
  const min = t.startDate ?? undefined, today = todayIso(), monday = addDays(today, ((8 - parseDate(today).getDay()) % 7) || 7)
  return <>
    <button ref={btn} type="button" className="due-pick" aria-haspopup="dialog" aria-expanded={open} aria-label={`Due date of ${t.title}: ${text}`} onClick={() => setOpen(o => !o)}><span className={`pill ${tone}`}>{text}</span></button>
    {open && <Popover anchor={btn} onClose={() => setOpen(false)} width={312} align="end" label="Choose a due date">
      <MonthGrid value={t.dueDate ?? ''} onPick={pick} min={min} from={min} autoFocus />
      <div className="mini-quick">{([['Today', today], ['Tomorrow', addDays(today, 1)], ['Next Monday', monday]] as const).filter(([, d]) => !min || d >= min).map(([n, d]) => <button key={n} type="button" className="chip small" onClick={() => pick(d)}>{n}</button>)}
        {t.dueDate && <button type="button" className="chip small" onClick={() => pick('')}>No date</button>}</div>
    </Popover>}
  </>
}

/** Grey rows in the shape of the list. */
function ListWait() {
  return <div className="group" aria-busy="true" aria-label="Loading"><div className="wait-head" /><div className="tl">{Array.from({ length: 6 }, (_, i) => <div key={i} className="tl-row"><i className="wait" style={{ width: 22, height: 22 }} /><i className="wait" style={{ width: `${34 + ((i * 17) % 30)}%` }} /></div>)}</div></div>
}

/** Type a title and press Enter: the fastest way to capture work. The box is ready for the next one at once. */
function QuickAdd({ projects, projectId, assignee, onAdded }: { projects: Project[]; projectId?: string; assignee?: string; onAdded: (t: Task) => void }) {
  const [title, setTitle] = useState('')
  const [pid, setPid] = useState(projects[0].id)
  const [due, setDue] = useState('')
  const box = useRef<HTMLInputElement>(null)
  const { run } = useAction()
  const toast = useToast()
  const target = projectId ?? (projects.some(p => p.id === pid) ? pid : projects[0].id)
  const add = () => {
    const text = title.trim(); box.current?.focus(); if (!text) return
    setTitle('')
    run(async () => {
      try { const t = await post<Task>('/tasks', { projectId: target, title: text, assigneeMemberId: assignee ?? null, dueDate: due || null }); onAdded(t); toast('Task added.', false, { label: 'Open', to: `/tasks/${t.id}` }) }
      catch (e) { setTitle(x => x || text); throw e }
    })
  }
  return (
    <form className={'quick-add' + (projectId ? ' one' : '')} onSubmit={e => { e.preventDefault(); add() }}>
      <Icon name="plus" />
      <input ref={box} value={title} onChange={e => setTitle(e.target.value)} placeholder="Add a task and press Enter" aria-label="Quick add a task" maxLength={200} enterKeyHint="done" />
      {!projectId && <Select small label="Project for the new task" value={target} onChange={setPid} options={projectOptions(projects)} />}
      <DatePicker small label="Due date for the new task" placeholder="Due date" value={due} onChange={setDue} />
      <button className="btn small" disabled={!title.trim()}>Add</button>
    </form>
  )
}
