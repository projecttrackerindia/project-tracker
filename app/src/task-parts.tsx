import { closed, GROUPS, priorityName, statusName, statusOf } from './work'
import { useCallback, useId, useMemo, useRef, useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { ApiError, del, get, patch, post, put } from './api'
import { Dot, Menu, Popover, Segmented, Select, useConfirm } from './controls'
import { ago, can, canIn, Cancelled, changed, firstName, fmtDate, hrs, isGuest, todayIso, useAction, useAuth, useData, useDirectory, useToast } from './lib'
import { useShown } from './lists'
import { projectOptions } from './popups'
import type { DeletedTask, Label, Project, Repeat, Task, TaskDetail, TaskEvent, TaskHistory } from './types'
import { Empty, ErrorState, Field, Icon, Loading, Modal, Section } from './ui'

/* Everything around a task that more than one page shows: labels, sub-tasks, repeats, history, deleted tasks, moving. */

/** Saves a change to a task. Finishing one with open sub-tasks asks first; they are never closed along with it. */
export function useSaveTask() {
  const confirm = useConfirm()
  return useCallback(async (id: string, body: Record<string, unknown>) => {
    try { return await patch<Task>(`/tasks/${id}`, body) }
    catch (e) {
      if (!(e instanceof ApiError) || e.code !== 'OPEN_SUBTASKS') throw e
      if (await confirm({ title: 'Finish it anyway?', body: `${e.message} Sub-tasks stay open until someone finishes them.`, confirm: 'Mark done' })) return patch<Task>(`/tasks/${id}`, { ...body, finishAnyway: true })
      throw new Cancelled()
    }
  }, [confirm])
}

/** Brings back a deleted task from the toast. */
export function useUndoDelete() {
  const { run } = useAction()
  const toast = useToast()
  return (id: string) => run(async () => { await post(`/tasks/${id}/restore`); changed(); toast('The task is back.', false, { label: 'Open', to: `/tasks/${id}` }) })
}

/* ---------------- Labels ---------------- */
const COLORS: [string, string][] = [['#CDBEFF', 'Lavender'], ['#8DE5BE', 'Mint'], ['#FFD54A', 'Yellow'], ['#FF8A65', 'Coral'], ['#F7A8D0', 'Pink'], ['#9AD0F5', 'Sky'], ['#D7D7CF', 'Grey'], ['#C5E17A', 'Lime']]
export function useLabels() {
  const { data, setData } = useData<Label[]>('/labels')
  return useMemo(() => { const map = new Map((data ?? []).map(l => [l.id, l])); return { all: data ?? [], of: (ids: string[]) => ids.map(i => map.get(i)).filter(l => !!l), setAll: setData } }, [data, setData])
}
export const LabelChips = ({ labels, max = 3 }: { labels: Label[]; max?: number }) => labels.length === 0 ? null : <span className="labels">
  {labels.slice(0, max).map(l => <span key={l.id} className="label" style={{ background: l.color }}>{l.name}</span>)}
  {labels.length > max && <span className="label more" title={labels.slice(max).map(l => l.name).join(', ')}>+{labels.length - max}</span>}</span>

/** The labels of a task: click to tick, type to find or make one. */
export function LabelPick({ id, taskId, value, onChange }: { id: string; taskId: string; value: string[]; onChange: (ids: string[]) => void }) {
  const btn = useRef<HTMLButtonElement>(null)
  const { me } = useAuth()
  const { all, of, setAll } = useLabels()
  const { run, busy } = useAction()
  const [open, setOpen] = useState(false), [manage, setManage] = useState(false), [q, setQ] = useState('')
  const name = q.trim(), list = all.filter(l => l.name.toLowerCase().includes(name.toLowerCase()))
  const makes = !isGuest(me) && can(me, 'tasks.create') && name.length > 0 && !all.some(l => l.name.toLowerCase() === name.toLowerCase())
  const save = (ids: string[]) => { onChange(ids); run(async () => { try { await put(`/tasks/${taskId}/labels`, { ids }) } catch (e) { onChange(value); throw e } }) }
  const make = () => run(async () => {
    const l = await post<Label>('/labels', { name }); setAll(x => [...(x ?? []), l].sort((a, b) => a.name.localeCompare(b.name))); setQ(''); save([...value, l.id])
  })
  const mine = of(value)
  return <>
    <button ref={btn} id={id} type="button" className="label-btn" aria-haspopup="dialog" aria-expanded={open} onClick={() => setOpen(o => !o)}>{mine.length ? <LabelChips labels={mine} max={10} /> : <span className="muted">Add a label</span>}</button>
    {open && <Popover anchor={btn} onClose={() => { setOpen(false); setQ('') }} width={270} label="Labels">
      <label className="pop-search"><Icon name="search" size={16} /><input autoFocus value={q} onChange={e => setQ(e.target.value)} placeholder="Find or add a label" aria-label="Find or add a label" maxLength={40}
        onKeyDown={e => { if (e.key !== 'Enter' || busy) return; e.preventDefault(); if (makes) make(); else if (list.length === 1) save(value.includes(list[0].id) ? value.filter(x => x !== list[0].id) : [...value, list[0].id]) }} /></label>
      <div className="options" role="group" aria-label="Labels">
        {list.map(l => <label key={l.id} className="option"><input type="checkbox" checked={value.includes(l.id)} onChange={e => save(e.target.checked ? [...value, l.id] : value.filter(x => x !== l.id))} /><Dot color={l.color} /><span className="option-text">{l.name}</span></label>)}
        {!list.length && !makes && <p className="small muted label-none">{all.length ? 'No label like that.' : 'No labels yet. Type a name to add the first.'}</p>}
      </div>
      <div className="menu label-end">
        {makes && <button type="button" disabled={busy} onClick={make}><Icon name="plus" size={17} /><span className="option-text">Add “{name}”</span></button>}
        {all.length > 0 && !isGuest(me) && can(me, 'tasks.edit') && <button type="button" onClick={() => { setOpen(false); setManage(true) }}><Icon name="settings" size={17} /><span className="option-text">Change labels</span></button>}
      </div>
    </Popover>}
    {manage && <ManageLabels onClose={() => setManage(false)} />}
  </>
}

function ManageLabels({ onClose }: { onClose: () => void }) {
  const { all, setAll } = useLabels()
  const [q, setQ] = useState('')
  const [shown, more] = useShown(all.filter(l => l.name.toLowerCase().includes(q.trim().toLowerCase())), 30, q, 'labels')
  return <Modal title="Labels" onClose={onClose} footer={<button type="button" className="btn" onClick={onClose}>Done</button>}>
    <p className="muted flat">One list for the whole workspace. A change here shows on every task.</p>
    {all.length > 5 && <input className="input" value={q} onChange={e => setQ(e.target.value)} placeholder="Find a label" aria-label="Find a label" />}
    <ul className="label-list">{shown.map(l => <LabelRow key={l.id} l={l} onSaved={n => setAll(x => (x ?? []).map(o => (o.id === n.id ? n : o)))} onGone={() => setAll(x => (x ?? []).filter(o => o.id !== l.id))} />)}</ul>{more}
  </Modal>
}
function LabelRow({ l, onSaved, onGone }: { l: Label; onSaved: (l: Label) => void; onGone: () => void }) {
  const [name, setName] = useState(l.name)
  const { run } = useAction()
  const confirm = useConfirm()
  const save = (x: Partial<Label>) => run(async () => { try { onSaved(await put<Label>(`/labels/${l.id}`, { name: l.name, color: l.color, ...x })); changed() } catch (e) { setName(l.name); throw e } })
  return <li>
    <Select small className="label-color" label={`Colour of ${l.name}`} value={l.color} onChange={color => save({ color })} options={COLORS.map(([value, label]) => ({ value, label, icon: <Dot color={value} /> }))} />
    <input className="input" value={name} aria-label={`Name of ${l.name}`} maxLength={40} onChange={e => setName(e.target.value)} onBlur={() => { if (!name.trim()) setName(l.name); else if (name.trim() !== l.name) save({ name: name.trim() }) }} onKeyDown={e => { if (e.key === 'Enter') e.currentTarget.blur() }} />
    <button type="button" className="tiny-btn" aria-label={`Delete ${l.name}`} title="Delete" onClick={async () => { if (await confirm({ title: `Delete the label “${l.name}”?`, body: 'It comes off every task. The tasks stay.', confirm: 'Delete', danger: true })) run(async () => { await del(`/labels/${l.id}`); onGone(); changed() }) }}><Icon name="trash" size={16} /></button>
  </li>
}

/* ---------------- Sub-tasks ---------------- */
export function Subtasks({ d, reload, row }: { d: TaskDetail; reload: () => void; row: (t: Task) => ReactNode }) {
  const [title, setTitle] = useState('')
  const box = useRef<HTMLInputElement>(null)
  const { me } = useAuth()
  const { run } = useAction()
  const list = d.subtasks, done = list.filter(x => x.status === 'Done').length
  const makes = !d.repeat && (d.canEdit || can(me, 'tasks.create'))
  const [shown, more] = useShown(list, 50, '', 'sub-tasks')
  if (d.task.parentTaskId || (!list.length && !makes)) return null
  const add = () => {
    const text = title.trim(); box.current?.focus(); if (!text) return
    setTitle('')
    run(async () => { try { await post('/tasks', { projectId: d.task.projectId, parentTaskId: d.task.id, title: text }); reload() } catch (e) { setTitle(x => x || text); throw e } })
  }
  return (
    <Section title={list.length ? `Sub-tasks ${done}/${list.length}` : 'Sub-tasks'} white>
      {list.length > 0 ? <ul className="subs">{shown.map(row)}</ul> : <p className="muted flat">Split bigger work into tasks with their own person and date.</p>}{more}
      {makes && <form className="inline-add" onSubmit={e => { e.preventDefault(); add() }}>
        <input ref={box} className="input" value={title} onChange={e => setTitle(e.target.value)} placeholder="Add a sub-task" aria-label="Add a sub-task" maxLength={200} enterKeyHint="done" />
        <button className="btn small" disabled={!title.trim()}>Add sub-task</button>
      </form>}
    </Section>
  )
}

/** Puts a task under a bigger one of the same project. */
export function PartOfModal({ t, siblings, onSave, onClose }: { t: Task; siblings: Task[]; onSave: (id: string) => void; onClose: () => void }) {
  const [to, setTo] = useState('')
  const options = siblings.filter(x => x.id !== t.id && !x.parentTaskId && !x.repeats && !closed(x)).map(x => ({ value: x.id, label: x.title, hint: x.key }))
  return <Modal title="Make it a sub-task" size="small" onClose={onClose} footer={<><button type="button" className="btn ghost" onClick={onClose}>Cancel</button><button type="button" className="btn" disabled={!to} onClick={() => { onSave(to); onClose() }}>Save</button></>}>
    {options.length ? <Field label="Part of" hint="Open tasks of the same project.">{id => <Select id={id} search value={to} placeholder="Pick a task" options={options} onChange={setTo} />}</Field> : <p className="muted flat">There is no other open task in this project to put it under.</p>}
  </Modal>
}

/* ---------------- Repeating ---------------- */
const DAYS = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']
const nth = (n: number) => `${n}${n % 10 === 1 && n !== 11 ? 'st' : n % 10 === 2 && n !== 12 ? 'nd' : n % 10 === 3 && n !== 13 ? 'rd' : 'th'}`
const list = (x: string[]) => x.join(', ').replace(/, ([^,]*)$/, ' and $1')
export function repeatText(r: Pick<Repeat, 'every' | 'days' | 'monthDay'>) {
  if (r.every === 'Day') return 'Every work day'
  if (r.every === 'Month') return r.monthDay === 0 ? 'Every month, last work day' : `Every month on the ${nth(r.monthDay)}`
  const on = DAYS.filter((_, i) => r.days & (1 << i))
  return on.length === 7 ? 'Every day of the week' : `Every ${list(on.length > 2 ? on.map(d => d.slice(0, 3)) : on)}`
}
const weekday = (d: string) => (new Date(d + 'T00:00:00').getDay() + 6) % 7
export function RepeatModal({ d, onClose, onSaved }: { d: TaskDetail; onClose: () => void; onSaved: () => void }) {
  const from = d.task.dueDate ?? todayIso(), was = d.repeat
  const [every, setEvery] = useState<Repeat['every']>(was?.every ?? 'Week')
  const [days, setDays] = useState(was?.days || 1 << weekday(from))
  const [monthDay, setMonthDay] = useState(String(was?.every === 'Month' ? was.monthDay : Number(from.slice(8))))
  const [lead, setLead] = useState(String(was?.leadDays ?? 0))
  const { run, busy } = useAction()
  const label = useId()
  const stop = () => run(async () => { await del(`/tasks/${d.task.id}/repeat`); onSaved(); onClose() }, 'It no longer repeats.')
  return (
    <Modal title="Repeat this task" onClose={onClose} footer={<>
      {was && <button type="button" className="btn ghost" style={{ marginRight: 'auto' }} disabled={busy} onClick={stop}>Stop repeating</button>}
      <button type="button" className="btn ghost" onClick={onClose}>Cancel</button>
      <button type="button" className="btn" disabled={busy || (every === 'Week' && !days)} onClick={() => run(async () => {
        const r = await put<Repeat>(`/tasks/${d.task.id}/repeat`, { every, days, monthDay: Number(monthDay), leadDays: Number(lead) }); onSaved(); onClose(); return r
      }, 'Saved. The next one comes by itself.')}>Save</button></>}>
      <div className="stack repeat">
        <Segmented<Repeat['every']> label="How often" value={every} onChange={setEvery} options={[{ value: 'Day', label: 'Every day' }, { value: 'Week', label: 'Every week' }, { value: 'Month', label: 'Every month' }]} />
        {every === 'Week' && <div className="field"><span className="label" id={label}>On these days</span><div className="day-picks" role="group" aria-labelledby={label}>{DAYS.map((n, i) => { const on = !!(days & (1 << i)); return <button key={n} type="button" className={'chip' + (on ? ' on' : '')} aria-pressed={on} aria-label={n} onClick={() => setDays(x => x ^ (1 << i))}>{n.slice(0, 3)}</button> })}</div></div>}
        {every === 'Month' && <Field label="On this day" hint={Number(monthDay) > 28 ? 'In shorter months it comes on their last day.' : undefined}>{id => <Select id={id} value={monthDay} onChange={setMonthDay} search={false} options={[...Array.from({ length: 31 }, (_, i) => ({ value: String(i + 1), label: `The ${nth(i + 1)}` })), { value: '0', label: 'The last work day' }]} />}</Field>}
        {every !== 'Day' && <Field label="Show it">{id => <Select id={id} value={lead} onChange={setLead} options={[['0', 'On the day it is due'], ['1', '1 day before'], ['3', '3 days before'], ['7', '1 week before'], ['14', '2 weeks before']].map(([value, label]) => ({ value, label }))} />}</Field>}
        <div className="repeat-say"><Icon name="repeat" size={18} /><span><b>{repeatText({ every, days, monthDay: Number(monthDay) })}.</b> A date on a day off moves to the next work day. Each new task copies the title, details, steps, labels, person, priority and estimate as they are now.</span></div>
      </div>
    </Modal>
  )
}

/** Deleting one of a series: only this one, or the end of it. */
export function DeleteRepeatModal({ onPick, onClose }: { onPick: (later: boolean) => void; onClose: () => void }) {
  return <Modal title="Delete a repeating task" size="small" onClose={onClose} footer={<><button type="button" className="btn ghost" onClick={() => onPick(false)}>Only this one</button><button type="button" className="btn danger" onClick={() => onPick(true)}>This and all later ones</button></>}>
    <p className="muted flat">Later ones still come if you delete only this one.</p></Modal>
}

/* ---------------- Move to another project ---------------- */
export function MoveModal({ t, onClose, onMoved }: { t: Task; onClose: () => void; onMoved: () => void }) {
  const { me } = useAuth()
  const { data: projects } = useData<Project[]>('/projects')
  const { run, busy } = useAction()
  const toast = useToast()
  const [to, setTo] = useState('')
  const options = projectOptions((projects ?? []).filter(p => p.id !== t.projectId && canIn(me, p, 'tasks.create')))
  const from = projects?.find(p => p.id === t.projectId), stays = from?.visibility === 'Team' && !canIn(me, from, 'projects.edit')
  const goes = [t.subtasksTotal > 0 && `${t.subtasksTotal} sub-task${t.subtasksTotal === 1 ? '' : 's'}`, !!t.loggedHours && `${hrs(t.loggedHours)} of logged time`, t.repeats && 'its repeats'].filter(x => !!x) as string[]
  return <Modal title="Move to another project" size="small" onClose={onClose} footer={<><button type="button" className="btn ghost" onClick={onClose}>Cancel</button>
    <button type="button" className="btn" disabled={!to || busy || stays} onClick={() => run(async () => {
      const r = await post<{ task: Task; assigneeCleared: boolean }>(`/tasks/${t.id}/move`, { projectId: to }); changed(); onMoved(); onClose()
      toast(`Moved to ${r.task.projectName}. It is ${r.task.key} now.${r.assigneeCleared ? " Someone on it isn't on that team, so it needs a new person." : ''}`)
    })}>Move</button></>}>
    {stays ? <p className="muted flat">Only its team can see {t.projectName}. Ask the project lead or an admin to move this task.</p> : projects && !options.length ? <p className="muted flat">There is no other project you can add tasks to.</p> : <Field label="Project">{id => <Select id={id} value={to} placeholder="Pick a project" options={options} onChange={setTo} />}</Field>}
    {!stays && <p className="muted flat small">{goes.length ? `This goes along: ${list(goes)}. ` : ''}It gets a new number. Links to it keep working.</p>}
  </Modal>
}

/* ---------------- History ---------------- */
export function History({ taskId, version }: { taskId: string; /** Changes when the task did, to read it again. */ version: string }) {
  const [open, setOpen] = useState(false)
  return <Section title="History" white action={<button type="button" className="text-btn" aria-expanded={open} onClick={() => setOpen(o => !o)}>{open ? 'Hide' : 'Show'}</button>}>
    {open && <HistoryList taskId={taskId} version={version} />}</Section>
}
function HistoryList({ taskId, version }: { taskId: string; version: string }) {
  const { data, setData, error, reload } = useData<TaskHistory>(`/tasks/${taskId}/history`, [version])
  const { byId } = useDirectory()
  const { run, busy } = useAction()
  if (!data) return error ? <ErrorState error={error} retry={reload} /> : <Loading rows={1} />
  const who = (id: string | null) => (id ? byId(id)?.name ?? 'Someone who left' : 'The app')
  const more = () => run(async () => { const x = await get<TaskHistory>(`/tasks/${taskId}/history?before=${data.items[data.items.length - 1].id}`); setData(o => o && { ...x, items: [...o.items, ...x.items] }) })
  return <><ul className="hist">
    {data.items.map(e => <li key={e.id}><span><b>{who(e.memberId)}</b> {say(e, id => firstName(byId(id)?.name) || 'someone who left')}</span><span className="small muted">{ago(e.at)}</span></li>)}
    {!data.more && <li><span><b>{who(data.createdByMemberId)}</b> created the task</span><span className="small muted">{ago(data.createdAt)}</span></li>}
  </ul>{data.more && <button type="button" className="text-btn start" disabled={busy} onClick={more}>Show older</button>}</>
}
const FIELD: Record<string, string> = { startDate: 'start date', dueDate: 'due date', estimate: 'estimate', priority: 'priority' }
/** The built-in ones come by key, the workspace's own by name. */
const word = (v: string) => (GROUPS.some(g => g.key === v) ? statusOf(v).name : v)
function say(e: TaskEvent, name: (id: string) => string) {
  const { field, old, new: now } = e
  switch (field) {
    case 'title': return `renamed it from “${old}” to “${now}”`
    case 'description': return now ? (old ? 'changed the details' : 'added details') : 'removed the details'
    case 'status': return `moved it from ${word(old)} to ${word(now)}`
    case 'priority': return `changed the priority from ${priorityName(old)} to ${priorityName(now)}`
    case 'assignee': return !now ? `took ${name(old)} off it` : old ? `gave it to ${name(now)} instead of ${name(old)}` : `gave it to ${name(now)}`
    case 'project': return `moved it from ${old} to ${now}`
    case 'parent': return now ? `made it part of “${now}”` : `took it out of “${old}”`
    case 'repeat': return now ? 'made it repeat' : 'stopped it repeating'
    case 'deleted': return now ? 'deleted it' : 'brought it back'
    case 'labels': return now ? (old ? `changed the labels from ${old} to ${now}` : `added the label${now.includes(',') ? 's' : ''} ${now}`) : `removed the label${old.includes(',') ? 's' : ''} ${old}`
  }
  const show = (v: string) => (field.endsWith('Date') ? fmtDate(v) : field === 'estimate' ? hrs(Number(v)) : v), f = FIELD[field] ?? field
  return !old ? `set the ${f} to ${show(now)}` : !now ? `removed the ${f} (${show(old)})` : `changed the ${f} from ${show(old)} to ${show(now)}`
}

/* ---------------- Deleted tasks of a project ---------------- */
export function DeletedModal({ project, onClose }: { project: Project; onClose: () => void }) {
  const { data, setData, error, reload } = useData<DeletedTask[]>(`/projects/${project.id}/deleted-tasks`)
  const { byId } = useDirectory()
  const { run, busy } = useAction()
  const [q, setQ] = useState('')
  const [shown, more] = useShown((data ?? []).filter(t => `${t.key} ${t.title}`.toLowerCase().includes(q.trim().toLowerCase())), 50, q, 'deleted tasks')
  return <Modal title="Deleted tasks" onClose={onClose} footer={<button type="button" className="btn" onClick={onClose}>Done</button>}>
    {!data ? error ? <ErrorState error={error} retry={reload} /> : <Loading rows={2} /> : data.length === 0 ? <Empty title="Nothing here">A deleted task stays here for 30 days, with its comments, steps and hours. Then it goes for good.</Empty> : <>
      <p className="muted flat">Kept for 30 days, with their comments, steps and hours.</p>
      {data.length > 5 && <input className="input" value={q} onChange={e => setQ(e.target.value)} placeholder="Find a deleted task" aria-label="Find a deleted task" />}
      <ul className="bin">{shown.map(t => <li key={t.id}><span><b>{t.title}</b><small className="muted">{t.key}{t.subtasks > 0 && ` with ${t.subtasks} sub-task${t.subtasks === 1 ? '' : 's'}`} · {byId(t.deletedByMemberId)?.name ?? 'Someone who left'}, {ago(t.deletedAt)} · {t.daysLeft <= 1 ? 'last day' : `${t.daysLeft} days left`}</small></span>
        {t.canRestore && <button type="button" className="btn ghost small" disabled={busy} aria-label={`Bring back ${t.title}`} onClick={() => run(async () => { await post(`/tasks/${t.id}/restore`); setData(x => x && x.filter(o => o.id !== t.id)); changed() }, 'The task is back.')}>Bring back</button>}</li>)}</ul>{more}</>}
  </Modal>
}

/** One sub-task on the page of the bigger task. */
export function SubRow({ t, who, due, onDone }: { t: Task; who: ReactNode; due: ReactNode; onDone: (done: boolean) => void }) {
  return <li className={t.status === 'Done' ? 'done' : ''}>
    <input type="checkbox" checked={t.status === 'Done'} disabled={!t.canEdit} aria-label={`Mark ${t.title} done`} onChange={e => onDone(e.target.checked)} />
    <Link to={`/tasks/${t.id}`}><span>{t.title}</span><small>{t.key}{t.statusKey !== 'ToDo' && t.status !== 'Done' && ` · ${statusName(t)}`}{!!t.loggedHours && ` · ${hrs(t.loggedHours)}`}</small></Link>
    {due}{who}</li>
}

/** What else a comment's writer, or the lead, can do with it. */
export const CommentMenu = ({ mine, onEdit, onDelete }: { mine: boolean; onEdit: () => void; onDelete: () => void }) =>
  <Menu className="tiny-btn" button={<Icon name="more" size={16} />} label="More for this comment" items={[mine && { label: 'Edit', icon: 'edit', onClick: onEdit }, { label: 'Delete', icon: 'trash', danger: true, onClick: onDelete }]} />
