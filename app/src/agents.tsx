import { useMemo, useState, type ReactNode } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { patch, post, put } from './api'
import { AiTag, TaskHelper, Thinking, Trouble, useAi, useSuggestion, WeekPanel, type Help } from './ai'
import { Checkbox, DatePicker, Dot, NumberField, Segmented, Select, useConfirm } from './controls'
import { h, useWeekParam, weekLabel } from './hours'
import { can as allowed, changed, firstName, fmtDate, fmtDay, isLead, todayIso, useAction, useAuth, useData, useDirectory } from './lib'
import { projectOptions, useMemberOptions } from './popups'
import type { AiHint, HoursDraft, HoursLine, Me, Project, RiskItem, RiskReport, SplitPart, Task } from './types'
import { Avatar, Empty, Field, Icon, Loading, Pill, Section } from './ui'
import { WeekPicker } from './week'

/* ---------------- Who they are ---------------- */
export type AgentKey = 'day' | 'ask' | 'risks' | 'plan' | 'notes' | 'task' | 'hours' | 'week'
interface Agent { key: AgentKey; name: string; what: string; needs: string; act: string; leads?: boolean }
export const AGENTS: Agent[] = [
  { key: 'day', name: 'Day planner', what: 'Says what to do first today and why, and writes your standup update.', needs: 'Your open tasks', act: 'Start my day' },
  { key: 'risks', name: 'Risk scout', what: 'Finds late, stuck, ownerless and overloaded work, and suggests a fix you can apply.', needs: 'Open tasks you can change', act: 'Look for risks' },
  { key: 'hours', name: 'Timesheet helper', what: 'Drafts your missing hours from your own task activity. You correct and save them.', needs: 'Your tasks and time this week', act: 'Fill missing hours' },
  { key: 'plan', name: 'Project planner', what: 'Turns a goal into tasks with owners, dates and an order.', needs: 'A project and its goal', act: 'Plan a project' },
  { key: 'notes', name: 'Notes to tasks', what: 'Finds the work hidden in meeting notes or a long message.', needs: 'Notes you paste in', act: 'Paste notes' },
  { key: 'task', name: 'Task helper', what: 'Makes a task clearer, breaks it into steps, or sums up its comments.', needs: 'One task', act: 'Pick a task' },
  { key: 'ask', name: 'Ask', what: 'Answers questions about the work, with links to the tasks it used.', needs: 'A question', act: 'Ask a question' },
  { key: 'week', name: 'Weekly writer', what: 'Writes the week in a few lines: what moved, what is stuck, what comes next.', needs: 'A week of work', act: 'Write a summary', leads: true },
]
export const agentsFor = (me: Me | null) => AGENTS.filter(a => (!a.leads || (isLead(me) && allowed(me, 'report.see'))) && (!['plan', 'notes'].includes(a.key) || allowed(me, 'tasks.create')))

const MARKS: Record<AgentKey, [string, ReactNode]> = {
  day: ['#FFE58A', <><path d="M8 33h32" /><path d="M14 33a10 10 0 0 1 20 0" fill="#FFB020" /><path d="M24 11v5M9.5 18.5l3.4 3.4M38.5 18.5l-3.4 3.4M16 39h16" /></>],
  risks: ['#FFC9B8', <><path d="M10 38V14l14-5 14 5v24" fill="#fff" /><circle cx="24" cy="23" r="7" fill="#FF8A65" /><path d="M24 19.5V24M24 27v.2M10 38h28" /></>],
  hours: ['#E1D8FF', <><rect x="9" y="11" width="30" height="27" rx="6" fill="#fff" /><path d="M9 19h30M17 8v6M31 8v6" /><path d="M16 32v-5M24 32v-8M32 32v-3" stroke="#6C4CFF" strokeWidth="4" /></>],
  plan: ['#C5F2DC', <><path d="M14 14h9a5 5 0 0 1 5 5v10a5 5 0 0 0 5 5h1" /><circle cx="13" cy="14" r="5" fill="#fff" /><circle cx="28" cy="24" r="4" fill="#3DBE8B" /><circle cx="36" cy="34" r="5" fill="#fff" /></>],
  notes: ['#F1EADB', <><path d="M12 8h17l7 7v25H12z" fill="#fff" /><path d="M18 18h8M18 25h5" /><path d="m22 32 4 4 9-10" stroke="#C07A12" strokeWidth="3.4" /></>],
  task: ['#D3ECFB', <><rect x="8" y="12" width="26" height="24" rx="6" fill="#fff" /><path d="M14 20h10M14 27h7" /><path d="m27 34 2-7 9.5-9.5 4.5 4.5-9.5 9.5z" fill="#67B7E8" /></>],
  ask: ['#FCD9EC', <><path d="M10 12h28a3 3 0 0 1 3 3v15a3 3 0 0 1-3 3H25l-8 7v-7h-7a3 3 0 0 1-3-3V15a3 3 0 0 1 3-3z" fill="#fff" /><path d="M20 20a4 4 0 1 1 5.6 3.7c-1.1.5-1.6 1.1-1.6 2.3M24 29v.2" stroke="#C23A85" /></>],
  week: ['#E6E6E0', <><path d="M10 37V11h28v26z" fill="#fff" /><path d="M16 18h16M16 24h16M16 30h8" /><path d="M31 41V28l4 3 4-3v13l-4-3z" fill="#8D79E8" /></>],
}
/** Each agent's own little drawing. */
export function AgentMark({ agent, size = 52 }: { agent: AgentKey; size?: number }) {
  const [tint, art] = MARKS[agent]
  return <svg className="agent-mark" width={size} height={size} viewBox="0 0 48 48" fill="none" stroke="#111" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><rect width="48" height="48" rx="15" fill={tint} stroke="none" />{art}</svg>
}

export function Gallery({ href }: { href: (k: AgentKey) => string }) {
  const { me } = useAuth()
  return <ul className="agents">{agentsFor(me).map(a => <li key={a.key}><Link to={href(a.key)} className="agent">
    <span className="agent-top"><AgentMark agent={a.key} /><Icon name="arrow" size={18} /></span>
    <h2>{a.name}</h2><p>{a.what}</p>
    <span className="agent-needs"><span>Needs</span>{a.needs}</span></Link></li>)}</ul>
}

/* ---------------- When it is off ---------------- */
/** What an owner or admin agrees to. The same words here and in Settings. */
export const AiNotice = () => <ul className="plain">
  <li><b>What is sent:</b> what a person types to the assistant, and the projects, tasks, comments, names, job titles, dates away, and that person's own time and time notes needed to answer. Other people's hours only if that person may already see them.</li>
  <li><b>What is never sent:</b> chat messages, files, leave reasons, and the email addresses and phone numbers in people's profiles.</li>
  <li><b>To whom:</b> Anthropic, the company that makes Claude. It does not train its models on this. It normally deletes it within 30 days, and keeps it longer only if it suspects misuse or the law requires it.</li>
  <li><b>Where:</b> outside India. Your data is still stored in India, but these requests leave the country.</li>
  <li><b>What we keep:</b> how many requests each person made and what they cost. Never the questions or the answers.</li>
</ul>

export function AiOff() {
  const { me } = useAuth()
  const { members } = useDirectory()
  const { reload } = useAi()
  const { run, busy } = useAction()
  const nav = useNavigate()
  const can = members.filter(m => m.status === 'Active' && (m.role === 'Owner' || m.role === 'Admin'))
  if (allowed(me, 'workspace.settings')) return <Section title="Turn on AI for your workspace" white>
    <p className="ai-lead">The agents only suggest. A person checks everything before it is saved, and nobody is scored or compared. Please read what happens to your data first.</p>
    <AiNotice />
    <div className="ai-turn-on"><button type="button" className="btn" disabled={busy} onClick={() => run(async () => { await put('/ai/enabled', { enabled: true, understood: true }); reload() }, 'AI is on for your workspace.')}>Turn on</button>
      <span className="small muted">By turning it on you say that you have read this and agree for your workspace. You can turn it off any time in <Link to="/settings/assistant">Settings</Link>.</span></div>
  </Section>
  const write = (id: string) => run(async () => { const c = await post<{ id: string }>('/conversations/direct', { memberId: id }); nav(`/messages?c=${c.id}`) })
  return <Section title="AI is off" white>
    <p className="ai-lead">It hasn't been turned on for your workspace. {can.length === 1 ? 'This person can' : 'These people can'} turn it on:</p>
    <ul className="ai-who">{can.slice(0, 6).map(m => <li key={m.id}><Avatar name={m.name} color={m.avatarColor} size={36} /><b>{m.name}</b><span className="muted small">{m.role}</span><button type="button" className="btn small ghost" disabled={busy} aria-label={`Message ${m.name}`} onClick={() => write(m.id)}>Message</button></li>)}</ul>
  </Section>
}

/* ---------------- On Home ---------------- */
export const hintLink = (x: AiHint) => `/assistant?do=${x.agent}${x.projectId ? `&project=${x.projectId}` : ''}${x.weekStart ? `&week=${x.weekStart}` : ''}`
/** Two or three agents worth opening now. The server picks them by simple rules; no request is spent. */
export function AiForYou() {
  const { me } = useAuth()
  const { status, on } = useAi()
  const { data, error } = useData<AiHint[]>(on && !status?.paused ? '/ai/suggestions' : null)
  const [hidden, setHidden] = useState(() => { try { return localStorage.getItem('pt:ai-later') === '1' } catch { return false } })
  if (status?.available && !on && allowed(me, 'workspace.settings') && !hidden) return <section className="ai-meet" aria-label="AI agents"><AgentMark agent="risks" size={44} /><span><b>AI agents can plan projects, spot risks and draft timesheets</b><small>They are off. You decide after reading what is sent.</small></span>
    <span className="chips"><Link to="/assistant" className="btn small">See what they do</Link><button type="button" className="btn small ghost" onClick={() => { setHidden(true); try { localStorage.setItem('pt:ai-later', '1') } catch { /* hidden for this visit only */ } }}>Not now</button></span></section>
  if (!on || status?.paused || (error && !data) || data?.length === 0) return null
  return <Section title="What can AI do for you now" action={<Link to="/assistant" className="btn ghost small">All AI agents</Link>}>
    <div className="ai-now">{!data ? [0, 1, 2].map(i => <span key={i} className="ai-now-wait" aria-hidden="true" />)
      : data.map(x => <Link key={x.agent} to={hintLink(x)} className="card"><AgentMark agent={x.agent as AgentKey} size={44} /><span><b>{x.title}</b><small>{x.text}</small></span><Icon name="arrow" size={17} /></Link>)}</div>
  </Section>
}

/* ---------------- Risk scout ---------------- */
export function RiskScout({ projectId, setProject }: { projectId: string; setProject: (id: string) => void }) {
  const { data: projects } = useData<Project[]>('/projects')
  const { me } = useAuth()
  const { data, setData, error, busy, ask, stop } = useSuggestion<RiskReport>()
  const [round, setRound] = useState(0)
  const go = () => ask('/risks', { projectId: projectId || null }).then(r => { if (r) setRound(n => n + 1) })
  const counts = data ? ([[data.late, 'late', 'coral'], [data.noOwner, 'without an owner', 'yellow'], [data.overloaded, data.overloaded === 1 ? 'person with too much' : 'people with too much', 'lavender'], [data.stalled, 'not moving', 'sand']] as const).filter(([n]) => n > 0) : []
  if (!projects) return <Loading rows={2} />
  return <>
    <Section title="Where should it look?" white>
      <div className="ai-ask-row">
        <Field label="Project">{id => <Select id={id} value={projectId} options={[{ value: '', label: 'All projects', icon: <Dot color="#D8D8D3" /> }, ...projectOptions(projects)]} onChange={v => { stop(); setData(null); setProject(v) }} />}</Field>
        <button type="button" className="btn" disabled={busy} onClick={go}>{data ? 'Look again' : 'Look for risks'}</button>
      </div>
      <p className="small muted ai-lead">It looks at {allowed(me, 'tasks.edit') ? 'open tasks' : 'the open tasks you can change'}: due dates, owners, how much is due in the next 7 days, and work that hasn't moved for 5 days.</p>
    </Section>
    <div className="ai-out">
      {error && !busy && <Trouble text={error} retry={go} />}
      {busy && <><Thinking what="Looking for work at risk." stop={stop} />{!data && <Waiting />}</>}
      {data && !data.items.length && !busy && <Empty title={counts.length ? 'Nothing it can fix' : 'Nothing looks at risk'}>{counts.length ? 'Some work needs attention, but there was no useful suggestion. Try again, or look at the late tasks yourself.' : 'No late, stuck or ownerless work here, and nobody has too much due this week.'}</Empty>}
      {data && data.items.length > 0 && <Section title="Suggested fixes" action={<AiTag />}>
        <div className={'stack' + (busy ? ' ai-old' : '')}>
          <div className="chips">{counts.map(([n, l, tone]) => <Pill key={l} tone={tone === 'sand' ? 'outline' : tone}>{n} {l}</Pill>)}</div>
          {data.note && <p className="ai-lead">{data.note}</p>}
          {data.items.map(x => <Risk key={x.task.id + round} x={x} />)}
        </div>
      </Section>}
    </div>
  </>
}
const Waiting = () => <div className="ai-wait plain" aria-hidden="true"><i /><i /><i /></div>

type Kind = 'assign' | 'date' | 'split'
/** One task and its fix. The person can change the fix, then applies it with the normal task routes. */
function Risk({ x }: { x: RiskItem }) {
  const { byId } = useDirectory()
  const people = useMemberOptions()
  const confirm = useConfirm()
  const { run, busy } = useAction()
  const [kind, setKind] = useState<Kind>(x.fix?.kind ?? (x.assigneeMemberId ? 'date' : 'assign'))
  const [who, setWho] = useState(x.fix?.assigneeMemberId ?? '')
  const [day, setDay] = useState(x.fix?.dueDate ?? '')
  const [parts, setParts] = useState<SplitPart[]>(x.fix?.parts.length ? x.fix.parts : [{ title: '', hours: null }, { title: '', hours: null }])
  const [done, setDone] = useState('')
  const name = byId(who)?.name ?? '', good = parts.filter(p => p.title.trim()), { key } = x.task
  const ready = kind === 'assign' ? !!who && who !== x.assigneeMemberId : kind === 'date' ? !!day && day !== x.dueDate : good.length > 1
  const label = kind === 'assign' ? (name ? `Give it to ${firstName(name)}` : 'Give it to someone') : kind === 'date' ? (day ? `Move to ${fmtDate(day)}` : 'Set a new date') : `Split into ${good.length || 2}`
  const apply = async () => {
    const owner = byId(x.assigneeMemberId)?.name
    const ok = await confirm(kind === 'assign' ? { title: `Give ${key} to ${name}?`, body: `${owner ? `It moves from ${owner} to ${name}.` : `${name} becomes its owner.`} They get a message about it.`, confirm: 'Give it' }
      : kind === 'date' ? { title: `Move ${key} to ${fmtDate(day)}?`, body: `${x.dueDate ? `It was due on ${fmtDate(x.dueDate)}.` : 'It has no due date now.'} Everyone sees the new date.`, confirm: 'Move it' }
        : { title: `Split ${key} into ${good.length} tasks?`, body: `The new tasks go to ${owner ?? 'no one yet'}. ${key} stays and waits for them.`, confirm: 'Split it' })
    if (!ok) return
    await run(async () => {
      if (kind === 'assign') await patch(`/tasks/${x.task.id}`, { assigneeMemberId: who })
      else if (kind === 'date') await patch(`/tasks/${x.task.id}`, { dueDate: day })
      else {
        const made = await post<Task[]>('/tasks/batch', { projectId: x.projectId, tasks: good.map(p => ({ title: p.title.trim(), description: `Part of ${key} ${x.task.title}`, assigneeMemberId: x.assigneeMemberId, dueDate: x.dueDate && x.dueDate >= todayIso() ? x.dueDate : null, estimateHours: p.hours || null })) })
        // The new tasks exist now, so whatever happens next, pressing again must not add them twice.
        try { for (const t of made) await post(`/tasks/${x.task.id}/dependencies/${t.id}`) }
        catch (e) { setDone(`${made.length} tasks added, but ${key} doesn't wait for all of them yet.`); throw e }
      }
      setDone(kind === 'assign' ? `Given to ${name}.` : kind === 'date' ? `Moved to ${fmtDate(day)}.` : `Split into ${good.length} tasks.`)
    }, 'Done.')
    changed()
  }
  return <article className={'card risk' + (done ? ' done' : '')} aria-label={`${key} ${x.task.title}`}>
    <div className="risk-head"><Link to={`/tasks/${x.task.id}`}><b>{x.task.title}</b></Link><small className="muted">{key} · {x.project}</small></div>
    <div className="chips">{x.signs.map(s => <Pill key={s} tone={/late$/.test(s) ? 'coral' : s === 'No owner' ? 'yellow' : /due in/.test(s) ? 'lavender' : 'outline'}>{s}</Pill>)}</div>
    <p>{x.why}</p>
    {done ? <p className="risk-done" role="status"><Icon name="check" size={16} />{done}</p> : <div className="risk-fix">
      <Segmented<Kind> label={`Fix for ${key}`} value={kind} onChange={setKind} options={[{ value: 'assign', label: 'New owner' }, { value: 'date', label: 'New date' }, { value: 'split', label: 'Split' }]} />
      {kind === 'assign' ? <Select label={`New owner of ${key}`} value={who} placeholder="Pick a person" options={people} onChange={setWho} />
        : kind === 'date' ? <DatePicker label={`New due date of ${key}`} value={day} min={x.startDate && x.startDate > todayIso() ? x.startDate : todayIso()} onChange={setDay} />
          : <div className="risk-parts">{parts.map((p, i) => <div key={i}><input className="input" value={p.title} maxLength={200} placeholder={`Part ${i + 1}`} aria-label={`Part ${i + 1} of ${key}`} onChange={e => setParts(l => l.map((y, n) => (n === i ? { ...y, title: e.target.value } : y)))} />
            <NumberField label={`Hours of part ${i + 1} of ${key}`} value={p.hours?.toString() ?? ''} step={0.5} max={200} placeholder="0" suffix="h" onChange={v => setParts(l => l.map((y, n) => (n === i ? { ...y, hours: v ? Number(v) : null } : y)))} /></div>)}</div>}
      <button type="button" className="btn" disabled={!ready || busy} onClick={apply}>{label}</button>
    </div>}
  </article>
}

/* ---------------- Timesheet helper ---------------- */
type Row = HoursLine & { keep: boolean; text: string; saved?: boolean }
export function HoursHelper() {
  const { weekStart, setWeek } = useWeekParam()
  return <>
    <div className="ai-week-bar"><WeekPicker weekStart={weekStart} onChange={setWeek} /></div>
    <HoursWeek key={weekStart} weekStart={weekStart} />
  </>
}
function HoursWeek({ weekStart }: { weekStart: string }) {
  const { data, setData, error, busy, ask, stop } = useSuggestion<HoursDraft>()
  const [rows, setRows] = useState<Row[]>([])
  const [total, setTotal] = useState(0)
  const { run, busy: saving } = useAction()
  const sheet = `/time?week=${weekStart}`
  const go = () => ask('/hours', { weekStart }).then(r => { if (r) { setTotal(0); setRows(r.lines.map(l => ({ ...l, keep: true, text: String(l.hours) }))) } })
  const up = (i: number, v: Partial<Row>) => setRows(l => l.map((x, n) => (n === i ? { ...x, ...v } : x)))
  const kept = rows.filter(r => r.keep && !r.saved && Number(r.text) > 0), sum = kept.reduce((n, r) => n + Number(r.text), 0)
  const save = () => run(async () => {
    let n = total
    for (const [i, r] of rows.entries()) if (kept.includes(r)) {
      await post('/time', { taskId: r.task.id, date: r.date, hours: Number(r.text), note: r.note })
      n += Number(r.text); up(i, { saved: true }) // so a second try after a lost connection doesn't log it twice
    }
    setTotal(n); setData(null); changed()
  }, 'Hours saved.')
  if (total > 0 && !data && !busy) return <Empty title={`${h(total)} added to ${weekLabel(weekStart)}`} action={<Link to={sheet} className="btn">Open my timesheet</Link>}>Check the week, then send it for approval when it is right.</Empty>
  return <div className="ai-out">
    {!data && !busy && !error && <Section title="Fill in what is missing" white>
      <p className="ai-lead">It compares your logged hours with your planned hours, then drafts the gap from tasks you finished, commented on or had in progress. A day without activity stays empty.</p>
      <button type="button" className="btn ai-go" onClick={go}>Draft my hours</button></Section>}
    {error && !busy && <Trouble text={error} retry={go} />}
    {busy && <><Thinking what="Looking at your task activity." stop={stop} />{!data && <Waiting />}</>}
    {data && !data.gaps.length && !busy && <Empty title="No hours are missing" action={<Link to={sheet} className="btn">Open my timesheet</Link>}>Your hours for {weekLabel(weekStart)} are complete so far.</Empty>}
    {data && data.gaps.length > 0 && !data.lines.length && !busy && <Empty title="Nothing to base hours on" action={<Link to={sheet} className="btn">Type them in</Link>}>{data.note || "Your tasks don't show what you worked on, so it won't guess."}</Empty>}
    {data && data.lines.length > 0 && <Section title="Check your hours" action={<span className="chips ai-head"><AiTag /><button type="button" className="btn small ghost" disabled={busy || saving} onClick={go}>Draft again</button></span>}>
      <div className={'stack' + (busy ? ' ai-old' : '')}>
        <p className="ai-lead">These are guesses from your activity, not a record. Change them to what you really worked. Nothing is saved yet.</p>
        {data.gaps.map(g => { const mine = rows.map((r, i) => ({ r, i })).filter(({ r }) => r.date === g.date), now = mine.filter(({ r }) => r.keep).reduce((n, { r }) => n + (Number(r.text) || 0), 0); return <section key={g.date} className="card hours-day" aria-label={fmtDay(g.date)}>
          <div className="spread"><h3>{fmtDay(g.date)}</h3><span className={'small' + (now > g.missing ? ' over' : ' muted')}>{h(now)} of {h(g.missing)} missing{now > g.missing ? ', more than planned' : ''}</span></div>
          {!mine.length && <p className="muted small flat">Nothing shows work on this day. Add it in your timesheet.</p>}
          {mine.map(({ r, i }) => <div key={i} className={'hours-line' + (r.keep && !r.saved ? '' : ' off')}>
            <Checkbox checked={r.keep} label={`Keep ${r.task.title} on ${fmtDay(r.date)}`} onChange={keep => up(i, { keep })} />
            <span className="hours-task"><Link to={`/tasks/${r.task.id}`}><b>{r.task.title}</b></Link><small className="muted">{r.task.key} · {r.project}</small><small>{r.saved ? 'Saved' : r.because}{!r.sure && !r.saved && <span className="less-sure">Less sure</span>}</small></span>
            <input className="input" value={r.note} maxLength={300} placeholder="Note (optional)" aria-label={`Note for ${r.task.title} on ${fmtDay(r.date)}`} disabled={!r.keep || r.saved} onChange={e => up(i, { note: e.target.value })} />
            <NumberField label={`Hours for ${r.task.title} on ${fmtDay(r.date)}`} value={r.text} max={16} step={0.25} suffix="h" disabled={!r.keep || r.saved} onChange={text => up(i, { text })} />
          </div>)}
        </section> })}
        {data.note && <p className="ai-lead muted">{data.note}</p>}
      </div>
      <div className="draft-bar"><button type="button" className="btn" disabled={saving || busy || !kept.length} onClick={save}>Save {h(sum)}</button><span className="small muted">to your timesheet for {weekLabel(weekStart)}. It isn't sent for approval yet.</span></div>
    </Section>}
  </div>
}

/* ---------------- Task helper and weekly writer ---------------- */
const HELPS: [Help, string, string, string][] = [['description', 'Improve the description', 'So whoever picks it up can start', 'edit'], ['steps', 'Suggest steps', 'A checklist to tick off', 'list'], ['summary', 'Sum up the comments', 'Where it stands and what is open', 'chat']]
export function TaskPick() {
  const { me } = useAuth()
  const { data: tasks, reload } = useData<Task[]>('/tasks?open=true')
  const [id, setId] = useState('')
  const [help, setHelp] = useState<Help | null>(null)
  const options = useMemo(() => (tasks ?? []).filter(t => t.canEdit).sort((a, b) => +(b.assigneeMemberId === me?.memberId) - +(a.assigneeMemberId === me?.memberId) || (a.dueDate ?? '9').localeCompare(b.dueDate ?? '9'))
    .map(t => ({ value: t.id, label: t.title, hint: `${t.key} · ${t.projectName}`, icon: <Dot color={t.projectColor} /> })), [tasks, me])
  const t = tasks?.find(x => x.id === id)
  if (!tasks) return <Loading rows={2} />
  if (!options.length) return <Empty title="No open tasks to help with" action={<Link to="/tasks" className="btn">See all tasks</Link>}>It works on tasks you can change.</Empty>
  return <Section title="Which task?" white>
    <div className="ai-ask-row"><Field label="Task" hint="Yours come first.">{x => <Select id={x} value={id} search placeholder="Pick a task" options={options} onChange={setId} />}</Field>{t && <Link to={`/tasks/${t.id}`} className="btn ghost">Open the task</Link>}</div>
    <div className="ai-now">{HELPS.map(([k, l, d, icon]) => <button key={k} type="button" className="card" disabled={!t} onClick={() => setHelp(k)}><span className="tile-icon"><Icon name={icon} /></span><span><b>{l}</b><small>{d}</small></span></button>)}</div>
    {help && t && <TaskHelper taskId={t.id} help={help} hasDescription={!!t.description} onClose={() => setHelp(null)} onSaved={reload} />}
  </Section>
}
export function WeekWriter() {
  const { weekStart, setWeek } = useWeekParam()
  return <><div className="ai-week-bar"><WeekPicker weekStart={weekStart} onChange={setWeek} /></div><WeekPanel key={weekStart} weekStart={weekStart} bare /></>
}
