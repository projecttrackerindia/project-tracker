import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { del, patch, post } from '../api'
import { TaskHelper, useAi, type Help } from '../ai'
import { Page } from '../Shell'
import { ago, dueLabel, fmtDate, hrs, STATUS_LABEL, todayIso, useAction, useAuth, useData, useDirectory } from '../lib'
import type { Project, Task, TaskDetail as Detail, TaskStatus, Timer } from '../types'
import { Avatar, ErrorState, Field, Icon, Loading, Modal, Pill, Section } from '../ui'
import { TaskForm } from '../popups'
import { STATUSES } from './Tasks'

export default function TaskDetail() {
  const { id } = useParams()
  const { me } = useAuth()
  const { byId, members } = useDirectory()
  const { data: d, setData, error, loading, reload } = useData<Detail>(`/tasks/${id}`)
  const { data: projects } = useData<Project[]>('/projects')
  const { data: timer, setData: setTimer } = useData<Timer | null>('/timer')
  const { run, busy } = useAction()
  const nav = useNavigate()
  const [editing, setEditing] = useState(false)
  const [logOpen, setLogOpen] = useState(false)
  const [comment, setComment] = useState('')
  const [item, setItem] = useState('')
  const { on: assistant } = useAi()
  const [help, setHelp] = useState<Help | null>(null)

  if (loading && !d) return <Page compact><Loading /></Page>
  if (error || !d) return <Page compact title="Task">{error && <ErrorState error={error} retry={reload} />}</Page>
  const t = d.task
  const due = dueLabel(t)
  const who = byId(t.assigneeMemberId)
  const running = timer?.taskId === t.id

  const update = (body: Record<string, unknown>, msg?: string) => run(async () => {
    const u = await patch<Task>(`/tasks/${t.id}`, body); setData(x => (x ? { ...x, task: u } : x))
  }, msg)

  return (
    <Page compact eyebrow={<Link to={`/tasks?project=${t.projectId}`} style={{ color: '#e5e5e5' }}>{t.key} · {t.projectName}</Link>} title={t.title}
      subtitle={`${STATUS_LABEL[t.status]} · ${who ? who.name : 'No one assigned'} · ${t.dueDate ? 'due ' + fmtDate(t.dueDate) : 'no due date'}`}
      actions={<>
        {running
          ? <button className="btn light" disabled={busy} onClick={() => run(async () => { await post('/timer/stop'); setTimer(null); reload() }, 'Timer stopped and time logged.')}><span className="timer-live"><span className="pulse" /></span>Stop timer</button>
          : <button className="btn light" disabled={busy} onClick={() => run(async () => { setTimer(await post<Timer>('/timer/start', { taskId: t.id })); reload() }, 'Timer started.')}><Icon name="play" />Start timer</button>}
        <button className="btn on-dark-ghost" onClick={() => setLogOpen(true)}><Icon name="clock" />Log time</button>
      </>}>
      <div className="row">
        <div className="stack" style={{ flex: '1.6 1 520px', gap: 16 }}>
          <Section title="Details" white action={d.canEdit && <span className="chips" style={{ gap: 16 }}>{assistant && <button className="link-btn" onClick={() => setHelp('description')}>Improve</button>}<button className="link-btn" onClick={() => setEditing(true)}>Edit</button></span>}>
            {t.description ? <p className="msg-body" style={{ margin: 0 }}>{t.description}</p> : <p className="muted" style={{ margin: 0 }}>No details yet.</p>}
          </Section>

          <Section title={`Checklist ${d.checklist.length ? `${d.checklist.filter(c => c.done).length}/${d.checklist.length}` : ''}`} action={assistant && d.canEdit && <button className="link-btn" onClick={() => setHelp('steps')}>Suggest steps</button>}>
            {d.checklist.map(c => (
              <label key={c.id} className="card" style={{ display: 'flex', gap: 12, alignItems: 'center' }}>
                <input type="checkbox" checked={c.done} disabled={!d.canEdit} style={{ width: 20, height: 20 }}
                  onChange={e => {
                    const done = e.target.checked
                    setData(x => (x ? { ...x, checklist: x.checklist.map(i => (i.id === c.id ? { ...i, done } : i)) } : x))
                    run(async () => { try { await patch(`/checklist/${c.id}`, { done }) } catch (err) { reload(); throw err } })
                  }} />
                <span style={{ flex: 1, textDecoration: c.done ? 'line-through' : undefined, color: c.done ? 'var(--muted)' : undefined }}>{c.text}</span>
                {d.canEdit && <button className="link-btn small" aria-label={`Remove ${c.text}`} onClick={e => { e.preventDefault(); run(async () => { await del(`/checklist/${c.id}`); reload() }) }}>Remove</button>}
              </label>
            ))}
            {d.canEdit && <form style={{ display: 'flex', gap: 8 }} onSubmit={e => { e.preventDefault(); if (!item.trim()) return; run(async () => { await post(`/tasks/${t.id}/checklist`, { text: item }); setItem(''); reload() }) }}>
              <input className="input" value={item} onChange={e => setItem(e.target.value)} placeholder="Add a step" aria-label="Add a checklist step" maxLength={200} />
              <button className="btn" disabled={!item.trim()}>Add</button>
            </form>}
          </Section>

          <Section title="Comments" white action={assistant && d.comments.length > 2 && <button className="link-btn" onClick={() => setHelp('summary')}>Summarise</button>}>
            {d.comments.length === 0 && <p className="muted" style={{ margin: 0 }}>No comments yet. Mention someone with @ and their first name.</p>}
            {d.comments.map(c => { const a = byId(c.authorMemberId); return (
              <div key={c.id} className="msg"><Avatar name={a?.name} color={a?.avatarColor} />
                <div><div><b>{a?.name ?? 'Someone'}</b> <span className="small muted">{ago(c.createdAt)}</span></div><div className="msg-body">{c.body}</div></div></div>
            )})}
            <form className="composer" onSubmit={e => { e.preventDefault(); if (!comment.trim()) return; run(async () => { await post(`/tasks/${t.id}/comments`, { body: comment }); setComment(''); reload() }) }}>
              <textarea value={comment} onChange={e => setComment(e.target.value)} placeholder="Write a comment" aria-label="Write a comment" maxLength={5000} rows={1}
                onKeyDown={e => { if (e.key === 'Enter' && (e.metaKey || e.ctrlKey)) (e.currentTarget.form as HTMLFormElement).requestSubmit() }} />
              <button className="btn small" disabled={!comment.trim() || busy}><Icon name="send" size={16} />Send</button>
            </form>
            <span className="small muted"><Icon name="lock" size={12} /> Comments are encrypted when stored.</span>
          </Section>
        </div>

        <div className="stack" style={{ flex: '1 1 320px', gap: 16 }}>
          <Section title="Status">
            <div className="chips">{STATUSES.map(s => (
              <button key={s} className={'chip' + (t.status === s ? ' on' : '')} disabled={!d.canEdit} aria-pressed={t.status === s}
                onClick={() => update({ status: s as TaskStatus }, s === 'Done' ? 'Marked done. 🎉' : undefined)}>{STATUS_LABEL[s]}</button>))}</div>
            <div className="card stack" style={{ gap: 10 }}>
              <div className="spread"><span className="muted small">Who</span>
                {d.canEdit ? <select className="select" style={{ width: 200, height: 38 }} aria-label="Assignee" value={t.assigneeMemberId ?? ''}
                  onChange={e => update(e.target.value ? { assigneeMemberId: e.target.value } : { clearAssignee: true })}>
                  <option value="">No one</option>{members.map(m => <option key={m.id} value={m.id}>{m.name}</option>)}</select>
                  : <span>{who?.name ?? 'No one'}</span>}</div>
              {d.canEdit && t.assigneeMemberId !== me?.memberId && <button className="link-btn small" style={{ alignSelf: 'flex-end' }} onClick={() => update({ assigneeMemberId: me?.memberId }, 'Assigned to you.')}>Assign to me</button>}
              <div className="spread"><span className="muted small">Due</span>
                {d.canEdit ? <input type="date" className="input" style={{ width: 170, height: 36 }} aria-label="Due date" value={t.dueDate ?? ''}
                  onChange={e => update(e.target.value ? { dueDate: e.target.value } : { clearDueDate: true }, 'Due date saved.')} /> : <Pill tone={due.tone}>{due.text}</Pill>}</div>
              {d.canEdit && t.dueDate && <div style={{ alignSelf: 'flex-end' }}><Pill tone={due.tone}>{due.text}</Pill></div>}
              <div className="spread"><span className="muted small">Start</span><span>{fmtDate(t.startDate)}</span></div>
              <div className="spread"><span className="muted small">Priority</span><span>{t.priority}</span></div>
              <div className="spread"><span className="muted small">Hours</span><span>{hrs(t.loggedHours)}{t.estimateHours ? ` of ${hrs(t.estimateHours)}` : ''}</span></div>
            </div>
          </Section>

          <Section title="Depends on">
            {d.dependencies.length === 0 && <p className="muted small" style={{ margin: 0 }}>Nothing. Add one if this task can't start until another is done.</p>}
            {d.dependencies.map(x => (
              <Link key={x.taskId + x.direction} to={`/tasks/${x.taskId}`} className="card" style={{ display: 'flex', justifyContent: 'space-between', gap: 8 }}>
                <span><span className="small muted">{x.direction === 'NeedsFirst' ? 'Needs first' : 'Waiting on this'} · {x.key}</span><br />{x.title}</span>
                <Pill tone={x.status === 'Done' ? 'mint' : 'yellow'}>{STATUS_LABEL[x.status]}</Pill>
              </Link>
            ))}
            {d.canEdit && <DependencyPicker taskId={t.id} projectId={t.projectId} onAdded={reload} />}
          </Section>

          <Section title="Time logged">
            {d.timeLog.length === 0 && <p className="muted small" style={{ margin: 0 }}>No time yet.</p>}
            {d.timeLog.slice(0, 10).map(l => { const m = byId(l.memberId); return (
              <div key={l.id} className="card" style={{ display: 'flex', justifyContent: 'space-between', gap: 8 }}>
                <span><b>{m?.name.split(' ')[0]}</b> <span className="small muted">{fmtDate(l.date)} · {l.source === 'Timer' ? 'timer' : 'typed in'}</span>{l.note && <div className="small">{l.note}</div>}</span>
                <span style={{ display: 'flex', gap: 8, alignItems: 'center' }}>
                  <Pill tone="lavender">{hrs(l.hours)}</Pill>
                  {l.memberId === me?.memberId && <button className="link-btn small" aria-label={`Remove ${hrs(l.hours)} on ${fmtDate(l.date)}`}
                    onClick={() => { if (confirm(`Remove ${hrs(l.hours)} logged on ${fmtDate(l.date)}?`)) run(async () => { await del(`/time/${l.id}`); reload() }, 'Time removed.') }}>Remove</button>}
                </span>
              </div>
            )})}
          </Section>
          {d.canEdit && <button className="btn ghost" onClick={() => { if (confirm('Delete this task? Hours already logged on it are kept.')) run(async () => { await del(`/tasks/${t.id}`); nav(`/tasks?project=${t.projectId}`) }, 'Task deleted.') }}><Icon name="trash" size={16} />Delete task</button>}
        </div>
      </div>

      {editing && projects && <Modal title="Edit task" onClose={() => setEditing(false)} guard footer={<><button type="button" className="btn ghost" onClick={() => setEditing(false)}>Cancel</button><button className="btn" form="task-form" disabled={busy}>Save changes</button></>}>
        <TaskForm initial={t} projects={projects}
          onSubmit={v => run(async () => {
            const u = await patch<Task>(`/tasks/${t.id}`, { ...v, clearDueDate: !v.dueDate, clearAssignee: !v.assigneeMemberId })
            setData(x => (x ? { ...x, task: u } : x)); setEditing(false)
          }, 'Saved.')} />
      </Modal>}
      {help && <TaskHelper taskId={t.id} help={help} hasDescription={!!t.description} onClose={() => setHelp(null)} onSaved={reload} />}
      {logOpen && <LogTimeModal taskId={t.id} onClose={() => setLogOpen(false)} onSaved={reload} />}
    </Page>
  )
}

function DependencyPicker({ taskId, projectId, onAdded }: { taskId: string; projectId: string; onAdded: () => void }) {
  const { data } = useData<Task[]>(`/tasks?projectId=${projectId}&open=true`)
  const [pick, setPick] = useState('')
  const { run } = useAction()
  const options = (data ?? []).filter(t => t.id !== taskId)
  if (!options.length) return null
  return (
    <form style={{ display: 'flex', gap: 8 }} onSubmit={e => { e.preventDefault(); if (pick) run(async () => { await post(`/tasks/${taskId}/dependencies/${pick}`); setPick(''); onAdded() }) }}>
      <select className="select" value={pick} onChange={e => setPick(e.target.value)} aria-label="Task this depends on">
        <option value="">Pick a task…</option>{options.map(t => <option key={t.id} value={t.id}>{t.key} {t.title}</option>)}
      </select>
      <button className="btn" disabled={!pick}>Add</button>
    </form>
  )
}

export function LogTimeModal({ taskId, onClose, onSaved }: { taskId?: string; onClose: () => void; onSaved: () => void }) {
  const [params] = useSearchParams()
  const [date, setDate] = useState(params.get('date') ?? todayIso())
  const [hours, setHours] = useState('1')
  const [note, setNote] = useState('')
  const [task, setTask] = useState(taskId ?? '')
  const { data: tasks } = useData<Task[]>(taskId ? null : '/tasks?mine=true&open=true')
  const { run, busy } = useAction()
  return (
    <Modal title="Log time" onClose={onClose} footer={<>
      <button className="btn ghost" onClick={onClose}>Cancel</button>
      <button className="btn" disabled={busy || !Number(hours)} onClick={() => run(async () => {
        await post('/time', { taskId: task || null, date, hours: Number(hours), note }); onSaved(); onClose()
      }, `${hours}h logged.`)}>Save</button></>}>
      {!taskId && <Field label="Task">{id => <select id={id} className="select" value={task} onChange={e => setTask(e.target.value)}>
        <option value="">General (no task)</option>{(tasks ?? []).map(t => <option key={t.id} value={t.id}>{t.key} {t.title}</option>)}</select>}</Field>}
      <div className="form-grid">
        <Field label="Day">{id => <input id={id} type="date" className="input" value={date} max={todayIso()} onChange={e => setDate(e.target.value)} />}</Field>
        <Field label="Hours" hint="Quarter hours are fine: 1.25, 2.5">{id => <input id={id} type="number" inputMode="decimal" className="input" min="0.25" max="16" step="0.25" value={hours} onChange={e => setHours(e.target.value)} />}</Field>
      </div>
      <div className="chips">{['0.5', '1', '2', '4', '8'].map(h => <button key={h} type="button" className={'chip' + (hours === h ? ' on' : '')} onClick={() => setHours(h)}>{h}h</button>)}</div>
      <Field label="Note" hint="Optional">{id => <input id={id} className="input" value={note} onChange={e => setNote(e.target.value)} maxLength={300} />}</Field>
    </Modal>
  )
}
