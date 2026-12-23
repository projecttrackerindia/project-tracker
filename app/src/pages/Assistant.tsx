import { useEffect, useRef, useState } from 'react'
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import { AiNote, CopyButton, DraftPreview, Linked, TaskLinks, Thinking, Trouble, useAi, useSuggestion } from '../ai'
import { Page } from '../Shell'
import { isAdmin, todayIso, useAuth, useData } from '../lib'
import type { AiAnswer, DayPlan, Project, TaskDrafts } from '../types'
import { Empty, Field, Icon, Loading, Section } from '../ui'

const JOBS = [['day', 'Start my day'], ['ask', 'Ask'], ['plan', 'Plan a project'], ['notes', 'Notes to tasks']] as const

export default function Assistant() {
  const { me } = useAuth()
  const { status, on } = useAi()
  const [params, setParams] = useSearchParams()
  const job = JOBS.find(j => j[0] === params.get('do'))?.[0] ?? 'day'
  const project = params.get('project') ?? ''

  return (
    <Page compact eyebrow="Assistant" title="Less typing, more doing." subtitle="It suggests, you decide. Nothing is saved until you say so.">
      {!status ? <Loading rows={2} /> : !status.available ? <Empty title="The assistant isn't set up yet">It will show up here once it is ready.</Empty>
        : !on ? <Empty title="The assistant is off" action={isAdmin(me) ? <Link to="/settings/assistant" className="btn">See what it does and turn it on</Link> : undefined}>
          {isAdmin(me) ? 'It can plan projects, turn notes into tasks and answer questions about the work.' : 'An owner or admin of your workspace can turn it on in Settings.'}</Empty>
        : status.paused ? <Empty title="The assistant is resting">It is paused for now. Everything else works as usual.</Empty>
        : <>
          <div className="chips" role="group" aria-label="What to do">{JOBS.map(([k, l]) => <button key={k} className={'chip' + (job === k ? ' on' : '')} aria-pressed={job === k} onClick={() => setParams({ do: k, ...(project ? { project } : {}) })}>{l}</button>)}</div>
          {job === 'day' ? <Day /> : job === 'ask' ? <Ask /> : <Drafts key={job} notes={job === 'notes'} projectId={project} />}
          <AiNote />
        </>}
    </Page>
  )
}

function Day() {
  const { data, error, busy, ask } = useSuggestion<DayPlan>()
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
  if (busy) return <Thinking what="Looking at your open tasks." />
  if (error) return <Trouble text={error} retry={go} />
  if (!data) return <Section title="Start my day" white>
    <p style={{ margin: 0 }}>A short list of what to do first, with the reason for each, and a standup update ready to paste.</p>
    <button className="btn" style={{ alignSelf: 'flex-start' }} onClick={go}>Start my day</button></Section>
  if (!data.items.length) return <Empty title="You're clear" action={<Link to="/tasks" className="btn">See all tasks</Link>}>You have no open tasks, so there is nothing to sort.</Empty>
  return <div className="row">
    <Section title="Do these first" style={{ flex: '1.6 1 480px' }} action={<button className="link-btn" onClick={go}>Look again</button>}>
      {data.items.map((x, i) => <Link key={x.task.id} to={`/tasks/${x.task.id}`} className="list-row day-line"><span className="big-num" style={{ fontSize: 28 }}>{i + 1}</span>
        <span style={{ minWidth: 0 }}><b>{x.task.title}</b><div className="small muted">{x.task.key}</div><div>{x.reason}</div></span></Link>)}
    </Section>
    {data.standup && <Section title="Standup update" white style={{ flex: '1 1 320px' }} action={<CopyButton text={data.standup} />}><p className="msg-body" style={{ margin: 0 }}>{data.standup}</p></Section>}
  </div>
}

const EXAMPLES = ['What is late, and why?', 'Who has room this week?', 'What changed since Monday?', 'Which tasks have no owner?']
function Ask() {
  const [turns, setTurns] = useState<{ q: string; a: AiAnswer }[]>([])
  const [q, setQ] = useState('')
  const [asked, setAsked] = useState('')
  const { error, busy, ask } = useSuggestion<AiAnswer>()
  const end = useRef<HTMLDivElement>(null)
  useEffect(() => { if (asked || turns.length) end.current?.scrollIntoView({ block: 'nearest' }) }, [asked, turns])
  const send = async (text: string) => {
    const question = text.trim()
    if (!question || busy) return
    setAsked(question); setQ('')
    const a = await ask('/ask', { question, before: turns.slice(-3).map(t => ({ question: t.q, answer: t.a.answer })) })
    if (a) { setTurns(t => [...t, { q: question, a }]); setAsked('') }
  }
  return <Section title="Ask about the work" white action={turns.length > 0 && !busy && <button className="link-btn" onClick={() => { setTurns([]); setAsked('') }}>Start over</button>}>
    {turns.length === 0 && !asked && <><p style={{ margin: 0 }}>It looks through your projects and tasks and links to what it used. It sees only what you can see.</p>
      <div className="chips">{EXAMPLES.map(x => <button key={x} className="chip" onClick={() => send(x)}>{x}</button>)}</div></>}
    <div className="ask-log" aria-live="polite">
      {turns.map((t, i) => <div key={i} className="stack"><p className="ask-q">{t.q}</p><div className="ask-a"><p className="msg-body" style={{ margin: 0 }}><Linked text={t.a.answer} tasks={t.a.tasks} /></p><TaskLinks tasks={t.a.tasks} /></div></div>)}
      {asked && <div className="stack"><p className="ask-q">{asked}</p>{busy ? <Thinking what="Looking through your projects and tasks." /> : error && <Trouble text={error} retry={() => send(asked)} />}</div>}
    </div>
    <form className="composer" onSubmit={e => { e.preventDefault(); send(q) }}>
      <textarea value={q} onChange={e => setQ(e.target.value)} rows={1} maxLength={1000} placeholder="Ask a question" aria-label="Ask a question"
        onKeyDown={e => { if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); send(q) } }} />
      <button className="btn small" disabled={!q.trim() || busy}><Icon name="send" size={16} />Ask</button>
    </form>
    <div ref={end} />
    <span className="small muted">Questions and answers are not saved. They are gone when you leave this page.</span>
  </Section>
}

function Drafts({ notes, projectId }: { notes: boolean; projectId: string }) {
  const { data: projects } = useData<Project[]>('/projects')
  const { data, setData, error, busy, ask } = useSuggestion<TaskDrafts>()
  const [pick, setPick] = useState(projectId)
  const [text, setText] = useState<string | null>(null)
  const [finish, setFinish] = useState<string | null>(null)
  const [made, setMade] = useState(0)
  if (!projects) return <Loading rows={2} />
  if (!projects.length) return <Empty title="Create a project first" action={<Link to="/projects/new" className="btn"><Icon name="plus" />New project</Link>}>Tasks live inside projects.</Empty>
  const project = projects.find(p => p.id === pick) ?? (pick ? undefined : projects.length === 1 ? projects[0] : undefined)
  const words = text ?? (notes ? '' : project?.goal ?? '')
  const by = finish ?? project?.endDate ?? ''
  const go = () => { setMade(0); ask(notes ? '/notes' : '/plan', { projectId: project!.id, text: words, finishDate: notes || by < todayIso() ? null : by }) }

  if (made > 0 && project) return <Empty title={`${made} task${made === 1 ? '' : 's'} created in ${project.name}`} action={<div className="chips"><Link to={`/tasks?project=${project.id}`} className="btn">See the tasks</Link><button className="btn ghost" onClick={() => { setMade(0); setText(''); setData(null) }}>{notes ? 'Add more notes' : 'Plan something else'}</button></div>}>You can change them like any other task.</Empty>
  return <>
    <Section title={notes ? 'Notes to tasks' : 'Plan a project'} white>
      <form className="stack" style={{ gap: 16 }} onSubmit={e => { e.preventDefault(); if (project) go() }}>
        <div className="form-grid">
          <Field label="Project">{id => <select id={id} className="select" required value={project?.id ?? ''} onChange={e => { setPick(e.target.value); setData(null) }}><option value="">Pick a project</option>{projects.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}</select>}</Field>
          {!notes && <Field label="Finish by" hint="Optional">{id => <input id={id} type="date" className="input" min={todayIso()} value={by} onChange={e => setFinish(e.target.value)} />}</Field>}
        </div>
        {notes ? <Field label="Meeting notes or a message" hint="Names and days such as Friday are used for owners and due dates.">{id => <textarea id={id} className="textarea" rows={9} required maxLength={20000} value={words} onChange={e => setText(e.target.value)} placeholder={'Karan will send the price list by Friday.\nMeera to test the new form on phones.'} />}</Field>
          : <Field label="What do you want to achieve?" hint="Say what done looks like, and anything that is fixed, such as a launch date or a tool.">{id => <textarea id={id} className="textarea" rows={5} required maxLength={3000} value={words} onChange={e => setText(e.target.value)} placeholder="Let shop owners take orders without internet, on Android first, live before the festival season." />}</Field>}
        <button className="btn" style={{ alignSelf: 'flex-start' }} disabled={busy || !project || !words.trim()}>{notes ? 'Find the tasks' : data ? 'Suggest again' : 'Suggest tasks'}</button>
      </form>
    </Section>
    {busy ? <Thinking what={notes ? 'Reading your notes.' : 'Planning the tasks.'} /> : error ? <Trouble text={error} retry={project ? go : undefined} /> : data && project && (data.tasks.length
      ? <DraftPreview drafts={data} project={project} onCreated={setMade} /> : <Empty title="No tasks found">{data.note || 'Nothing in these notes looked like work to do.'}</Empty>)}
  </>
}
