import { useEffect, useId, useMemo, useRef, useState, type ReactNode } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { del, patch, post } from '../api'
import { TaskHelper, useAi, type Help } from '../ai'
import { DatePicker, Dot, Menu, NumberField, Select, useConfirm } from '../controls'
import { addDays, ago, changed, dueLabel, firstName, fmtDate, hrs, todayIso, useAction, useAuth, useData, useDirectory, useToast } from '../lib'
import { TaskFiles } from '../files/TaskFiles'
import { Page } from '../Shell'
import { Face } from '../presence'
import { CommentMenu, DeleteRepeatModal, History, LabelChips, LabelPick, MoveModal, PartOfModal, RepeatModal, repeatText, SubRow, Subtasks, useLabels, useSaveTask, useUndoDelete } from '../task-parts'
import type { Priority, Task, TaskDetail as Detail, Timer } from '../types'
import { closed, groupName, moved, priorityName, priorityOptions, StatusDot, statuses, statusName, statusOptions } from '../work'
import { Avatar, Empty, ErrorState, Field, Icon, Modal, Pill, Section } from '../ui'
import { DuePick, inOrder, useAssignees } from './Tasks'
import { planOf, StageLine } from '../stages'
import { NotJoined } from '../not-joined'

/** A new page for each task, so nothing typed for one task shows up on the next. */
export default function TaskDetail() {
  const { id } = useParams()
  return <TaskPage key={id} id={id!} />
}

function TaskPage({ id }: { id: string }) {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const { data: d, setData, error, reload } = useData<Detail>(`/tasks/${id}`)
  const { data: siblings } = useData<Task[]>(d ? `/tasks?projectId=${d.task.projectId}` : null)
  const { data: timer, setData: setTimer } = useData<Timer | null>('/timer')
  const { on: assistant } = useAi()
  const { run, busy } = useAction()
  const people = useAssignees()
  const confirm = useConfirm()
  const nav = useNavigate()
  const [editing, setEditing] = useState(false)
  const [logOpen, setLogOpen] = useState(false)
  const [help, setHelp] = useState<Help | null>(null)
  const [ask, setAsk] = useState<'repeat' | 'move' | 'part' | 'delete' | null>(null)
  const save = useSaveTask(), undo = useUndoDelete(), toast = useToast()
  const [saved, setSaved] = useState(false)
  const turn = useRef(0)
  const main = useRef<HTMLDivElement>(null)
  useEffect(() => { if (saved) { const t = setTimeout(() => setSaved(false), 2500); return () => clearTimeout(t) } }, [saved])

  const order = useMemo(() => { const at = statuses().map(s => s.key); return [...(siblings ?? [])].sort((a, b) => at.indexOf(a.statusKey) - at.indexOf(b.statusKey) || inOrder(a, b)) }, [siblings])
  if (!d) return <Page back={{ to: '/tasks', label: 'Tasks' }} title={error ? 'Task' : undefined} subtitle={'\u00a0'}>
    {error?.status === 404 ? <Empty title="This task isn't here any more" action={<Link to="/tasks" className="btn">All tasks</Link>}>It may have been deleted. Deleted tasks are kept for 30 days in the project's menu.</Empty> : error ? <ErrorState error={error} retry={reload} />
      : <div className="task-page" aria-busy="true" aria-label="Loading"><div className="stack"><div className="skeleton" /><div className="skeleton" style={{ minHeight: 180 }} /></div><div className="skeleton" style={{ minHeight: 440 }} /></div>}</Page>
  const t = d.task, can = d.canEdit, due = dueLabel(t), who = byId(t.assigneeMemberId)
  const running = timer?.taskId === t.id, mine = t.assigneeMemberId === me?.memberId
  const at = order.findIndex(x => x.id === t.id), before = order[at - 1], after = at >= 0 ? order[at + 1] : undefined

  /** Shows the change at once, saves it, and puts it back if the server says no. */
  const update = async (body: Record<string, unknown>, look: Partial<Task> = {}) => {
    if (t.repeats && ['title', 'description', 'assigneeMemberId', 'clearAssignee', 'priority', 'estimateHours'].some(k => k in body)
      && await confirm({ title: 'Change later ones too?', body: 'This task repeats. The ones still to come can get this change as well.', confirm: 'This and later ones', cancel: 'Only this one' })) body = { ...body, alsoLater: true }
    const n = ++turn.current
    return run(async () => {
      setData(x => (x ? { ...x, task: { ...x.task, ...look } } : x)); setSaved(false)
      try { const u = await save(t.id, body); if (n === turn.current) setData(x => (x ? { ...x, task: u } : x)); setSaved(true); return true }
      catch (e) { setData(x => (x ? { ...x, task: t } : x)); throw e }
    })
  }
  const setStatus = (key: string) => update({ status: key }, moved(d.task, key))
  const start = () => run(async () => { setTimer(await post<Timer>('/timer/start', { taskId: t.id })); reload() }, timer && !running ? `Timer started. The one on “${timer.taskTitle}” was stopped and saved.` : 'Timer started.')
  const stop = () => run(async () => { await post('/timer/stop'); setTimer(null); reload() }, 'Timer stopped and time logged.')
  const remove = (later = false) => run(async () => {
    await del(`/tasks/${t.id}${later ? '?later=true' : ''}`); nav(t.parentTaskId ? `/tasks/${t.parentTaskId}` : `/tasks?project=${t.projectId}`, { replace: true }); changed()
    toast(t.subtasksTotal ? 'Task and its sub-tasks deleted.' : 'Task deleted.', false, { label: 'Undo', onClick: () => undo(t.id) })
  })
  const copy = () => run(async () => { const c = await post<Task>(`/tasks/${t.id}/duplicate`); changed(); toast('Copied.', false, { label: 'Open the copy', to: `/tasks/${c.id}` }) })
  const sub = (x: Task, body: Record<string, unknown>, look: Partial<Task>) => run(async () => {
    const put = (n: Task) => setData(o => o && { ...o, subtasks: o.subtasks.map(y => (y.id === x.id ? n : y)) })
    put({ ...x, ...look }); try { put(await save(x.id, body)); reload() } catch (e) { put(x); throw e }
  })

  return (
    <Page back={{ to: `/tasks?project=${t.projectId}`, label: t.projectName }} title={t.title}
      subtitle={`${t.key} · ${statusName(t)} · ${who ? who.name : 'No one yet'}${t.dueDate ? ` · due ${fmtDate(t.dueDate)}` : ''}`}
      actions={<>
        {running
          ? <button type="button" className="btn light timer-btn" disabled={busy} onClick={stop}><span className="timer-live"><span className="pulse" /></span>Stop timer</button>
          : <button type="button" className="btn light timer-btn" disabled={busy} onClick={start}><Icon name="play" />Start timer</button>}
        <button type="button" className="btn on-dark-ghost" onClick={() => setLogOpen(true)}><Icon name="clock" />Log time</button>
        <Menu className="icon-btn big" button={<Icon name="more" />} label="More for this task" items={[
          can && { label: 'Edit title and details', icon: 'edit', onClick: () => setEditing(true) },
          can && !mine && { label: 'Assign to me', icon: 'user', onClick: () => update({ assigneeMemberId: me?.memberId }, { assigneeMemberId: me?.memberId ?? null }) },
          { label: 'See it on the board', icon: 'board', to: `/board?project=${t.projectId}` },
          { label: 'Project chat', icon: 'chat', to: `/messages?p=${t.projectId}` },
          can && !t.parentTaskId && !d.subtasks.length && { label: d.repeat ? 'Change the repeat' : 'Repeat', icon: 'repeat', onClick: () => setAsk('repeat') },
          can && !t.parentTaskId && !d.subtasks.length && !t.repeats && { label: 'Make it a sub-task', icon: 'under', onClick: () => setAsk('part') },
          { label: 'Duplicate', icon: 'copy', onClick: copy },
          can && { label: 'Move to another project', icon: 'folder', onClick: () => setAsk('move') },
          d.canDelete && { label: 'Delete task', icon: 'trash', danger: true, onClick: () => (t.repeats ? setAsk('delete') : remove()) },
        ]} />
        <span className="step-links hide-phone">
          {before ? <Link to={`/tasks/${before.id}`} className="icon-btn big" aria-label="Previous task" title={`Previous: ${before.title}`}><Icon name="left" /></Link> : <span className="icon-btn big off" aria-hidden="true"><Icon name="left" /></span>}
          {after ? <Link to={`/tasks/${after.id}`} className="icon-btn big" aria-label="Next task" title={`Next: ${after.title}`}><Icon name="right" /></Link> : <span className="icon-btn big off" aria-hidden="true"><Icon name="right" /></span>}
        </span>
      </>}>
      <div className="task-page">
        <div className="stack task-main" ref={main}>
          <Section title="Details" white action={can && !editing && <span className="sec-links">{assistant && <button type="button" className="text-btn" onClick={() => setHelp('description')}><Icon name="spark" size={15} />Improve</button>}<button type="button" className="text-btn" onClick={() => setEditing(true)}><Icon name="edit" size={15} />Edit</button></span>}>
            {editing ? <EditText t={t} onClose={() => setEditing(false)} onSave={v => update(v).then(ok => { if (ok) setEditing(false) })} busy={busy} />
              : t.description ? <p className="msg-body flat"><Links text={t.description} /></p>
                : can ? <button type="button" className="add-text" onClick={() => setEditing(true)}>Add details, links or notes</button> : <p className="muted flat">No details yet.</p>}
          </Section>
          <Checklist d={d} setData={setData} reload={reload} action={assistant && can && <button type="button" className="text-btn" onClick={() => setHelp('steps')}><Icon name="spark" size={15} />Suggest steps</button>} />
          <Subtasks d={d} reload={reload} row={x => <SubRow key={x.id} t={x} onDone={done => sub(x, { status: done ? 'Done' : 'ToDo' }, moved(x, done ? 'Done' : 'ToDo'))}
            due={<DuePick t={x} can={x.canEdit} onChange={v => sub(x, v ? { dueDate: v } : { clearDueDate: true }, { dueDate: v || null, isLate: !!v && v < todayIso() })} />}
            who={x.canEdit ? <Select className="pick-who" align="end" label={`Assignee of ${x.title}`} value={x.assigneeMemberId ?? ''} options={people} onChange={v => sub(x, v ? { assigneeMemberId: v } : { clearAssignee: true }, { assigneeMemberId: v || null })} />
              : <span className="pick-who">{byId(x.assigneeMemberId) ? <Avatar name={byId(x.assigneeMemberId)!.name} color={byId(x.assigneeMemberId)!.avatarColor} /> : <span className="no-one" title="No one yet"><Icon name="user" size={13} /></span>}</span>} />} />
          <TaskFiles taskId={t.id} label={t.title} dropRef={main} />
          <Comments d={d} setData={setData} action={assistant && d.comments.length > 2 && <button type="button" className="text-btn" onClick={() => setHelp('summary')}><Icon name="spark" size={15} />Summarise</button>} />
          <TimeLogged d={d} reload={reload} onLog={() => setLogOpen(true)} />
          <History taskId={t.id} version={JSON.stringify([t, d.repeat])} />
        </div>

        <aside className="stack task-side" aria-label="Properties">
          <section className="panel props">
            <div className="spread"><h2>Properties</h2><span className={'saved' + (saved ? ' on' : '')} role="status">{saved && <><Icon name="check" size={14} />Saved</>}</span></div>
            <dl>
              <Prop name="Status">{id => can ? <Select id={id} small value={t.statusKey} onChange={setStatus} options={statusOptions()} /> : <><StatusDot of={t.statusKey} />{statusName(t)}</>}</Prop>
              {d.phases.length > 0 && <Prop name="Phase">{id => can ? <Select id={id} small value={t.phaseId ?? ''} onChange={v => update(v ? { phaseId: v } : { clearPhase: true }, { phaseId: v || null })} options={[{ value: '', label: 'No phase' }, ...d.phases.map(p => ({ value: p.id, label: p.name }))]} /> : d.phases.find(p => p.id === t.phaseId)?.name ?? 'No phase'}</Prop>}
              <Prop name="Assignee">{id => can ? <Select id={id} small value={t.assigneeMemberId ?? ''} options={d.canAssign ? people : people.filter(o => (!o.value && mine) || o.value === me?.memberId || o.value === (t.assigneeMemberId ?? ''))} onChange={v => update(v ? { assigneeMemberId: v } : { clearAssignee: true }, { assigneeMemberId: v || null })} />
                : who ? <><Face id={who.id} name={who.name} color={who.avatarColor} size={24} />{who.name}</> : 'No one yet'}</Prop>
              <Prop name="Priority">{id => can ? <Select id={id} small value={t.priority} onChange={v => update({ priority: v }, { priority: v as Priority })} options={priorityOptions()} /> : priorityName(t.priority)}</Prop>
              <Prop name="Start date">{id => can ? <DatePicker id={id} small value={t.startDate ?? ''} onChange={s => { const late = s && t.dueDate && t.dueDate < s ? { dueDate: s } : {}; update(s ? { startDate: s, ...late } : { clearStartDate: true }, { startDate: s || null, ...late }) }} /> : fmtDate(t.startDate)}</Prop>
              <Prop name="Due date">{id => can ? <DatePicker id={id} small value={t.dueDate ?? ''} min={t.startDate ?? undefined} from={t.startDate ?? undefined} onChange={v => update(v ? { dueDate: v } : { clearDueDate: true }, { dueDate: v || null })} /> : t.dueDate ? fmtDate(t.dueDate) : 'No date'}</Prop>
              {(d.repeat || (can && !t.parentTaskId && !d.subtasks.length)) && <Prop name="Repeat">{id => can ? <button id={id} type="button" className="label-btn" onClick={() => setAsk('repeat')}>{d.repeat ? <><Icon name="repeat" size={15} />{repeatText(d.repeat)}</> : <span className="muted">Doesn't repeat</span>}</button> : repeatText(d.repeat!)}</Prop>}
              <Prop name="Estimate">{id => can ? <Estimate id={id} value={t.estimateHours} onSave={h => update({ estimateHours: h }, { estimateHours: h || null })} /> : t.estimateHours ? hrs(t.estimateHours) : 'None'}</Prop>
              <Prop name="Labels">{id => can ? <LabelPick id={id} taskId={t.id} value={t.labels} onChange={labels => setData(x => x && { ...x, task: { ...x.task, labels } })} /> : <LabelsShown ids={t.labels} />}</Prop>
              {t.parentTaskId && <Prop name="Part of" plain>{() => <><Link to={`/tasks/${t.parentTaskId}`} className="prop-link"><Icon name="under" size={15} />{t.parentTitle}</Link>{can && <button type="button" className="tiny-btn" aria-label="Make it a task of its own" title="Make it a task of its own" onClick={() => update({ clearParent: true }, { parentTaskId: null, parentTitle: null })}><Icon name="x" size={15} /></button>}</>}</Prop>}
              <Prop name="Project" plain>{() => <Link to={`/tasks?project=${t.projectId}`} className="prop-link"><Dot color={t.projectColor} />{t.projectName}</Link>}</Prop>
            </dl>
            {!closed(t) && <NotJoined id={t.assigneeMemberId} />}
            <div className="prop-time">
              <div className="spread"><span>{t.loggedHours !== null && <><b>{hrs(t.loggedHours)}</b> logged{t.estimateHours ? ` of ${hrs(t.estimateHours)}` : ''}{d.hoursWithSubtasks !== null && d.hoursWithSubtasks > t.loggedHours && <span className="muted"> · {hrs(d.hoursWithSubtasks)} with sub-tasks</span>}</>}</span>{!closed(t) && t.dueDate && due.tone !== 'sand' && <Pill tone={due.tone}>{due.text}</Pill>}</div>
              {t.estimateHours && t.loggedHours !== null ? <div className="tline-bar" aria-hidden="true"><span className={t.loggedHours > t.estimateHours ? 'coral' : 'lavender'} style={{ width: `${Math.min(100, (t.loggedHours / t.estimateHours) * 100)}%` }} /></div> : null}
            </div>
            {can && (closed(t) ? <button type="button" className="btn ghost" onClick={() => setStatus('ToDo')}>Open it again</button> : <button type="button" className="btn" onClick={() => setStatus('Done')}><Icon name="check" />Mark done</button>)}
          </section>
          <DependsOn d={d} siblings={siblings ?? []} reload={reload} />
        </aside>
      </div>

      {ask === 'repeat' && <RepeatModal d={d} onClose={() => setAsk(null)} onSaved={reload} />}
      {ask === 'move' && <MoveModal t={t} onClose={() => setAsk(null)} onMoved={reload} />}
      {ask === 'part' && <PartOfModal t={t} siblings={siblings ?? []} onClose={() => setAsk(null)} onSave={v => update({ parentTaskId: v }).then(reload)} />}
      {ask === 'delete' && <DeleteRepeatModal onClose={() => setAsk(null)} onPick={later => { setAsk(null); remove(later) }} />}
      {help && <TaskHelper taskId={t.id} help={help} hasDescription={!!t.description} onClose={() => setHelp(null)} onSaved={reload} />}
      {logOpen && <LogTimeModal taskId={t.id} onClose={() => setLogOpen(false)} onSaved={reload} />}
    </Page>
  )
}

function LabelsShown({ ids }: { ids: string[] }) { const { of } = useLabels(); return ids.length ? <LabelChips labels={of(ids)} max={10} /> : <>None</> }

function Prop({ name, plain, children }: { name: string; plain?: boolean; children: (id: string) => ReactNode }) {
  const id = useId()
  return <div className="prop"><dt>{plain ? name : <label htmlFor={id}>{name}</label>}</dt><dd>{children(id)}</dd></div>
}

/** Saves a moment after the last change, so typing 12.5 is one save. */
function Estimate({ id, value, onSave }: { id: string; value: number | null; onSave: (h: number) => void }) {
  const [text, setText] = useState(value?.toString() ?? '')
  const save = useRef(onSave), was = useRef(value ?? 0)
  useEffect(() => { save.current = onSave })
  useEffect(() => { if ((value ?? 0) !== was.current) { was.current = value ?? 0; setText(value?.toString() ?? '') } }, [value])
  useEffect(() => {
    const h = Number(text) || 0
    if (h === was.current) return
    const t = setTimeout(() => { was.current = h; save.current(h) }, 700)
    return () => clearTimeout(t)
  }, [text])
  return <NumberField id={id} label="Estimate" small value={text} onChange={setText} max={1000} step={0.5} suffix="hours" placeholder="0" />
}

const Links = ({ text }: { text: string }) => <>{text.split(/(https?:\/\/[^\s<>"]+[^\s<>".,;:!?)])/g).map((x, i) => (i % 2 ? <a key={i} href={x} target="_blank" rel="noopener noreferrer">{x}</a> : x))}</>

function EditText({ t, onSave, onClose, busy }: { t: Task; onSave: (v: { title: string; description: string }) => void; onClose: () => void; busy: boolean }) {
  const [title, setTitle] = useState(t.title), [description, setDescription] = useState(t.description)
  return (
    <form className="stack" onSubmit={e => { e.preventDefault(); if (title.trim()) onSave({ title: title.trim(), description }) }} onKeyDown={e => { if (e.key === 'Escape') onClose() }}>
      <Field label="Title">{id => <input id={id} className="input" value={title} onChange={e => setTitle(e.target.value)} maxLength={200} required />}</Field>
      <Field label="Details">{id => <textarea id={id} className="textarea grow" value={description} onChange={e => setDescription(e.target.value)} maxLength={5000} autoFocus />}</Field>
      <div className="form-end"><button type="button" className="btn small ghost" onClick={onClose}>Cancel</button><button className="btn small" disabled={busy || !title.trim()}>Save changes</button></div>
    </form>
  )
}

type SetDetail = React.Dispatch<React.SetStateAction<Detail | null>>
function Checklist({ d, setData, reload, action }: { d: Detail; setData: SetDetail; reload: () => void; action: ReactNode }) {
  const [item, setItem] = useState('')
  const box = useRef<HTMLInputElement>(null)
  const { run } = useAction()
  const done = d.checklist.filter(c => c.done).length, n = d.checklist.length, plan = useMemo(() => planOf(d.checklist), [d.checklist])
  const put = (list: (c: Detail['checklist']) => Detail['checklist']) => setData(x => (x ? { ...x, checklist: list(x.checklist) } : x))
  const add = () => {
    const text = item.trim(); box.current?.focus(); if (!text) return
    setItem('')
    run(async () => { try { const c = await post<Detail['checklist'][0]>(`/tasks/${d.task.id}/checklist`, { text }); put(l => [...l, c]) } catch (e) { setItem(x => x || text); throw e } })
  }
  return (
    <Section title={plan ? `Stages ${done}/${n}` : n ? `Checklist ${done}/${n}` : 'Checklist'} white action={action}>
      {n > 0 && <div className="tline-bar" aria-hidden="true"><span className="mint" style={{ width: `${(done / n) * 100}%` }} /></div>}
      {n > 0 && <ul className={'steps' + (plan ? ' plan' : '')}>{d.checklist.map(c => (
        <li key={c.id} className={c.done ? 'done' : ''}>
          <label><input type="checkbox" checked={c.done} disabled={!d.canEdit} onChange={e => {
            const v = e.target.checked
            put(l => l.map(i => (i.id === c.id ? { ...i, done: v } : i)))
            run(async () => { try { await patch(`/checklist/${c.id}`, { done: v }) } catch (err) { reload(); throw err } })
          }} /><StageLine id={c.id} text={c.text} done={c.done} plan={plan} /></label>
          {d.canEdit && !c.done && !d.task.parentTaskId && !d.repeat && <button type="button" className="tiny-btn" aria-label={`Make “${c.text}” a sub-task`} title="Make this a sub-task" onClick={() => run(async () => { await post('/tasks', { projectId: d.task.projectId, parentTaskId: d.task.id, title: c.text }); await del(`/checklist/${c.id}`); reload() }, 'It is a sub-task now, so it can have a person and a date.')}><Icon name="under" size={15} /></button>}
          {d.canEdit && <button type="button" className="tiny-btn" aria-label={`Remove ${c.text}`} title="Remove" onClick={() => { put(l => l.filter(i => i.id !== c.id)); run(async () => { try { await del(`/checklist/${c.id}`) } catch (err) { reload(); throw err } }) }}><Icon name="x" size={15} /></button>}
        </li>))}</ul>}
      {n === 0 && !d.canEdit && <p className="muted flat">No steps.</p>}
      {d.canEdit && <form className="inline-add" onSubmit={e => { e.preventDefault(); add() }}>
        <input ref={box} className="input" value={item} onChange={e => setItem(e.target.value)} placeholder="Add a step" aria-label="Add a checklist step" maxLength={200} enterKeyHint="done" />
        <button className="btn small" disabled={!item.trim()}>Add</button>
      </form>}
    </Section>
  )
}

function Comments({ d, setData, action }: { d: Detail; setData: SetDetail; action: ReactNode }) {
  const { byId } = useDirectory()
  const { run, busy } = useAction()
  const [text, setText] = useState('')
  const { me } = useAuth()
  const confirm = useConfirm()
  const [fix, setFix] = useState<{ id: string; body: string } | null>(null)
  const put = (list: (c: Detail['comments']) => Detail['comments']) => setData(x => (x ? { ...x, comments: list(x.comments) } : x))
  const saveFix = () => { if (!fix?.body.trim() || busy) return; run(async () => { const c = await patch<Detail['comments'][0]>(`/comments/${fix.id}`, { body: fix.body }); put(l => l.map(x => (x.id === c.id ? c : x))); setFix(null) }) }
  const drop = async (id: string) => { if (await confirm({ title: 'Delete this comment?', body: "It can't be brought back.", confirm: 'Delete', danger: true })) run(async () => { await del(`/comments/${id}`); put(l => l.filter(x => x.id !== id)) }, 'Comment deleted.') }
  const send = () => { if (!text.trim() || busy) return; run(async () => { const c = await post<Detail['comments'][0]>(`/tasks/${d.task.id}/comments`, { body: text }); setData(x => (x ? { ...x, comments: [...x.comments, c] } : x)); setText('') }) }
  return (
    <Section title={d.comments.length ? `Comments ${d.comments.length}` : 'Comments'} white action={action}>
      {d.comments.length > 0 && <div className="talk">{d.comments.map(c => { const a = byId(c.authorMemberId); return (
        <div key={c.id} className="said"><Avatar name={a?.name} color={a?.avatarColor} /><div><div><b>{a?.name ?? 'Someone who left'}</b> <span className="small muted">{ago(c.createdAt)}{c.editedAt && ' · edited'}</span></div>
          {fix?.id === c.id ? <form className="stack fix" onSubmit={e => { e.preventDefault(); saveFix() }}><textarea className="textarea short" value={fix.body} aria-label="Change your comment" maxLength={4000} autoFocus onChange={e => setFix({ id: c.id, body: e.target.value })} onKeyDown={e => { if (e.key === 'Escape') setFix(null); if (e.key === 'Enter' && (e.metaKey || e.ctrlKey)) { e.preventDefault(); saveFix() } }} />
            <div className="form-end"><button type="button" className="btn small ghost" onClick={() => setFix(null)}>Cancel</button><button className="btn small" disabled={busy || !fix.body.trim()}>Save</button></div></form>
            : <div className="msg-body"><Links text={c.body} /></div>}</div>
          {c.canDelete && fix?.id !== c.id && <CommentMenu mine={c.authorMemberId === me?.memberId} onEdit={() => setFix({ id: c.id, body: c.body })} onDelete={() => drop(c.id)} />}</div>) })}</div>}
      <form className="composer" onSubmit={e => { e.preventDefault(); send() }}>
        <textarea value={text} onChange={e => setText(e.target.value)} placeholder="Write a comment, or @ and a first name to tell someone" aria-label="Write a comment" maxLength={4000} rows={1} onKeyDown={e => { if (e.key === 'Enter' && (e.metaKey || e.ctrlKey)) { e.preventDefault(); send() } }} />
        <button className="btn small" disabled={!text.trim() || busy}><Icon name="send" size={16} />Send</button>
      </form>
      <span className="small muted foot-note"><Icon name="lock" size={13} />Stored encrypted. The assignee, the person who made the task and anyone you @mention are told.</span>
    </Section>
  )
}

function TimeLogged({ d, reload, onLog }: { d: Detail; reload: () => void; onLog: () => void }) {
  const { byId } = useDirectory()
  const { me } = useAuth()
  const { run } = useAction()
  const confirm = useConfirm()
  const [all, setAll] = useState(false)
  const list = all ? d.timeLog : d.timeLog.slice(0, 5)
  const remove = async (l: Detail['timeLog'][0]) => {
    if (await confirm({ title: `Remove ${hrs(l.hours)} on ${fmtDate(l.date)}?`, body: 'It leaves your timesheet for that week too.', confirm: 'Remove', danger: true })) run(async () => { await del(`/time/${l.id}`); reload() }, 'Time removed.')
  }
  return (
    <Section title="Time logged" white action={<button type="button" className="text-btn" onClick={onLog}><Icon name="plus" size={15} />Add time</button>}>
      {d.timeLog.length === 0 ? <p className="muted flat">{d.task.loggedHours === null ? 'Nothing here for you to see. Hours are only for the people who worked them and their managers.' : 'No time yet.'}</p> : <ul className="log">{list.map(l => { const m = byId(l.memberId); return (
        <li key={l.id}><Avatar name={m?.name} color={m?.avatarColor} size={28} />
          <span className="log-what"><b>{firstName(m?.name) || 'Someone'}</b> <span className="small muted">{fmtDate(l.date)}{l.source === 'Timer' ? ' · timer' : ''}</span>{l.note && <span className="small log-note">{l.note}</span>}</span>
          <b className="log-h">{hrs(l.hours)}</b>
          {l.memberId === me?.memberId ? <button type="button" className="tiny-btn" aria-label={`Remove ${hrs(l.hours)} on ${fmtDate(l.date)}`} title="Remove" onClick={() => remove(l)}><Icon name="x" size={15} /></button> : <span className="tiny-gap" />}
        </li>) })}</ul>}
      {d.timeLog.length > 5 && <button type="button" className="text-btn start" onClick={() => setAll(a => !a)}>{all ? 'Show fewer' : `Show all ${d.timeLog.length}`}</button>}
    </Section>
  )
}

function DependsOn({ d, siblings, reload }: { d: Detail; siblings: Task[]; reload: () => void }) {
  const { run } = useAction()
  const linked = new Set(d.dependencies.map(x => x.taskId))
  const options = siblings.filter(x => x.id !== d.task.id && !closed(x) && !linked.has(x.id)).map(x => ({ value: x.id, label: x.title, hint: x.key }))
  // It waits for something this person can't see: only that is said.
  const elsewhere = d.blocked && !d.dependencies.some(x => x.direction === 'NeedsFirst' && !closed(x))
  if (!d.dependencies.length && !d.canEdit && !elsewhere) return null
  return (
    <Section title="Depends on">
      {elsewhere && <p className="flat"><Pill tone="yellow">Blocked</Pill></p>}
      {d.dependencies.length === 0 && !elsewhere && <p className="muted small flat">Add a task here if this one can't start until that one is done.</p>}
      {d.dependencies.map(x => (
        <div key={x.taskId + x.direction} className="dep">
          <Link to={`/tasks/${x.taskId}`}><span className="small muted">{x.direction === 'NeedsFirst' ? 'Needs first' : 'Waiting on this'} · {x.key}</span><span>{x.title}</span></Link>
          <Pill tone={x.status === 'Done' ? 'mint' : 'yellow'}>{groupName(x.status)}</Pill>
          {d.canEdit && x.direction === 'NeedsFirst' && <button type="button" className="tiny-btn" aria-label={`Stop waiting for ${x.title}`} title="Remove" onClick={() => run(async () => { await del(`/tasks/${d.task.id}/dependencies/${x.taskId}`); reload() })}><Icon name="x" size={15} /></button>}
        </div>))}
      {d.canEdit && options.length > 0 && <Select small search label="Task this depends on" placeholder="Pick a task" value="" options={options} onChange={v => run(async () => { await post(`/tasks/${d.task.id}/dependencies/${v}`); reload() })} />}
    </Section>
  )
}

/* ---------------- Log time, from anywhere ---------------- */
const CHIPS = [['0.5', '30m'], ['1', '1h'], ['2', '2h'], ['4', '4h']]
export function LogTimeModal({ taskId, onClose, onSaved }: { taskId?: string; onClose: () => void; onSaved: () => void }) {
  const [params] = useSearchParams()
  const today = todayIso(), asked = params.get('date')
  const [date, setDate] = useState(asked && /^\d{4}-\d\d-\d\d$/.test(asked) && asked <= today ? asked : today)
  const [hours, setHours] = useState('1')
  const [note, setNote] = useState('')
  const [task, setTask] = useState(taskId ?? '')
  const { data: tasks } = useData<Task[]>(taskId ? null : '/tasks?mine=true&open=true')
  const { data: one } = useData<Detail>(taskId ? `/tasks/${taskId}` : null)
  const { run, busy } = useAction()
  const toast = useToast()
  const h = Number(hours) || 0
  const options = [{ value: '', label: 'General (no task)' }, ...[...(tasks ?? [])].sort(inOrder).map(t => ({ value: t.id, label: t.title, hint: `${t.key} · ${t.projectName}`, icon: <Dot color={t.projectColor} /> }))]
  return (
    <Modal title="Log time" onClose={onClose} guard footer={<>
      <button type="button" className="btn ghost" onClick={onClose}>Cancel</button>
      <button className="btn" form="log-form" disabled={busy || h <= 0 || h > 16}>Save</button></>}>
      <form id="log-form" className="stack log-form" onSubmit={e => { e.preventDefault(); run(async () => {
        await post('/time', { taskId: task || null, date, hours: h, note: note.trim() }); toast(`${hrs(h)} logged${date === today ? '' : ` for ${fmtDate(date)}`}.`); changed(); onSaved(); onClose()
      }) }}>
        {taskId ? <div className="log-task"><Dot color={one?.task.projectColor ?? '#ddd'} /><span><b>{one?.task.title ?? ' '}</b><small>{one ? `${one.task.key} · ${one.task.projectName}` : ' '}</small></span></div>
          : <Field label="Task" hint="Your open tasks. Choose General for calls, planning and the like.">{id => <Select id={id} search value={task} onChange={setTask} options={options} />}</Field>}
        <div className="form-grid two">
          <Field label="Hours">{id => <NumberField id={id} value={hours} onChange={setHours} min={0.25} max={16} step={0.25} />}</Field>
          <Field label="Day">{id => <DatePicker id={id} value={date} onChange={setDate} max={today} min={addDays(today, -366)} required />}</Field>
        </div>
        <div className="chips" role="group" aria-label="Quick hours">{CHIPS.map(([v, n]) => <button key={v} type="button" className={'chip' + (hours === v ? ' on' : '')} aria-pressed={hours === v} onClick={() => setHours(v)}>{n}</button>)}</div>
        <Field label="Note" hint="Optional. What did you work on?">{id => <input id={id} className="input" value={note} onChange={e => setNote(e.target.value)} maxLength={300} />}</Field>
      </form>
    </Modal>
  )
}
