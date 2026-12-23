import { createContext, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { api, ApiError, patch, post } from './api'
import { Checkbox, DatePicker, NumberField, Select } from './controls'
import { can, changed, STATUS_LABEL, todayIso, useAction, useAuth, useData, useToast } from './lib'
import { useMemberOptions } from './popups'
import type { AiStatus, Project, Task, TaskDraft, TaskDrafts, TaskLink, WeekLine, WeekSummary } from './types'
import { Field, Icon, Modal, Section } from './ui'

/* ---------------- Is it on? ---------------- */
interface AiState { status: AiStatus | null; on: boolean; reload: () => void }
const AiCtx = createContext<AiState>({ status: null, on: false, reload: () => {} })
/** `on` means people may use it here: it is set up, and an owner or admin turned it on. */
export const useAi = () => useContext(AiCtx)
export function AiProvider({ children }: { children: ReactNode }) {
  const { data, reload } = useData<AiStatus>('/ai/status')
  const { me } = useAuth()
  const allowed = can(me, 'ai.use')
  const value = useMemo(() => ({ status: data, on: allowed && !!data?.available && data.enabled, reload }), [allowed, data, reload])
  return <AiCtx.Provider value={value}>{children}</AiCtx.Provider>
}

/** Asks for one suggestion and keeps it on the page only: nothing is stored. The last answer stays until a new one arrives, so the page doesn't jump. */
export function useSuggestion<T>() {
  const [data, setData] = useState<T | null>(null)
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const { reload } = useAi()
  const now = useRef<AbortController | null>(null)
  const ask = async (path: string, body?: unknown): Promise<T | undefined> => {
    now.current?.abort()
    const mine = (now.current = new AbortController())
    setBusy(true); setError('')
    try { const r = await api<T>('/ai' + path, { method: 'POST', json: body ?? {}, signal: mine.signal }); if (now.current === mine) { setData(r); return r } }
    catch (e) { if (now.current === mine) setError(mine.signal.aborted ? 'Stopped. Nothing was changed.' : e instanceof ApiError ? e.message : 'Network problem. Check your connection and try again.') }
    finally { if (now.current === mine) setBusy(false); reload() }
  }
  const stop = () => now.current?.abort()
  return { data, setData, error, busy, ask, stop }
}

/* ---------------- Small parts ---------------- */
/** Shown while an answer is on its way, always with a way out. */
export function Thinking({ what, stop }: { what: string; stop?: () => void }) {
  const [slow, setSlow] = useState(false)
  useEffect(() => { const t = setTimeout(() => setSlow(true), 8000); return () => clearTimeout(t) }, [])
  return <div className="card thinking" role="status"><span className="dots" aria-hidden="true"><i /><i /><i /></span><span>{what}{slow && <span className="small muted"> This can take up to a minute.</span>}</span>{stop && <button type="button" className="btn small ghost ai-stop" onClick={stop}><Icon name="stop" size={14} />Stop</button>}</div>
}
export function Trouble({ text, retry }: { text: string; retry?: () => void }) {
  return <div className="card yellow spread" role="alert"><span style={{ minWidth: 0, flex: '1 1 220px' }}>{text}</span>{retry && <button className="btn small" onClick={retry}>Try again</button>}</div>
}
/** On everything the model wrote, so nobody takes it for a colleague's words. */
export const AiTag = () => <span className="ai-tag"><Icon name="spark" size={13} />AI suggestion</span>
export function CopyButton({ text, label = 'Copy' }: { text: string; label?: string }) {
  const toast = useToast()
  return <button type="button" className="btn small ghost" onClick={() => navigator.clipboard.writeText(text).then(() => toast('Copied.'), () => toast("Your browser didn't allow copying. Select the text instead.", true))}>{label}</button>
}

/** Plain text with task keys turned into links. Only keys the server found in this workspace become links. */
export function Linked({ text, tasks }: { text: string; tasks: TaskLink[] }) {
  return <>{text.split(/\b([A-Z][A-Z0-9]{1,9}-\d{1,6})\b/).map((part, i) => {
    const t = i % 2 ? tasks.find(x => x.key === part) : undefined
    return t ? <Link key={i} to={`/tasks/${t.id}`} title={t.title}>{part}</Link> : part
  })}</>
}
export function TaskLinks({ tasks }: { tasks: TaskLink[] }) {
  if (!tasks.length) return null
  return <div className="ai-links">{tasks.map(t => <Link key={t.id} to={`/tasks/${t.id}`} className="chip"><span className="small muted">{t.key}</span> {t.title} <span className="small muted">· {STATUS_LABEL[t.status]}</span></Link>)}</div>
}

/** Said wherever the assistant is used, in the same words. */
export function AiNote() {
  const { status: s } = useAi()
  return <p className="small muted" style={{ margin: 0 }}>To answer, the assistant sends what you type and the work details it needs to Anthropic, the company behind Claude, where they are processed outside India. Chats, files and leave reasons are never sent. Suggestions can be wrong, so check them.
    {s && <> Your workspace has used {s.used} of {s.allowance} requests this month.</>}</p>
}

/* ---------------- Preview: check, change, then create ---------------- */
const PRIORITIES = ['Low', 'Normal', 'High'].map(x => ({ value: x, label: x }))
type Row = TaskDraft & { keep: boolean }
export function DraftPreview({ drafts, project, onCreated }: { drafts: TaskDrafts; project: Project; onCreated: (n: number) => void }) {
  const people = useMemberOptions('No one yet')
  const [rows, setRows] = useState<Row[]>(() => drafts.tasks.map(t => ({ ...t, keep: true })))
  const { run, busy } = useAction()
  const up = (i: number, v: Partial<Row>) => setRows(r => r.map((x, n) => (n === i ? { ...x, ...v } : x)))
  const kept = rows.filter(r => r.keep)
  const wrong = kept.some(r => !r.title.trim() || (r.startDate && r.dueDate && r.dueDate < r.startDate))
  const create = () => run(async () => {
    const place = new Map<number, number>()
    rows.forEach((r, i) => { if (r.keep) place.set(i, place.size) })
    const tasks = kept.map(r => ({ ...r, keep: undefined, after: r.after.filter(a => place.has(a)).map(a => place.get(a)), estimateHours: r.estimateHours || null }))
    await post<Task[]>('/tasks/batch', { projectId: project.id, tasks })
    changed(); onCreated(tasks.length)
  }, `${kept.length} task${kept.length === 1 ? '' : 's'} created.`)

  return <Section title="Check before you create" action={<span className="chips ai-head"><AiTag /><button type="button" className="btn small ghost" onClick={() => setRows(r => r.map(x => ({ ...x, keep: kept.length < rows.length })))}>{kept.length < rows.length ? 'Select all' : 'Select none'}</button></span>}>
    <p className="muted ai-lead">Nothing exists yet. Change what you like and untick what you don't need.</p>
    {drafts.note && <div className="card lavender">{drafts.note}</div>}
    {rows.map((r, i) => { const late = !!r.startDate && !!r.dueDate && r.dueDate < r.startDate, waits = r.after.filter(a => rows[a]?.keep); return <div key={i} className={'card draft-row' + (r.keep ? '' : ' off')}>
      <div className="draft-head">
        <Checkbox checked={r.keep} onChange={keep => up(i, { keep })} label={`Keep ${r.title || `task ${i + 1}`}`} />
        <span className="muted draft-n" aria-hidden="true">{i + 1}</span>
        <textarea className="textarea" rows={1} value={r.title} maxLength={300} disabled={!r.keep} aria-label={`Title of task ${i + 1}`} onChange={e => up(i, { title: e.target.value })} />
      </div>
      {r.keep && <>
        <textarea className="textarea" rows={2} value={r.description} maxLength={2000} placeholder="Details (optional)" aria-label={`Details of task ${i + 1}`} onChange={e => up(i, { description: e.target.value })} />
        <div className="draft-fields">
          <Field label="Who">{id => <Select id={id} value={r.assigneeMemberId ?? ''} onChange={v => up(i, { assigneeMemberId: v || null })} options={people} />}</Field>
          <Field label="Start">{id => <DatePicker id={id} value={r.startDate ?? ''} placeholder="No date" onChange={v => up(i, { startDate: v || null })} />}</Field>
          <Field label="Due" error={late ? 'This is before the start.' : undefined}>{id => <DatePicker id={id} value={r.dueDate ?? ''} placeholder="No date" min={todayIso()} from={r.startDate ?? undefined} onChange={v => up(i, { dueDate: v || null })} />}</Field>
          <Field label="Hours">{id => <NumberField id={id} min={0} max={1000} step={0.5} placeholder="0" value={r.estimateHours?.toString() ?? ''} onChange={v => up(i, { estimateHours: v ? Number(v) : null })} />}</Field>
          <Field label="Priority">{id => <Select id={id} value={r.priority} onChange={v => up(i, { priority: v as Row['priority'] })} options={PRIORITIES} />}</Field>
        </div>
        {waits.length > 0 && <div className="draft-waits"><span className="muted">Waits for</span>
          {waits.map(a => <button key={a} type="button" className="chip small" aria-label={`Don't wait for ${rows[a].title}`} onClick={() => up(i, { after: r.after.filter(x => x !== a) })}>{a + 1}. {rows[a].title}<Icon name="x" size={14} /></button>)}</div>}
      </>}
    </div> })}
    <div className="draft-bar"><button type="button" className="btn" disabled={busy || !kept.length || wrong} onClick={create}>Create {kept.length} task{kept.length === 1 ? '' : 's'}</button><span className="small muted">in {project.name}. New owners get one message.</span></div>
  </Section>
}

/* ---------------- On a task ---------------- */
export type Help = 'steps' | 'description' | 'summary'
const HELP: Record<Help, { title: string; busy: string; path: string }> = {
  steps: { title: 'Suggested steps', busy: 'Breaking the task into steps.', path: 'checklist' },
  description: { title: 'A clearer description', busy: 'Writing a clearer description.', path: 'description' },
  summary: { title: 'Comments in short', busy: 'Reading the comments.', path: 'summary' },
}
export function TaskHelper({ taskId, help, hasDescription, onClose, onSaved }: { taskId: string; help: Help; hasDescription: boolean; onClose: () => void; onSaved: () => void }) {
  const { data, error, busy: asking, ask, stop } = useSuggestion<{ steps?: string[]; description?: string; summary?: string; decisions?: string[]; open?: string[] }>()
  const [steps, setSteps] = useState<{ text: string; keep: boolean }[]>([])
  const [text, setText] = useState('')
  const { run, busy } = useAction()
  const start = () => ask(`/tasks/${taskId}/${HELP[help].path}`).then(r => { setSteps((r?.steps ?? []).map(s => ({ text: s, keep: true }))); setText(r?.description ?? '') })
  // Once, when the dialog opens. The timer keeps React's double start in development from asking twice.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  useEffect(() => { const t = setTimeout(start, 0); return () => clearTimeout(t) }, [])
  const chosen = steps.filter(s => s.keep && s.text.trim())
  const all = data?.summary ? [data.summary, ...(data.decisions?.length ? ['Decided:', ...data.decisions.map(d => '- ' + d)] : []), ...(data.open?.length ? ['Still open:', ...data.open.map(d => '- ' + d)] : [])].join('\n') : ''
  const save = (fn: () => Promise<unknown>, done: string) => run(async () => { try { await fn(); onClose() } finally { onSaved() } }, done)

  return <Modal title={HELP[help].title} onClose={onClose} footer={data && <>
    <button className="btn ghost" onClick={onClose}>{help === 'summary' ? 'Close' : 'Cancel'}</button>
    {help === 'steps' && <button className="btn" disabled={busy || !chosen.length} onClick={() => save(async () => { for (const s of chosen) await post(`/tasks/${taskId}/checklist`, { text: s.text }) }, 'Steps added.')}>Add {chosen.length} step{chosen.length === 1 ? '' : 's'}</button>}
    {help === 'description' && <button className="btn" disabled={busy || !text.trim()} onClick={() => save(() => patch(`/tasks/${taskId}`, { description: text }), 'Description saved.')}>Use this</button>}
    {help === 'summary' && <button className="btn" disabled={busy} onClick={() => save(() => post(`/tasks/${taskId}/comments`, { body: 'Summary so far\n' + all }), 'Comment added.')}>Add as a comment</button>}
  </>}>
    <div className="helper-box">{error && !asking ? <Trouble text={error} retry={start} /> : asking || !data ? <Thinking what={HELP[help].busy} stop={stop} /> : <>
      <AiTag />
      {help === 'steps' && steps.map((s, i) => <div key={i} className="draft-head">
        <Checkbox checked={s.keep} label={`Keep ${s.text}`} onChange={keep => setSteps(l => l.map((x, n) => (n === i ? { ...x, keep } : x)))} />
        <textarea className="textarea" rows={1} value={s.text} maxLength={200} disabled={!s.keep} aria-label={`Step ${i + 1}`} onChange={e => setSteps(l => l.map((x, n) => (n === i ? { ...x, text: e.target.value } : x)))} /></div>)}
      {help === 'description' && <Field label="New description" hint={hasDescription ? 'This replaces the description that is there now.' : undefined}>{id => <textarea id={id} className="textarea" rows={12} value={text} maxLength={10000} onChange={e => setText(e.target.value)} />}</Field>}
      {help === 'summary' && <><p style={{ margin: 0 }}>{data.summary}</p>
        {!!data.decisions?.length && <div><b>Decided</b><ul className="plain">{data.decisions.map((d, i) => <li key={i}>{d}</li>)}</ul></div>}
        {!!data.open?.length && <div><b>Still open</b><ul className="plain">{data.open.map((d, i) => <li key={i}>{d}</li>)}</ul></div>}
        <span><CopyButton text={all} /></span></>}
    </>}</div>
    <AiNote />
  </Modal>
}

/* ---------------- The week, for leads ---------------- */
const PARTS: [keyof WeekSummary, string, string][] = [['moved', 'What moved', 'mint'], ['stuck', 'What is stuck', 'coral'], ['risks', 'Risks', 'yellow'], ['next', 'Suggested next steps', 'lavender']]
/** `go` starts it at once, for a button elsewhere on the page; `onGone` says it was heard. */
export function WeekPanel({ weekStart, go, onGone, bare }: { weekStart: string; go?: boolean; onGone?: () => void; bare?: boolean }) {
  const { data, error, busy, ask, stop } = useSuggestion<WeekSummary>()
  const box = useRef<HTMLDivElement>(null)
  const start = () => ask(`/week?weekStart=${weekStart}`)
  useEffect(() => {
    if (!go) return
    onGone?.(); box.current?.scrollIntoView({ block: 'start', behavior: 'smooth' })
    if (!busy) start()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [go])
  const line = (l: WeekLine) => `- ${l.text}${l.tasks.length ? ` (${l.tasks.map(t => t.key).join(', ')})` : ''}`
  const text = data ? PARTS.filter(([k]) => data[k].length).map(([k, title]) => `${title}\n${data[k].map(line).join('\n')}`).join('\n\n') : ''
  return <div ref={box} className="ai-week"><Section title="Written summary" white action={data ? <span className="chips ai-head"><AiTag /><CopyButton text={text} /><button type="button" className="btn small ghost" disabled={busy} onClick={start}>{busy ? 'Writing…' : 'Write again'}</button></span> : undefined}>
    {error && !busy && <Trouble text={error} retry={start} />}
    {busy && !data ? <Thinking what="Reading the week." stop={stop} /> : error && !data ? null : !data ? <>
      <p style={{ margin: 0 }}>What moved, what is stuck, the risks and what to do next, in a few lines you can share. It covers the work, not how people performed.</p>
      <button className="btn" style={{ alignSelf: 'flex-start' }} onClick={start}>Write a summary</button></> :
      <div className={'week-parts' + (busy ? ' ai-old' : '')}>{PARTS.filter(([k]) => data[k].length).map(([k, title, tone]) => <div key={k} className={`card ${tone}`}><h3>{title}</h3>
        <ul className="plain">{data[k].map((l, i) => <li key={i}>{l.text} {l.tasks.map(t => <Link key={t.id} to={`/tasks/${t.id}`} title={t.title} className="small key">{t.key}</Link>)}</li>)}</ul></div>)}</div>}
    {!bare && <AiNote />}
  </Section></div>
}

