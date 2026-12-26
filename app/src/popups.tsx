import { createContext, lazy, Suspense, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { ApiError, post, put } from './api'
import { useAi } from './ai'
import { Checkbox, DatePicker, Dot, matches, NumberField, Select, useConfirm } from './controls'
import { askWho, Cancelled, can, canIn, changed, useAction, useAuth, useData, useDirectory, useToast } from './lib'
import { priorityOptions, statusOf } from './work'
import { NotJoined } from './not-joined'
import { Face } from './presence'
import { TemplateNote } from './project-setup'
import type { Priority, Project, Task, Template, Visibility, WorkspaceSettings } from './types'
import { Empty, Field, Icon, Loading, Modal } from './ui'

const LogTimeModal = lazy(() => import('./pages/TaskDetail').then(m => ({ default: m.LogTimeModal })))
const RequestModal = lazy(() => import('./pages/Leave').then(m => ({ default: m.RequestModal })))

/* ---------------- Create anything, from any page ---------------- */
interface Create { /** `made` hears about each task that is created. */ task: (start?: Partial<Task>, made?: (t: Task) => void) => void; project: () => void; time: (taskId?: string) => void; leave: (day?: string) => void }
const Ctx = createContext<Create>(null!)
/** Opens the create popups over the current page: create.task({ projectId, dueDate }), create.project(), create.time(), create.leave(). */
export const useCreate = () => useContext(Ctx)
type Open = { kind: 'task'; start: Partial<Task>; made?: (t: Task) => void } | { kind: 'project' } | { kind: 'time'; taskId?: string } | { kind: 'leave'; day?: string }
export function CreateProvider({ children }: { children: ReactNode }) {
  const [open, setOpen] = useState<Open | null>(null)
  const value = useMemo<Create>(() => ({
    task: (start, made) => setOpen({ kind: 'task', start: start ?? {}, made: typeof made === 'function' ? made : undefined }), project: () => setOpen({ kind: 'project' }),
    time: taskId => setOpen({ kind: 'time', taskId }), leave: day => setOpen({ kind: 'leave', day }),
  }), [])
  const close = () => setOpen(null)
  return <Ctx.Provider value={value}>{children}
    {open?.kind === 'task' && <NewTaskModal start={open.start} made={open.made} onClose={close} onNeedProject={() => setOpen({ kind: 'project' })} />}
    {open?.kind === 'project' && <NewProjectModal onClose={close} />}
    <Suspense fallback={null}>
      {open?.kind === 'time' && <LogTimeModal taskId={open.taskId} onClose={close} onSaved={changed} />}
      {open?.kind === 'leave' && <RequestModal day={open.day} onClose={close} onDone={changed} />}
    </Suspense>
  </Ctx.Provider>
}

/* ---------------- Shared option lists ---------------- */
export const projectOptions = (projects: Project[]) => projects.map(p => ({ value: p.id, label: p.name, tag: p.key, kind: 'project' as const, icon: <Dot color={p.color} /> }))
/** People as dropdown options with their picture. Pass `none` to add an "everyone / no one" choice first. */
export function useMemberOptions(none?: string) {
  const { members } = useDirectory()
  const { me } = useAuth()
  return useMemo(() => [...(none ? [{ value: '', label: none }] : []), ...[...members.filter(m => m.id === me?.memberId), ...members.filter(m => m.id !== me?.memberId)].map(m => ({
    value: m.id, label: m.name, kind: 'person' as const, hint: m.status === 'Invited' ? 'Invited' : m.id === me?.memberId ? 'You' : m.title || undefined, icon: <Face id={m.id} name={m.name} color={m.avatarColor} size={24} /> }))], [members, none, me?.memberId])
}

/* ---------------- Task ---------------- */
export type TaskInput = { projectId: string; title: string; description: string; priority: string; phaseId: string | null; assigneeMemberId: string | null; startDate: string | null; dueDate: string | null; estimateHours: number | null }
export function TaskForm({ initial, projects, onSubmit, id = 'task-form' }: { initial: Partial<Task>; projects: Project[]; onSubmit: (v: TaskInput) => void; id?: string }) {
  const everyone = useMemberOptions('No one yet')
  const { me } = useAuth()
  const [v, setV] = useState({
    projectId: initial.projectId ?? projects[0]?.id ?? '', title: initial.title ?? '', description: initial.description ?? '',
    priority: (initial.priority ?? 'Normal') as Priority, phaseId: initial.phaseId ?? '', assigneeMemberId: initial.assigneeMemberId ?? '', startDate: initial.startDate ?? '',
    dueDate: initial.dueDate ?? '', estimateHours: initial.estimateHours?.toString() ?? '',
  })
  const set = (x: Partial<typeof v>) => setV(o => ({ ...o, ...x }))
  // Without the switch for giving tasks to others, only you are on the list (except in a project you lead).
  const gives = canIn(me, projects.find(p => p.id === v.projectId), 'tasks.assign')
  const phases = projects.find(p => p.id === v.projectId)?.phases ?? []
  const people = gives ? everyone : everyone.filter(o => !o.value || o.value === me?.memberId || o.value === initial.assigneeMemberId)
  return (
    <form id={id} className="stack" style={{ gap: 18 }} onSubmit={e => {
      e.preventDefault()
      onSubmit({ ...v, title: v.title.trim(), phaseId: phases.some(p => p.id === v.phaseId) ? v.phaseId : null, assigneeMemberId: v.assigneeMemberId || null, startDate: v.startDate || null, dueDate: v.dueDate || null, estimateHours: v.estimateHours ? Number(v.estimateHours) : null })
    }}>
      <Field label="What needs doing?">{i => <input id={i} className="input big" value={v.title} onChange={e => set({ title: e.target.value })} required maxLength={200} autoFocus placeholder="e.g. Add UPI payment option" />}</Field>
      <div className="form-grid two">
        <Field label="Project">{i => <Select id={i} value={v.projectId} onChange={projectId => set({ projectId })} options={projectOptions(projects)} />}</Field>
        <Field label="Who's doing it" hint={gives ? undefined : 'Your role can take tasks, not give them to others.'}>{i => <Select id={i} value={v.assigneeMemberId} onChange={assigneeMemberId => set({ assigneeMemberId })} options={people} />}</Field>
        <Field label="Start">{i => <DatePicker id={i} value={v.startDate} onChange={startDate => set({ startDate, ...(v.dueDate && startDate > v.dueDate ? { dueDate: startDate } : {}) })} />}</Field>
        <Field label="Due">{i => <DatePicker id={i} value={v.dueDate} onChange={dueDate => set({ dueDate })} min={v.startDate || undefined} from={v.startDate || undefined} />}</Field>
        <Field label="Estimate (hours)">{i => <NumberField id={i} value={v.estimateHours} onChange={estimateHours => set({ estimateHours })} min={0} max={1000} step={0.5} placeholder="0" />}</Field>
        <Field label="Priority">{i => <Select id={i} value={v.priority} onChange={p => set({ priority: p as Priority })} options={priorityOptions()} />}</Field>
        {phases.length > 0 && <Field label="Phase">{i => <Select id={i} value={v.phaseId} onChange={phaseId => set({ phaseId })} options={[{ value: '', label: 'No phase' }, ...phases.map(p => ({ value: p.id, label: p.name }))]} />}</Field>}
      </div>
      <NotJoined id={v.assigneeMemberId} />
      <Field label="Details" hint="Optional. Links, acceptance notes, anything that helps.">{i => <textarea id={i} className="textarea" value={v.description} onChange={e => set({ description: e.target.value })} maxLength={5000} />}</Field>
    </form>
  )
}

export function NewTaskModal({ start, made, onClose, onNeedProject }: { start: Partial<Task>; made?: (t: Task) => void; onClose: () => void; onNeedProject: () => void }) {
  const { data: projects, loading } = useData<Project[]>('/projects')
  const { me } = useAuth()
  const { run, busy } = useAction()
  const toast = useToast()
  const [more, setMore] = useState(false)
  const [round, setRound] = useState(0)
  const [last, setLast] = useState(start)
  if (!can(me, 'tasks.create') && !projects?.some(p => p.leadMemberId === me?.memberId)) return <Modal title="New task" onClose={onClose}><Empty title="Your role can't create tasks">{askWho(me, 'to add the task for you')}</Empty></Modal>
  if (loading && !projects) return <Modal title="New task" onClose={onClose}><Loading rows={2} /></Modal>
  if (!projects?.length) return <Modal title="New task" onClose={onClose}><Empty title="Create a project first" action={can(me, 'projects.create') ? <button className="btn" onClick={onNeedProject}><Icon name="plus" />New project</button> : undefined}>
    {can(me, 'projects.create') ? 'Tasks live inside projects.' : askWho(me, 'to add you to a project')}</Empty></Modal>
  return (
    <Modal title="New task" onClose={onClose} guard footer={<>
      <Checkbox checked={more} onChange={setMore}>Add another after this</Checkbox>
      <span style={{ flex: 1 }} />
      <button type="button" className="btn ghost" onClick={onClose}>Cancel</button>
      <button className="btn" form="task-form" disabled={busy}>Create task</button></>}>
      {start.statusKey && start.statusKey !== 'ToDo' && <p className="muted flat">It goes straight to <b>{statusOf(start.statusKey).name}</b>.</p>}
      <TaskForm key={round} initial={last} projects={projects} onSubmit={v => run(async () => {
        const t = await post<Task>('/tasks', { ...v, status: start.statusKey })
        made?.(t); changed(); toast('Task created.', false, { label: 'Open', to: `/tasks/${t.id}` })
        if (more) { setLast({ projectId: v.projectId, phaseId: v.phaseId, assigneeMemberId: v.assigneeMemberId, startDate: v.startDate, dueDate: v.dueDate }); setRound(r => r + 1) } else onClose()
      })} />
    </Modal>
  )
}

/* ---------------- Project ---------------- */
export const VISIBILITY: [Visibility, string, string][] = [
  ['Everyone', 'Everyone in the workspace', 'Anyone can open it and follow the work. Guests still need to be added.'],
  ['Team', 'Only its team', 'The team and lead, the managers above them, owners and admins. It stays out of lists, search, reports and chats for everyone else.'],
]
const COLORS: [string, string][] = [['#CDBEFF', 'Lavender'], ['#8DE5BE', 'Mint'], ['#FFD54A', 'Yellow'], ['#FF8A65', 'Coral'], ['#F7A8D0', 'Pink'], ['#9AD0F5', 'Sky']]
interface ProjectInput { name: string; goal: string; color: string; leadMemberId: string; startDate: string; endDate: string; hoursBudget: string; memberIds: string[]; visibility: Visibility | '' }
/** "Phone Pay API" and "phonepay-api" are the same name. The server compares the same way. */
const plain = (s: string) => s.normalize('NFKC').replace(/[^\p{L}\p{Nd}]/gu, '').toLowerCase()
/** Saves, and asks first when the server knows another project by that name. */
function useSaveProject() {
  const confirm = useConfirm()
  return async <T,>(send: (extra: object) => Promise<T>) => {
    try { return await send({}) }
    catch (e) {
      if (!(e instanceof ApiError) || e.code !== 'SAME_NAME') throw e
      if (await confirm({ title: 'Two projects with this name?', body: `${e.message} With two of them, tasks and hours easily land in the wrong one.`, confirm: 'Use this name anyway', cancel: 'Go back' })) return send({ sameNameOk: true })
      throw new Cancelled()
    }
  }
}
function ProjectFields({ v, set, self }: { v: ProjectInput; set: (x: Partial<ProjectInput>) => void; /** the project being edited */ self?: Project }) {
  const { data: others } = useData<Project[]>('/projects')
  const name = plain(v.name), twin = name && name !== plain(self?.name ?? '') ? others?.find(p => p.id !== self?.id && plain(p.name) === name) : undefined
  const people = useMemberOptions()
  const { members } = useDirectory()
  const { data: ws } = useData<WorkspaceSettings>(v.visibility ? null : '/workspace')
  const sees = v.visibility || ws?.newProjects || 'Everyone'
  const [q, setQ] = useState('')
  // Whoever is already in comes first. The order is settled when the search changes, so nobody moves under the pointer.
  const picked = useRef(v.memberIds)
  useEffect(() => { picked.current = v.memberIds })
  const order = useMemo(() => { const has = new Set(picked.current), all = matches(members, q, m => `${m.name} ${m.title}`); return [...all.filter(m => has.has(m.id)), ...all.filter(m => !has.has(m.id))] }, [members, q])
  const team = order.filter(m => m.id !== v.leadMemberId), some = team.slice(0, 40)
  return <>
    <Field label="Project name">{i => <input id={i} className="input big" value={v.name} onChange={e => set({ name: e.target.value })} required maxLength={120} autoFocus placeholder="e.g. Mobile app v2" />}</Field>
    {twin && <p className="same-name" role="status"><Icon name="folder" size={17} /><span>There is already a project called <b>{twin.name}</b>. Add to that one, or pick a clearer name.</span></p>}
    <Field label="Goal" hint="One sentence: what does done look like?">{i => <textarea id={i} className="textarea short" value={v.goal} onChange={e => set({ goal: e.target.value })} maxLength={300} />}</Field>
    <div className="form-grid two">
      <Field label="Start">{i => <DatePicker id={i} value={v.startDate} onChange={startDate => set({ startDate, ...(v.endDate && startDate > v.endDate ? { endDate: startDate } : {}) })} />}</Field>
      <Field label="Finish by">{i => <DatePicker id={i} value={v.endDate} onChange={endDate => set({ endDate })} min={v.startDate || undefined} from={v.startDate || undefined} />}</Field>
      <Field label="Lead">{i => <Select id={i} value={v.leadMemberId} onChange={leadMemberId => set({ leadMemberId })} options={people.filter(p => p.value === v.leadMemberId || members.find(m => m.id === p.value)?.role !== 'Guest')} />}</Field>
      <Field label="Hours budget" hint="We warn the lead at 80%.">{i => <NumberField id={i} value={v.hoursBudget} onChange={hoursBudget => set({ hoursBudget })} step={10} placeholder="No budget" />}</Field>
    </div>
    <div className="field"><span className="label">Colour</span><div className="swatches">{COLORS.map(([c, n]) => <button key={c} type="button" aria-label={n} title={n} aria-pressed={v.color.toUpperCase() === c} style={{ background: c }} onClick={() => set({ color: c })}>{v.color.toUpperCase() === c && <Icon name="check" size={16} />}</button>)}</div></div>
    <div className="field"><div className="spread"><span className="label">Team <span className="muted" style={{ fontWeight: 500 }}>· {v.memberIds.filter(x => x !== v.leadMemberId).length} added</span></span>
      {members.length > 6 && <input className="input pick-find" placeholder="Find a person" aria-label="Find a person" value={q} onChange={e => setQ(e.target.value)} />}</div>
      {members.length <= 1 ? <p className="small muted" style={{ margin: 0 }}>No one else yet. <Link to="/settings/team">Invite your team</Link>.</p>
        : <div className="people-pick">{some.map(m => { const on = v.memberIds.includes(m.id); return (
          <button key={m.id} type="button" role="checkbox" aria-checked={on} aria-label={m.name} className={on ? 'on' : ''} onClick={() => set({ memberIds: on ? v.memberIds.filter(x => x !== m.id) : [...v.memberIds, m.id] })}>
            <Face id={m.id} name={m.name} color={m.avatarColor} size={26} /><span>{m.name}</span>{on && <Icon name="check" size={15} />}</button>) })}
          {team.length > some.length && <p className="small muted">{team.length - some.length} more. Type a name to find them.</p>}{!team.length && <p className="small muted">No one matches “{q.trim()}”.</p>}</div>}
      <span className="hint">They join the project's chat. You can change this later.</span></div>
    <div className="field"><span className="label" id="who-sees">Who can see it</span>
      <div className="s-choices role-choices" role="radiogroup" aria-labelledby="who-sees">{VISIBILITY.map(([key, title, about]) => <label key={key} className={sees === key ? 'on' : ''}>
        <input type="radio" name="visibility" checked={sees === key} onChange={() => set({ visibility: key })} /><span><b>{title}</b><small>{about}</small></span></label>)}</div></div>
  </>
}
const body = (v: ProjectInput) => ({ ...v, visibility: v.visibility || null, leadMemberId: v.leadMemberId || null, startDate: v.startDate || null, endDate: v.endDate || null, hoursBudget: v.hoursBudget ? Number(v.hoursBudget) : null })

export function NewProjectModal({ onClose }: { onClose: () => void }) {
  const { me } = useAuth()
  const { on: assistant } = useAi()
  const { run, busy } = useAction()
  const nav = useNavigate()
  const save = useSaveProject()
  const { data: templates } = useData<Template[]>(can(me, 'projects.create') ? '/templates' : null)
  const [from, setFrom] = useState(''), template = templates?.find(t => t.id === from)
  const [v, setV] = useState<ProjectInput>({ name: '', goal: '', color: COLORS[0][0], leadMemberId: me?.memberId ?? '', startDate: '', endDate: '', hoursBudget: '', memberIds: [], visibility: '' })
  if (!can(me, 'projects.create')) return <Modal title="New project" onClose={onClose}><Empty title="Your role can't create projects">{askWho(me, 'to create the project for you')}</Empty></Modal>
  return (
    <Modal title="New project" onClose={onClose} guard footer={<>
      {assistant && <button className="btn ghost" id="plan-it" form="project-form" style={{ marginRight: 'auto' }} disabled={busy || !v.name.trim()}>Create and plan the tasks</button>}
      <button type="button" className="btn ghost" onClick={onClose}>Cancel</button>
      <button className="btn" form="project-form" disabled={busy || !v.name.trim()}>Create project</button></>}>
      <form id="project-form" className="stack" style={{ gap: 18 }} onSubmit={e => {
        e.preventDefault()
        const plan = (e.nativeEvent as SubmitEvent).submitter?.id === 'plan-it'
        run(async () => { const p = await save(x => post<Project>('/projects', { ...body(v), templateId: template?.id ?? null, ...x })); changed(); onClose(); if (plan || window.location.pathname !== '/welcome') nav(plan ? `/assistant?do=plan&project=${p.id}` : template?.phases ? `/plan?project=${p.id}` : `/tasks?project=${p.id}`) /* the welcome page ticks it off and shows the next step */ }, plan || template ? 'Project created.' : 'Project created. Add its first tasks.')
      }}>
        <Field label="Start from">{i => <Select id={i} value={template ? from : ''} onChange={setFrom} options={[{ value: '', label: 'A blank project' }, ...(templates ?? []).map(t => ({ value: t.id, label: t.name, hint: `${t.tasks} task${t.tasks === 1 ? '' : 's'}` }))]} />}</Field>
        {template && <TemplateNote t={template} onGone={() => setFrom('')} />}
        <ProjectFields v={v} set={x => setV(o => ({ ...o, ...x }))} /></form>
    </Modal>
  )
}

export function EditProjectModal({ project, onClose, onSaved }: { project: Project; onClose: () => void; onSaved?: () => void }) {
  const { run, busy } = useAction()
  const save = useSaveProject()
  const [v, setV] = useState<ProjectInput>({ name: project.name, goal: project.goal, color: project.color, leadMemberId: project.leadMemberId ?? '', startDate: project.startDate ?? '', endDate: project.endDate ?? '', hoursBudget: project.hoursBudget?.toString() ?? '', memberIds: project.memberIds, visibility: project.visibility })
  return (
    <Modal title="Edit project" onClose={onClose} guard footer={<><button type="button" className="btn ghost" onClick={onClose}>Cancel</button><button className="btn" form="project-form" disabled={busy || !v.name.trim()}>Save</button></>}>
      <form id="project-form" className="stack" style={{ gap: 18 }} onSubmit={e => { e.preventDefault(); run(async () => { await save(x => put(`/projects/${project.id}`, { ...body(v), ...x })); changed(); onSaved?.(); onClose() }, 'Project saved.') }}>
        <ProjectFields self={project} v={v} set={x => setV(o => ({ ...o, ...x }))} /></form>
    </Modal>
  )
}
