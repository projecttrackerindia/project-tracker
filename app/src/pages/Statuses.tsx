import { useEffect, useRef, useState } from 'react'
import { put } from '../api'
import { Popover, Segmented, Select } from '../controls'
import { changed, useAction, useAuth, useData } from '../lib'
import type { Priority, Status, TaskStatus } from '../types'
import { ErrorState, Icon, Loading, Modal, Section } from '../ui'
import { GROUPS, PRIORITIES, StatusDot } from '../work'

interface Row extends Status { tasks: number }
interface Style { statuses: Row[]; priorities: Record<Priority, string>; maxColumns: number }
const COLORS: [string, string][] = [['#8F8F88', 'Grey'], ['#4C9BE8', 'Blue'], ['#7B5FE0', 'Violet'], ['#E573B0', 'Pink'], ['#E0A800', 'Yellow'], ['#FF8A65', 'Coral'], ['#22A7A0', 'Teal'], ['#1F8A5B', 'Green'], ['#2B2B2B', 'Black']]
const NEEDED: TaskStatus[] = ['ToDo', 'InProgress', 'Done']
const ABOUT: Record<Priority, string> = { Urgent: 'Drop other work. The person is told at once.', High: 'Next in line.', Normal: 'Every new task starts here.', Low: 'When there is time.' }
const PLAIN = { Urgent: 'Urgent', High: 'High', Normal: 'Normal', Low: 'Low' }, CODES = { Urgent: 'P1', High: 'P2', Normal: 'P3', Low: 'P4' }
const tasks = (n: number) => (n ? `${n.toLocaleString('en-IN')} task${n === 1 ? '' : 's'}` : 'No tasks')

/** The workspace's own statuses and priority names. Every change is saved at once. */
export default function Statuses() {
  const { data, setData, error, reload } = useData<Style>('/work-style')
  const { reloadMe } = useAuth()
  const { run, busy } = useAction()
  const [gone, setGone] = useState<Row | null>(null)
  const [fresh, setFresh] = useState('')
  if (!data) return error ? <ErrorState error={error} retry={reload} /> : <Loading rows={4} />
  const rows = data.statuses, board = rows.filter(s => s.group !== 'Cancelled'), full = board.length >= data.maxColumns

  /** Shown at once; the saved list comes back from the server, or the old one if it says no. */
  const send = (next: Row[], said: string, moves?: Record<string, string>) => run(async () => {
    const before = data
    setData({ ...data, statuses: next })
    try { const now = await put<Style>('/work-style/statuses', { statuses: next.map(s => ({ key: s.key || null, name: s.name, color: s.color, group: s.group })), moves }); setData(now); await reloadMe(); changed(); return now }
    catch (e) { setData(before); reload(); throw e }
  }, said)
  const change = (s: Row, x: Partial<Row>) => send(rows.map(r => (r === s ? { ...r, ...x } : r)), 'Saved.')
  const add = async (group: TaskStatus) => {
    const taken = rows.map(s => s.name.toLowerCase()); let name = 'New status', n = 2
    while (taken.includes(name.toLowerCase())) name = `New status ${n++}`
    const last = rows.findLastIndex(s => s.group === group), color = COLORS.find(([c]) => !rows.some(s => s.color === c))?.[0] ?? COLORS[0][0], next = [...rows]
    next.splice(last < 0 ? rows.length : last + 1, 0, { key: '', name, color, group, tasks: 0 })
    const now = await send(next, 'Added. Give it a name.')
    if (now) setFresh(now.statuses.find(s => s.name === name)?.key ?? '')
  }
  const step = (s: Row, by: number) => { const i = rows.indexOf(s), next = [...rows]; [next[i], next[i + by]] = [next[i + by], next[i]]; void send(next, 'Saved.') }
  const remove = (s: Row) => (s.tasks ? setGone(s) : void send(rows.filter(r => r !== s), `“${s.name}” is gone.`))
  const names = (p: Record<Priority, string>) => run(async () => {
    const before = data
    setData({ ...data, priorities: p })
    try { setData(await put<Style>('/work-style/priorities', { urgent: p.Urgent, high: p.High, normal: p.Normal, low: p.Low })); await reloadMe(); changed() } catch (e) { setData(before); throw e }
  }, 'Saved.')
  const kind = PRIORITIES.every(p => data.priorities[p] === CODES[p]) ? 'codes' : PRIORITIES.every(p => data.priorities[p] === PLAIN[p]) ? 'words' : 'own'

  return <>
    <Section title="Statuses" white action={<span className="small muted">{board.length} of {data.maxColumns} board columns used</span>}>
      <p className="muted flat">Name them the way your team talks. The group a status sits in tells reports, late counts and reminders what it means.</p>
      <div className="st-board" role="img" aria-label={`Your board: ${board.map(s => s.name).join(', ')}`}>{board.map((s, i) => <span key={s.key || i}><StatusDot of={s.group} color={s.color} /><b>{s.name}</b></span>)}</div>
      <div className="st-groups">{GROUPS.map(g => {
        const list = rows.filter(s => s.group === g.key), last = list.length === 1 && NEEDED.includes(g.key)
        return <section key={g.key} aria-label={g.name}><h3>{g.name}</h3><p>{g.about}</p>
          <ul>{list.map((s, i) => <li key={s.key || 'new'}>
            <ColorPick s={s} onPick={color => change(s, { color })} disabled={busy} />
            <NameBox value={s.name} label={`Name of ${s.name}`} max={30} focus={fresh === s.key && !!s.key} onSave={name => change(s, { name })} />
            <small>{tasks(s.tasks)}</small>
            {list.length > 1 && <button type="button" className="tiny-btn" disabled={busy} aria-label={i ? `Move ${s.name} up` : `Move ${s.name} down`} title={i ? 'Move up' : 'Move down'} onClick={() => step(s, i ? -1 : 1)}><span className={i ? 'up' : ''}><Icon name="down" size={16} /></span></button>}
            <button type="button" className="tiny-btn" disabled={busy || last} aria-label={`Remove ${s.name}`} title={last ? 'Every workspace needs one here. Rename it instead.' : 'Remove'} onClick={() => remove(s)}><Icon name="x" size={16} /></button></li>)}</ul>
          <button type="button" className="text-btn" disabled={busy || (g.key !== 'Cancelled' ? full : list.length >= 4)} title={g.key !== 'Cancelled' && full ? `The board has room for ${data.maxColumns} columns` : undefined} onClick={() => add(g.key)}><Icon name="plus" size={15} />Add a status</button></section>
      })}</div>
    </Section>
    <Section title="Priority" white action={<Segmented label="Names" value={kind} onChange={k => k !== 'own' && names(k === 'codes' ? CODES : PLAIN)} options={[{ value: 'words', label: 'Words' }, { value: 'codes', label: 'P1 to P4' }, ...(kind === 'own' ? [{ value: 'own' as const, label: 'Your own' }] : [])]} />}>
      <p className="muted flat">Always four, most important first. Only the top two show a mark on lists.</p>
      <div className="st-levels">{PRIORITIES.map(p => <div key={p}><NameBox value={data.priorities[p]} label={`Name for ${p}`} max={20} onSave={name => names({ ...data.priorities, [p]: name })} /><p>{ABOUT[p]}</p>
        <span className={p === 'Urgent' ? 'pill urgent' : p === 'High' ? 'pill outline' : 'small muted'}>{p === 'Urgent' || p === 'High' ? data.priorities[p] : 'No mark on lists'}</span></div>)}</div>
    </Section>
    {gone && <RemoveStatus s={gone} others={rows.filter(r => r !== gone)} onClose={() => setGone(null)} onMove={to => { setGone(null); void send(rows.filter(r => r !== gone), `“${gone.name}” is gone, and its tasks are in ${rows.find(r => r.key === to)!.name}.`, { [gone.key]: to }) }} />}
  </>
}

/** Saves when the box is left or Enter is pressed. Esc, or an empty box, keeps the old name. */
function NameBox({ value, label, max, focus, onSave }: { value: string; label: string; max: number; focus?: boolean; onSave: (v: string) => void }) {
  const [text, setText] = useState(value), box = useRef<HTMLInputElement>(null)
  useEffect(() => setText(value), [value])
  useEffect(() => { if (focus) { box.current?.focus(); box.current?.select() } }, [focus])
  return <input ref={box} className="name-box" aria-label={label} value={text} maxLength={max} onChange={e => setText(e.target.value)}
    onKeyDown={e => { if (e.key === 'Enter') e.currentTarget.blur(); if (e.key === 'Escape') { setText(value); const el = e.currentTarget; setTimeout(() => el.blur()) } }}
    onBlur={() => { const v = text.trim(); if (!v || v === value) setText(value); else onSave(v) }} />
}

function ColorPick({ s, onPick, disabled }: { s: Row; onPick: (c: string) => void; disabled: boolean }) {
  const btn = useRef<HTMLButtonElement>(null), [open, setOpen] = useState(false)
  return <><button ref={btn} type="button" className="tiny-btn" disabled={disabled} aria-label={`Colour of ${s.name}`} aria-haspopup="dialog" aria-expanded={open} onClick={() => setOpen(o => !o)}><StatusDot of={s.group} color={s.color} /></button>
    {open && <Popover anchor={btn} onClose={() => setOpen(false)} width={236} label="Choose a colour"><div className="st-colors">{COLORS.map(([c, n]) => <button key={c} type="button" aria-label={n} title={n} aria-pressed={s.color.toUpperCase() === c} style={{ background: c }} onClick={() => { setOpen(false); btn.current?.focus(); if (c !== s.color) onPick(c) }}>{s.color.toUpperCase() === c && <Icon name="check" size={15} stroke={3} />}</button>)}</div></Popover>}</>
}

function RemoveStatus({ s, others, onClose, onMove }: { s: Row; others: Row[]; onClose: () => void; onMove: (to: string) => void }) {
  const [to, setTo] = useState((others.find(o => o.group === s.group) ?? others[0]).key)
  return <Modal title={`Remove “${s.name}”?`} size="small" onClose={onClose} footer={<><button type="button" className="btn ghost" onClick={onClose}>Cancel</button><button type="button" className="btn" onClick={() => onMove(to)}>Move and remove</button></>}>
    <p className="muted flat">{tasks(s.tasks)} {s.tasks === 1 ? 'is' : 'are'} in it. Choose where {s.tasks === 1 ? 'it goes' : 'they go'}. Deleted tasks that can still come back are counted too.</p>
    <Select label="Move them to" value={to} onChange={setTo} options={others.map(o => ({ value: o.key, label: o.name, icon: <StatusDot of={o.group} color={o.color} /> }))} /></Modal>
}
