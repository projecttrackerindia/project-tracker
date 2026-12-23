import { useState } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { post } from '../api'
import { useAi } from '../ai'
import { Page } from '../Shell'
import { isLead, useAction, useAuth, useData, useDirectory } from '../lib'
import type { Project, Task } from '../types'
import { Avatar, Empty, Field, Icon, Loading } from '../ui'
import { TaskForm } from './Tasks'

export function NewTask() {
  const [params] = useSearchParams()
  const { data: projects, loading } = useData<Project[]>('/projects')
  const { run, busy } = useAction()
  const { me } = useAuth()
  const nav = useNavigate()
  return (
    <Page compact eyebrow="New task" title="What needs doing?" subtitle="Give it an owner and a due date so nothing slips.">
      {loading ? <Loading rows={1} /> : !projects?.length ? (
        <Empty title="Create a project first" action={isLead(me) ? <Link to="/projects/new" className="btn"><Icon name="plus" />New project</Link> : undefined}>
          {isLead(me) ? 'Tasks live inside projects.' : 'Ask a lead or admin to add you to a project.'}
        </Empty>
      ) : (
        <section className="panel white" style={{ maxWidth: 860 }}>
          <TaskForm initial={{ projectId: params.get('project') ?? undefined }} projects={projects} busy={busy} submitLabel="Create task"
            onSubmit={v => run(async () => { const t = await post<Task>('/tasks', v); nav(`/tasks/${t.id}`) }, 'Task created.')} />
        </section>
      )}
    </Page>
  )
}

const COLORS = ['#CDBEFF', '#8DE5BE', '#FFD54A', '#FF8A65', '#F7A8D0', '#9AD0F5']

export function NewProject() {
  const { me } = useAuth()
  const { members } = useDirectory()
  const { run, busy } = useAction()
  const nav = useNavigate()
  const [v, setV] = useState({ name: '', goal: '', color: COLORS[0], leadMemberId: me?.memberId ?? '', startDate: '', endDate: '', hoursBudget: '' })
  const [team, setTeam] = useState<string[]>([])
  const { on: assistant } = useAi()
  const up = (k: keyof typeof v) => (e: React.ChangeEvent<HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement>) => setV(x => ({ ...x, [k]: e.target.value }))

  if (!isLead(me)) return <Page compact title="New project"><Empty title="Only leads and admins can create projects">Ask an admin to make you a lead, or to create the project for you.</Empty></Page>

  return (
    <Page compact eyebrow="New project" title="Start a project" subtitle="A clear goal, a lead, the team and a finish date.">
      <form className="row" onSubmit={e => {
        e.preventDefault()
        const plan = (e.nativeEvent as SubmitEvent).submitter?.id === 'plan-it'
        run(async () => {
          const p = await post<Project>('/projects', { ...v, leadMemberId: v.leadMemberId || null, startDate: v.startDate || null, endDate: v.endDate || null, hoursBudget: v.hoursBudget ? Number(v.hoursBudget) : null, memberIds: team })
          nav(plan ? `/assistant?do=plan&project=${p.id}` : `/tasks?project=${p.id}`)
        }, plan ? 'Project created.' : 'Project created. Add its first tasks.')
      }}>
        <section className="panel white" style={{ flex: '1.5 1 480px' }}>
          <Field label="Project name">{id => <input id={id} className="input" value={v.name} onChange={up('name')} required maxLength={120} autoFocus placeholder="e.g. Mobile app v2" />}</Field>
          <Field label="Goal" hint="One sentence: what does done look like?">{id => <textarea id={id} className="textarea" value={v.goal} onChange={up('goal')} maxLength={300} />}</Field>
          <div className="form-grid">
            <Field label="Start">{id => <input id={id} type="date" className="input" value={v.startDate} onChange={up('startDate')} />}</Field>
            <Field label="Finish by">{id => <input id={id} type="date" className="input" value={v.endDate} onChange={up('endDate')} min={v.startDate || undefined} />}</Field>
            <Field label="Hours budget" hint="We warn the lead at 80%.">{id => <input id={id} type="number" min="1" className="input" value={v.hoursBudget} onChange={up('hoursBudget')} />}</Field>
            <Field label="Lead">{id => <select id={id} className="select" value={v.leadMemberId} onChange={up('leadMemberId')}>{members.map(m => <option key={m.id} value={m.id}>{m.name}</option>)}</select>}</Field>
          </div>
          <div className="field"><span className="label">Colour</span>
            <div className="chips">{COLORS.map(c => <button key={c} type="button" aria-label={`Colour ${c}`} aria-pressed={v.color === c} onClick={() => setV(x => ({ ...x, color: c }))}
              style={{ width: 36, height: 36, borderRadius: 12, background: c, border: v.color === c ? '3px solid var(--ink)' : '1px solid var(--line)', cursor: 'pointer' }} />)}</div></div>
        </section>
        <section className="panel" style={{ flex: '1 1 340px' }}>
          <h2>Team</h2>
          <p className="muted small" style={{ margin: 0 }}>They'll see the project and join its chat. You can add more later.</p>
          <div className="stack" style={{ gap: 8, maxHeight: 360, overflow: 'auto' }}>
            {members.filter(m => m.id !== me?.memberId).map(m => (
              <label key={m.id} className="card" style={{ display: 'flex', gap: 10, alignItems: 'center', cursor: 'pointer' }}>
                <input type="checkbox" checked={team.includes(m.id)} onChange={e => setTeam(t => (e.target.checked ? [...t, m.id] : t.filter(x => x !== m.id)))} style={{ width: 18, height: 18 }} />
                <Avatar name={m.name} color={m.avatarColor} size={30} /><span style={{ flex: 1 }}>{m.name}<div className="small muted">{m.title || m.role}</div></span>
              </label>
            ))}
            {members.length <= 1 && <p className="small muted">No one else yet. <Link to="/settings/team">Invite your team</Link>.</p>}
          </div>
          <button className="btn" style={{ marginTop: 'auto' }} disabled={busy || !v.name.trim()}>Create project</button>
          {assistant && <button className="btn ghost" id="plan-it" disabled={busy || !v.name.trim()}>Create and plan the tasks</button>}
        </section>
      </form>
    </Page>
  )
}
