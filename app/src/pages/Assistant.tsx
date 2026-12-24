import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import { AGENTS, agentsFor, AiOff, Gallery, HoursHelper, RiskScout, TaskPick, WeekWriter, type AgentKey } from '../agents'
import { AiNote, AiTag, CopyButton, DraftPreview, Linked, TaskLinks, Thinking, Trouble, useAi, useSuggestion } from '../ai'
import { DatePicker, Select } from '../controls'
import { askWho, can, fmtDate, todayIso, useAuth, useData } from '../lib'
import { projectOptions, useCreate } from '../popups'
import { Page } from '../Shell'
import type { AiAnswer, DayPlan, Project, TaskDrafts } from '../types'
import { Empty, Field, Icon, Loading, Section } from '../ui'

const isAgent = (k: string | null): k is AgentKey => AGENTS.some(a => a.key === k)

/** The gallery, or one agent (?do=…). */
export default function Assistant() {
  const { me } = useAuth()
  const { status, on } = useAi()
  const [params, setParams] = useSearchParams()
  const asked = params.get('do'), project = params.get('project') ?? ''
  const agent = isAgent(asked) ? agentsFor(me).find(a => a.key === asked) : undefined
  // An agent that was opened stays as it was left: answers aren't saved, so looking around shouldn't lose them.
  const [opened, setOpened] = useState<AgentKey[]>([])
  if (agent && !opened.includes(agent.key)) setOpened([...opened, agent.key])
  const setProject = (id: string) => setParams(p => { const n = new URLSearchParams(p); if (id) n.set('project', id); else n.delete('project'); return n }, { replace: true })
  const ready = on && !status?.paused && !status?.shareUsed
  const body: Record<AgentKey, () => ReactNode> = {
    day: () => <Day />, ask: () => <Ask />, plan: () => <Drafts notes={false} projectId={project} />, notes: () => <Drafts notes projectId={project} />,
    risks: () => <RiskScout projectId={project} setProject={setProject} />, hours: () => <HoursHelper />, task: () => <TaskPick />, week: () => <WeekWriter />,
  }
  return (
    <Page back={agent ? { to: '/assistant', label: 'AI agents' } : { to: '/', label: 'Home' }} title={agent?.name ?? 'AI agents'} subtitle={agent?.what ?? 'They suggest, you decide. Nothing is saved until you say so.'}>
      {!status ? <Loading rows={2} /> : !status.available ? <Empty title="AI isn't set up yet">The agents will show up here once it is ready.</Empty>
        : !on ? <AiOff />
        : status.paused ? <Empty title="AI is resting">It is paused for now. Everything else works as usual.</Empty>
        : status.shareUsed ? <Empty title="That was this month's share">Your workspace has used its share of the assistant for this month. It starts again on {fmtDate(status.renewsOn)}.</Empty> : null}
      {status?.available && !agent && (ready ? <Gallery href={k => `/assistant?do=${k}`} /> : !on && <section aria-label="What the agents do" className="stack"><h2>What the agents do</h2><Gallery href={() => '/assistant'} /></section>)}
      {ready && opened.map(k => <div key={k} className="ai-tab" hidden={agent?.key !== k}>{body[k]()}</div>)}
      {ready && <AiNote />}
    </Page>
  )
}

function Day() {
  const { data, error, busy, ask, stop } = useSuggestion<DayPlan>()
  const loc = useLocation(), nav = useNavigate()
  const go = () => ask('/day')
  // Came from the "Start my day" button: begin at once, but not again when the page is reloaded.
  const begun = useRef(false)
  useEffect(() => {
    if (!(loc.state as { go?: boolean } | null)?.go || begun.current) return
    begun.current = true
    nav(loc.pathname + loc.search, { replace: true, state: null })
    go()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])
  if (error && !data) return <Trouble text={error} retry={go} />
  if (!data && !busy) return <Section title="Start my day" white style={{ flex: 'none' }}>
    <p className="ai-lead">A short list of what to do first, with the reason for each, and a standup update ready to paste.</p>
    <button className="btn" style={{ alignSelf: 'flex-start' }} onClick={go}><Icon name="sun" />Start my day</button></Section>
  if (data && !data.items.length) return <Empty title="You're clear" action={<Link to="/tasks" className="btn">See all tasks</Link>}>You have no open tasks, so there is nothing to sort.</Empty>
  return <>
    {error && <Trouble text={error} retry={go} />}
    <div className="day-cols">
      <Section title="Do these first" action={data && <span className="chips ai-head"><AiTag /><button type="button" className="btn small ghost" disabled={busy} onClick={go}>{busy ? 'Looking…' : 'Look again'}</button></span>}>
        {!data ? <><Thinking what="Looking at your open tasks." stop={stop} /><div className="ai-wait" aria-hidden="true"><i /><i /></div></>
          : <div className={'stack' + (busy ? ' ai-old' : '')}>{data.items.map((x, i) => <Link key={x.task.id} to={`/tasks/${x.task.id}`} className="list-row day-line"><span className="big-num">{i + 1}</span>
            <span style={{ minWidth: 0 }}><b>{x.task.title}</b><div className="small muted">{x.task.key}</div><p>{x.reason}</p></span></Link>)}</div>}
      </Section>
      {(!data || data.standup) && <Section title="Standup update" white action={data && <CopyButton text={data.standup} />}>
        {data ? <p className={'msg-body' + (busy ? ' ai-old' : '')} style={{ margin: 0 }}>{data.standup}</p> : <div className="ai-wait" aria-hidden="true"><i /></div>}</Section>}
    </div>
  </>
}

const EXAMPLES = ['What is late, and why?', 'Who has room this week?', 'What changed since Monday?', 'Which tasks have no owner?']
function Ask() {
  const [turns, setTurns] = useState<{ q: string; a: AiAnswer }[]>([])
  const [q, setQ] = useState('')
  const [asked, setAsked] = useState('')
  const { error, busy, ask, stop } = useSuggestion<AiAnswer>()
  const box = useRef<HTMLDivElement>(null)
  // Only the answers scroll. The question box stays where it is.
  useLayoutEffect(() => { const b = box.current; if (b) b.scrollTop = asked || turns.length ? b.scrollHeight : 0 }, [asked, turns, error])
  const send = async (text: string) => {
    const question = text.trim()
    if (!question || busy) return
    setAsked(question); setQ('')
    const a = await ask('/ask', { question, before: turns.slice(-3).map(t => ({ question: t.q, answer: t.a.answer })) })
    if (a) { setTurns(t => [...t, { q: question, a }]); setAsked('') }
  }
  return <section className="panel white ask-panel">
    <div className="spread"><h2>Ask about the work</h2>{turns.length > 0 && <button type="button" className="btn small ghost" disabled={busy} onClick={() => { setTurns([]); setAsked('') }}>Start over</button>}</div>
    <div ref={box} className="ask-scroll" tabIndex={0} role="region" aria-label="Answers">
      {turns.length === 0 && !asked ? <div className="ask-empty"><p className="ai-lead">It looks through your projects and tasks and links to what it used. It sees only what you can see.</p>
        <div className="chips">{EXAMPLES.map(x => <button key={x} type="button" className="chip" onClick={() => send(x)}>{x}</button>)}</div></div>
        : <div className="ask-log" aria-live="polite">
          {turns.map((t, i) => <div key={i} className="stack"><p className="ask-q">{t.q}</p><div className="ask-a"><p className="msg-body" style={{ margin: 0 }}><Linked text={t.a.answer} tasks={t.a.tasks} /></p><TaskLinks tasks={t.a.tasks} /></div></div>)}
          {asked && <div className="stack"><p className="ask-q">{asked}</p>{busy ? <Thinking what="Looking through your projects and tasks." stop={stop} /> : error && <Trouble text={error} retry={() => send(asked)} />}</div>}
        </div>}
    </div>
    <form className="composer" onSubmit={e => { e.preventDefault(); send(q) }}>
      <textarea value={q} onChange={e => setQ(e.target.value)} rows={1} maxLength={1000} placeholder="Ask a question" aria-label="Ask a question"
        onKeyDown={e => { if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); send(q) } }} />
      <button className="send-btn" disabled={!q.trim() || busy} aria-label="Send question" title="Send question"><Icon name="send" size={18} /></button>
    </form>
    <span className="small muted">Questions and answers are not saved. They are gone when you leave this page.</span>
  </section>
}

function Drafts({ notes, projectId }: { notes: boolean; projectId: string }) {
  const { data: projects } = useData<Project[]>('/projects')
  const { data, setData, error, busy, ask, stop } = useSuggestion<TaskDrafts>()
  const [pick, setPick] = useState(projectId)
  const [text, setText] = useState<string | null>(null)
  const [finish, setFinish] = useState<string | null>(null)
  const [made, setMade] = useState(0)
  const [round, setRound] = useState(0) // a new set of suggestions starts a new table
  const { me } = useAuth()
  const create = useCreate()
  const below = useRef<HTMLDivElement>(null)
  if (!projects) return <Loading rows={2} />
  if (!projects.length) return <Empty title="Create a project first" action={can(me, 'projects.create') ? <button type="button" className="btn" onClick={create.project}><Icon name="plus" />New project</button> : undefined}>{can(me, 'projects.create') ? 'Tasks live inside projects.' : askWho(me, 'to add you to a project')}</Empty>
  const project = projects.find(p => p.id === pick) ?? (pick ? undefined : projects.length === 1 ? projects[0] : undefined)
  const words = text ?? (notes ? '' : project?.goal ?? '')
  const by = finish ?? project?.endDate ?? ''
  const go = () => { setMade(0); requestAnimationFrame(() => below.current?.scrollIntoView({ block: 'nearest', behavior: 'smooth' })); ask(notes ? '/notes' : '/plan', { projectId: project!.id, text: words, finishDate: notes || by < todayIso() ? null : by }).then(r => { if (r) setRound(n => n + 1) }) }

  if (made > 0 && project) return <Empty title={`${made} task${made === 1 ? '' : 's'} created in ${project.name}`} action={<div className="chips"><Link to={`/tasks?project=${project.id}`} className="btn">See the tasks</Link><button className="btn ghost" onClick={() => { setMade(0); setText(''); setData(null) }}>{notes ? 'Add more notes' : 'Plan something else'}</button></div>}>You can change them like any other task.</Empty>
  return <>
    <Section title={notes ? 'Notes to tasks' : 'Plan a project'} white>
      <form className="plan-form" onSubmit={e => { e.preventDefault(); if (project) go() }}>
        <div className="plan-top">
          <Field label="Project">{id => <Select id={id} value={project?.id ?? ''} placeholder="Pick a project" options={projectOptions(projects)} onChange={v => { setPick(v); setData(null) }} />}</Field>
          {!notes && <Field label="Finish by" hint="Optional">{id => <DatePicker id={id} min={todayIso()} value={by} onChange={setFinish} />}</Field>}
        </div>
        {notes ? <Field label="Meeting notes or a message" hint="Names and days such as Friday are used for owners and due dates.">{id => <textarea id={id} className="textarea" rows={9} required maxLength={20000} value={words} onChange={e => setText(e.target.value)} placeholder={'Karan will send the price list by Friday.\nMeera to test the new form on phones.'} />}</Field>
          : <Field label="What do you want to achieve?" hint="Say what done looks like, and anything that is fixed, such as a launch date or a tool.">{id => <textarea id={id} className="textarea" rows={5} required maxLength={3000} value={words} onChange={e => setText(e.target.value)} placeholder="Let shop owners take orders without internet, on Android first, live before the festival season." />}</Field>}
        <button className="btn" disabled={busy || !project || !words.trim()}>{notes ? 'Find the tasks' : data ? 'Suggest again' : 'Suggest tasks'}</button>
      </form>
    </Section>
    <div ref={below} className="ai-below">
      {error && !busy && <Trouble text={error} retry={project ? go : undefined} />}
      {busy && <><Thinking what={notes ? 'Reading your notes.' : 'Planning the tasks.'} stop={stop} />{!data && <div className="ai-wait plain" aria-hidden="true"><i /><i /><i /></div>}</>}
      {data && project && !error && <div className={busy ? 'ai-old' : ''}>{data.tasks.length ? <DraftPreview key={round} drafts={data} project={project} onCreated={setMade} />
        : <Empty title="No tasks found">{data.note || 'Nothing in these notes looked like work to do.'}</Empty>}</div>}
    </div>
  </>
}
