import { useMemo, useRef, useState } from 'react'
import { download, post } from './api'
import { Menu, MonthGrid, Popover, Select, type Option } from './controls'
import { addDays, canIn, changed, todayIso, useAction, useAuth, useToast } from './lib'
import { projectOptions } from './popups'
import { useLabels } from './task-parts'
import { useShown } from './lists'
import type { PhaseName, Project, Task } from './types'
import { PRIORITIES, priorityName, statuses } from './work'
import { Icon, Modal } from './ui'

/* Choosing several tasks in the list, and what to do with all of them at once. */

const MAX = 200
interface Skip { id: string; title: string; why: string; code: string | null }
interface Result { changed: string[]; skipped: Skip[] }

/** Which tasks are ticked. Shift takes everything between the last one and this one. */
export function usePicked(order: Task[]) {
  const [on, setOn] = useState(false)
  const [ids, setIds] = useState<ReadonlySet<string>>(new Set<string>())
  const last = useRef<string | null>(null)
  const toast = useToast()
  const put = (add: string[], yes: boolean) => {
    if (yes && new Set([...ids, ...add]).size > MAX) toast(`Up to ${MAX} tasks at a time.`)
    setIds(old => { const n = new Set(old); for (const x of add) { if (!yes) n.delete(x); else if (n.size < MAX) n.add(x) } return n })
  }
  return {
    on, ids,
    start: (id?: string) => { setOn(true); if (id) { put([id], true); last.current = id } },
    stop: () => { setOn(false); setIds(new Set()); last.current = null },
    clear: (gone: string[]) => put(gone, false),
    all: (list: Task[], yes: boolean) => put(list.map(t => t.id), yes),
    pick: (id: string, yes: boolean, range: boolean) => {
      const a = order.findIndex(t => t.id === last.current), b = order.findIndex(t => t.id === id)
      put(range && a >= 0 && b >= 0 ? order.slice(Math.min(a, b), Math.max(a, b) + 1).map(t => t.id) : [id], yes); last.current = id
    },
  }
}
export type Picked = ReturnType<typeof usePicked>

export function BulkBar({ picked, projects, people, phases = [] }: { picked: Picked; projects: Project[]; people: Option[]; phases?: PhaseName[] }) {
  const { me } = useAuth()
  const { run, busy } = useAction()
  const toast = useToast()
  const { all: labels } = useLabels()
  const due = useRef<HTMLButtonElement>(null)
  const [cal, setCal] = useState(false), [ask, setAsk] = useState<'move' | 'delete' | 'label' | 'phase' | null>(null)
  const [left, setLeft] = useState<{ result: Result; body: Record<string, unknown> } | null>(null)
  const n = picked.ids.size, none = n === 0 || busy
  const [to, setTo] = useState('')
  const targets = useMemo(() => projectOptions(projects.filter(p => canIn(me, p, 'tasks.create'))), [projects, me])

  const send = (body: Record<string, unknown>, ids = [...picked.ids]) => run(async () => {
    const r = await post<Result>('/tasks/bulk', { ids, ...body }), c = r.changed.length
    changed()
    if (body.delete) picked.clear(r.changed)
    const text = `${c} task${c === 1 ? '' : 's'} ${body.delete ? 'deleted' : body.projectId ? 'moved' : 'changed'}${r.skipped.length ? `, ${r.skipped.length} left as ${r.skipped.length === 1 ? 'it was' : 'they were'}` : ''}.`
    if (r.skipped.length) { setLeft({ result: r, body }); if (!c) return }
    toast(text, false, body.delete && c ? { label: 'Undo', onClick: () => { run(async () => { await post('/tasks/bulk', { ids: r.changed, restore: true }); changed() }, 'They are back.') } } : undefined)
  })
  const pickDue = (d: string) => { setCal(false); send(d ? { dueDate: d } : { clearDueDate: true }) }
  const open = left?.result.skipped.filter(s => s.code === 'OPEN_SUBTASKS') ?? []
  return <>
    <div className="bulk-bar" role="toolbar" aria-label="Change the chosen tasks">
      <span className="bulk-n" role="status"><b>{n}</b> chosen</span>
      <div className="bulk-do">
        <Menu label="Status" align="start" className="bulk-btn" button={<>Status<Icon name="down" size={15} /></>} items={statuses().map(s => ({ label: s.name, disabled: none, icon: s.group === 'Done' ? 'check' : 'arrow', onClick: () => send({ status: s.key }) }))} />
        <Select className="bulk-btn" label="Person" placeholder="Person" disabled={none} value="-" options={people.map(o => (o.value ? o : { ...o, value: 'none' }))} onChange={v => send(v === 'none' ? { clearAssignee: true } : { assigneeMemberId: v })} />
        <button ref={due} type="button" className="bulk-btn" disabled={none} aria-haspopup="dialog" aria-expanded={cal} onClick={() => setCal(o => !o)}>Due date<Icon name="down" size={15} /></button>
        {cal && <Popover anchor={due} onClose={() => setCal(false)} width={312} label="Choose a due date"><MonthGrid value="" onPick={pickDue} autoFocus />
          <div className="mini-quick">{([['Today', todayIso()], ['Tomorrow', addDays(todayIso(), 1)], ['In a week', addDays(todayIso(), 7)], ['No date', '']] as const).map(([t, d]) => <button key={t} type="button" className="chip small" onClick={() => pickDue(d)}>{t}</button>)}</div></Popover>}
        <Menu label="Priority" className="bulk-btn" button={<>Priority<Icon name="down" size={15} /></>} items={PRIORITIES.map(p => ({ label: priorityName(p), disabled: none, onClick: () => send({ priority: p }) }))} />
        <Menu label="More" className="bulk-btn" button={<>More<Icon name="down" size={15} /></>} items={[
          labels.length > 0 && { label: 'Add a label', icon: 'tag', disabled: none, onClick: () => { setTo(''); setAsk('label') } },
          phases.length > 0 && { label: 'Set the phase', icon: 'chart', disabled: none, onClick: () => { setTo(''); setAsk('phase') } },
          { label: 'Move to another project', icon: 'folder', disabled: none, onClick: () => { setTo(''); setAsk('move') } },
          { label: 'Delete', icon: 'trash', danger: true, disabled: none, onClick: () => setAsk('delete') },
        ]} />
      </div>
      <button type="button" className="bulk-x" aria-label="Stop choosing" title="Stop choosing" onClick={picked.stop}><Icon name="x" size={18} /></button>
    </div>
    {ask === 'move' && <Modal title={`Move ${n} task${n === 1 ? '' : 's'}`} size="small" onClose={() => setAsk(null)} footer={<><button type="button" className="btn ghost" onClick={() => setAsk(null)}>Cancel</button><button type="button" className="btn" disabled={!to || busy} onClick={() => { setAsk(null); send({ projectId: to }) }}>Move</button></>}>
      <Select label="Project" value={to} placeholder="Pick a project" options={targets} onChange={setTo} /><p className="muted flat small">Sub-tasks and logged time move too. Each task gets a new number, and links keep working.</p></Modal>}
    {ask === 'label' && <Modal title={`Label ${n} task${n === 1 ? '' : 's'}`} size="small" onClose={() => setAsk(null)} footer={<><button type="button" className="btn ghost" disabled={!to || busy} onClick={() => { setAsk(null); send({ removeLabelId: to }) }}>Take it off</button><button type="button" className="btn" disabled={!to || busy} onClick={() => { setAsk(null); send({ addLabelId: to }) }}>Add it</button></>}>
      <Select label="Label" value={to} placeholder="Pick a label" options={labels.map(l => ({ value: l.id, label: l.name, icon: <span aria-hidden="true" className="dot-sq" style={{ background: l.color }} /> }))} onChange={setTo} /></Modal>}
    {ask === 'phase' && <Modal title={`Phase of ${n} task${n === 1 ? '' : 's'}`} size="small" onClose={() => setAsk(null)} footer={<><button type="button" className="btn ghost" onClick={() => setAsk(null)}>Cancel</button><button type="button" className="btn" disabled={!to || busy} onClick={() => { setAsk(null); send(to === 'none' ? { clearPhase: true } : { phaseId: to }) }}>Set</button></>}>
      <Select label="Phase" value={to} placeholder="Pick a phase" options={[...phases.map(p => ({ value: p.id, label: p.name })), { value: 'none', label: 'No phase' }]} onChange={setTo} /></Modal>}
    {ask === 'delete' && <Modal title={`Delete ${n} task${n === 1 ? '' : 's'}?`} size="small" onClose={() => setAsk(null)} footer={<><button type="button" className="btn ghost" onClick={() => setAsk(null)}>Cancel</button><button type="button" className="btn danger" onClick={() => { setAsk(null); send({ delete: true }) }}>Delete</button></>}>
      <p className="muted flat">Their sub-tasks go too. You can bring them back for 30 days, from the project's menu.</p></Modal>}
    {left && <SkippedModal list={left.result.skipped} onClose={() => setLeft(null)} finish={open.length ? () => { const { body } = left; setLeft(null); send({ ...body, finishAnyway: true }, open.map(s => s.id)) } : undefined} />}
  </>
}

function SkippedModal({ list, onClose, finish }: { list: Skip[]; onClose: () => void; finish?: () => void }) {
  const [shown, more] = useShown(list, 50, '', 'tasks')
  return <Modal title={`${list.length} task${list.length === 1 ? '' : 's'} left as ${list.length === 1 ? 'it was' : 'they were'}`} onClose={onClose} footer={<>{finish && <button type="button" className="btn ghost" onClick={finish}>Finish those with open sub-tasks anyway</button>}<button type="button" className="btn" onClick={onClose}>Close</button></>}>
    <ul className="bin">{shown.map(s => <li key={s.id}><span><b>{s.title}</b><small className="muted">{s.why}</small></span></li>)}</ul>{more}</Modal>
}

/** Menu entries that download the list as it is filtered now. */
export function useSheet(query: string) {
  const { run } = useAction()
  const go = (kind: 'xlsx' | 'csv') => () => { run(() => download(`/tasks/export.${kind}${query ? '?' + query : ''}`, `tasks.${kind}`), 'Tasks downloaded.') }
  return [{ label: 'Download for Excel', icon: 'download', onClick: go('xlsx') }, { label: 'Download as CSV', icon: 'download', onClick: go('csv') }]
}

/** The same for one project, with a word on what is in the file. */
export function SheetModal({ query, onClose }: { query: string; onClose: () => void }) {
  const [excel, csv] = useSheet(query)
  return <Modal title="Download tasks" size="small" onClose={onClose} footer={<><button type="button" className="btn ghost" onClick={() => { csv.onClick(); onClose() }}>CSV</button><button type="button" className="btn" onClick={() => { excel.onClick(); onClose() }}><Icon name="download" />Excel</button></>}>
    <p className="muted flat">{new URLSearchParams(query).size > 1 ? 'The tasks that match the filters on screen' : 'Every task of this project'}, with people, dates, labels and details.</p></Modal>
}
