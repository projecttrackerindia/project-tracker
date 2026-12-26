import { useState } from 'react'
import { del, post, put } from './api'
import { Checkbox, DatePicker, useConfirm } from './controls'
import { changed, useAction } from './lib'
import type { Phases, Project, Template } from './types'
import { Field, Icon, Modal } from './ui'
import { StatusDot, statuses } from './work'

/* Small windows that set a project up: its phases, its board's columns, and keeping it as a template. */

const many = (n: number, one: string) => `${n} ${one}${n === 1 ? '' : 's'}`

/** Which of the workspace's statuses this project uses. New tasks, the timer and "Mark done" need the first of three groups. */
export function ColumnsModal({ project, onClose }: { project: Project; onClose: () => void }) {
  const { run, busy } = useAction()
  const list = statuses().filter(s => s.group !== 'Cancelled')
  const [off, setOff] = useState(() => new Set(project.hiddenStatuses))
  const fixed = (k: string) => ['ToDo', 'InProgress', 'Done'].includes(k)
  return <Modal title="Board columns" size="small" onClose={onClose} footer={<><button type="button" className="btn ghost" onClick={onClose}>Cancel</button>
    <button type="button" className="btn" disabled={busy} onClick={() => run(async () => { await put(`/projects/${project.id}/board-columns`, { hidden: [...off] }); changed(); onClose() }, 'Board saved.')}>Save</button></>}>
    <p className="muted flat">Choose the statuses {project.name} uses. One that still has tasks stays visible until it is empty.</p>
    <ul className="cols-pick">{list.map(s => <li key={s.key}><Checkbox checked={fixed(s.key) || !off.has(s.key)} disabled={fixed(s.key)} onChange={on => setOff(o => { const n = new Set(o); if (on) n.delete(s.key); else n.add(s.key); return n })}><StatusDot of={s.key} />{s.name}</Checkbox>{fixed(s.key) && <small>Always on</small>}</li>)}</ul>
  </Modal>
}

export function TemplateModal({ project, onClose }: { project: Project; onClose: () => void }) {
  const { run, busy } = useAction()
  const [name, setName] = useState(project.name)
  return <Modal title="Save as a template" size="small" onClose={onClose} footer={<><button type="button" className="btn ghost" onClick={onClose}>Cancel</button><button className="btn" form="template-form" disabled={busy || !name.trim()}>Save template</button></>}>
    <form id="template-form" className="stack" onSubmit={e => { e.preventDefault(); run(async () => { await post<Template>(`/projects/${project.id}/template`, { name: name.trim() }); changed(); onClose() }, 'Template saved. Pick it when you start a new project.') }}>
      <Field label="Template name">{i => <input id={i} className="input big" value={name} maxLength={120} autoFocus required onChange={e => setName(e.target.value)} />}</Field>
      <p className="muted flat">It keeps the phases, tasks, steps, estimates and board columns. People, logged hours, comments and files stay out.</p>
      <p className="muted flat">Everyone who can create projects will see it, with the titles and details of these tasks{project.visibility === 'Team' ? ', although this project is for its team only' : ''}.</p>
    </form></Modal>
}

/** Says what a chosen template brings, and lets whoever made it remove it. */
export function TemplateNote({ t, onGone }: { t: Template; onGone: () => void }) {
  const confirm = useConfirm()
  const { run } = useAction()
  return <p className="small muted flat tpl-note"><span>{many(t.phases, 'phase')}, {many(t.tasks, 'task')}{t.days ? `, ${many(t.days, 'day')} long` : ''}. Dates count from the start you choose, or from today.</span>
    {t.canDelete && <button type="button" className="text-btn" onClick={async () => { if (await confirm({ title: `Delete the template “${t.name}”?`, body: 'Projects that were started from it stay as they are.', confirm: 'Delete', danger: true })) run(async () => { await del(`/templates/${t.id}`); onGone(); changed() }, 'Template deleted.') }}>Delete template</button>}</p>
}

interface Line { key: string; id?: string; name: string; startDate: string; endDate: string; finished: boolean }
let count = 0
const line = (x: Partial<Line> = {}): Line => ({ key: `n${++count}`, name: '', startDate: '', endDate: '', finished: false, ...x })
const USUAL = ['Requirements', 'Design', 'Development', 'Testing', 'UAT', 'Go live']

export function PhasesModal({ project, data, onClose, onSaved }: { project: Project; data: Phases; onClose: () => void; onSaved: (p: Phases) => void }) {
  const { run, busy } = useAction()
  const confirm = useConfirm()
  const [list, setList] = useState<Line[]>(() => data.phases.length ? data.phases.map(p => line({ id: p.id, name: p.name, startDate: p.startDate ?? '', endDate: p.endDate ?? '', finished: p.byHand })) : USUAL.map(name => line({ name })))
  const set = (key: string, x: Partial<Line>) => setList(l => l.map(p => (p.key === key ? { ...p, ...x } : p)))
  const step = (i: number, by: number) => setList(l => { const n = [...l], [x] = n.splice(i, 1); n.splice(i + by, 0, x); return n })
  const save = async () => {
    const lost = data.phases.filter(p => p.total > 0 && !list.some(x => x.id === p.id)), n = lost.reduce((a, p) => a + p.total, 0)
    if (n && !await confirm({ title: `Remove ${lost.length === 1 ? `“${lost[0].name}”` : many(lost.length, 'phase')}?`, body: `${many(n, 'task')} will be left without a phase. Nothing is deleted.`, confirm: 'Remove' })) return
    run(async () => { onSaved(await put<Phases>(`/projects/${project.id}/phases`, { phases: list.map(p => ({ id: p.id ?? null, name: p.name.trim(), startDate: p.startDate || null, endDate: p.endDate || null, finished: p.finished })) })); changed(); onClose() }, 'Phases saved.')
  }
  return <Modal title="Phases" size="wide" onClose={onClose} guard footer={<><button type="button" className="btn ghost" style={{ marginRight: 'auto' }} disabled={list.length >= 20} onClick={() => setList(l => [...l, line({ startDate: l.at(-1)?.endDate ?? '' })])}><Icon name="plus" />Add a phase</button>
    <button type="button" className="btn ghost" onClick={onClose}>Cancel</button><button className="btn" form="phases-form" disabled={busy || list.some(p => !p.name.trim())}>Save</button></>}>
    <form id="phases-form" className="phase-edit" onSubmit={e => { e.preventDefault(); void save() }}>
      {list.length === 0 && <p className="muted flat">No phases. Tasks stay in the project as they are.</p>}
      {list.map((p, i) => <div key={p.key} className="phase-line">
        <input className="input" aria-label={`Name of phase ${i + 1}`} value={p.name} maxLength={60} placeholder="Name" autoFocus={!p.name && i === list.length - 1} onChange={e => set(p.key, { name: e.target.value })} />
        <DatePicker label={`Start of ${p.name || `phase ${i + 1}`}`} placeholder="Start" value={p.startDate} onChange={startDate => set(p.key, { startDate, ...(p.endDate && startDate > p.endDate ? { endDate: startDate } : {}) })} />
        <DatePicker label={`Finish of ${p.name || `phase ${i + 1}`}`} placeholder="Finish" value={p.endDate} min={p.startDate || undefined} from={p.startDate || undefined} onChange={endDate => set(p.key, { endDate })} />
        <Checkbox checked={p.finished} onChange={finished => set(p.key, { finished })}>Finished</Checkbox>
        <span className="phase-acts">
          <button type="button" className="tiny-btn" aria-label={`Move ${p.name} up`} disabled={i === 0} onClick={() => step(i, -1)}><span className="up"><Icon name="down" size={16} /></span></button>
          <button type="button" className="tiny-btn" aria-label={`Move ${p.name} down`} disabled={i === list.length - 1} onClick={() => step(i, 1)}><Icon name="down" size={16} /></button>
          <button type="button" className="tiny-btn" aria-label={`Remove ${p.name || 'this phase'}`} onClick={() => setList(l => l.filter(x => x.key !== p.key))}><Icon name="x" size={16} /></button></span>
      </div>)}
      <p className="small muted flat">A phase is finished when all its tasks are done, or when you tick it here.</p>
    </form></Modal>
}
