import { useState } from 'react'
import { download, post } from '../api'
import { Menu, NumberField, Select } from '../controls'
import { addDays, can, changed, firstName, fmtDate, todayIso, useAction, useAuth, useData, useDirectory } from '../lib'
import { useShown } from '../lists'
import { PersonCell, SearchBox, Table } from '../settings-ui'
import type { LeaveBalance, LeaveBalances } from '../types'
import { Field, Icon, Modal, Section } from '../ui'

export const useBalances = (on?: string, memberId?: string) => useData<LeaveBalances>(`/leave/balances${on || memberId ? '?' + new URLSearchParams({ ...(on && { on }), ...(memberId && { memberId }) }) : ''}`)
export const dayWord = (n: number) => `${n} ${Math.abs(n) === 1 ? 'day' : 'days'}`

/** Your own: what is left of each kind, and the days added or taken away by hand. */
export function MyBalances({ data }: { data: LeaveBalances }) {
  const [open, setOpen] = useState(false)
  return <>
    <div className="lv-left" role="list" aria-label="Your leave balance">{data.balances.map(b => <div key={b.kind} role="listitem"><span>{b.label}</span><b className={b.left !== null && b.left < 0 ? 'bad' : ''}>{b.left ?? b.taken}</b>
      <small>{b.left === null ? 'taken' : 'left'}{b.waiting > 0 && `, ${b.waiting} waiting`}</small></div>)}</div>
    {data.lines.length > 0 && <div><button type="button" className="btn ghost small" aria-expanded={open} onClick={() => setOpen(!open)}>{open ? 'Hide changes' : `Changes this year (${data.lines.length})`}</button>
      {open && <ul className="s-log lv-lines">{data.lines.map(l => <li key={l.id}><span><b>{l.days > 0 ? '+' : ''}{dayWord(l.days)}</b> {data.balances.find(b => b.kind === l.kind)?.label ?? l.kind} <span className="muted">{l.reason === 'CarriedOver' ? 'carried over from last year' : `${l.note}${l.by ? ` (${l.by})` : ''}`}</span></span><span className="muted">{fmtDate(l.on)}</span></li>)}</ul>}
      </div>}
  </>
}

interface Team { year: string | null; people: { memberId: string; balances: LeaveBalance[] }[] }
/** For managers their line, for HR everyone. */
export function TeamBalances() {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const { data } = useData<Team>('/leave/team')
  const { run, busy } = useAction()
  const [q, setQ] = useState(''), [adjust, setAdjust] = useState<string | null>(null)
  const hr = can(me, 'people.manage')
  const all = (data?.people ?? []).filter(p => (byId(p.memberId)?.name ?? '').toLowerCase().includes(q.trim().toLowerCase()))
  const [some, more] = useShown(all, 25, q, 'people')
  if (!data?.year || !data.people.length) return null
  const kinds = data.people[0].balances, first = todayIso().slice(0, 8) + '01', last = addDays(first, -1)
  const months: [string, string, string][] = [['This month so far', first, todayIso()], ['Last month', last.slice(0, 8) + '01', last], ['This leave year', data.year, todayIso()]]
  return <Section title={hr ? "Everyone's leave" : "Your team's leave"} white action={hr && <Menu label="Download for payroll" button={<><Icon name="download" size={15} />Payroll</>} items={months.map(([label, a, b]) => ({ label, disabled: busy, onClick: () => run(() => download(`/leave/export.csv?from=${a}&to=${b}`, 'leave.csv'), 'Downloaded.') }))} />}>
    {data.people.length > 5 && <SearchBox label="Search people's leave" placeholder="Search by name" value={q} onChange={setQ} />}
    <Table label="Leave left" cols={[{ label: 'Person', width: '30%' }, ...kinds.map(k => ({ label: k.label, num: true })), ...(hr ? [{ label: '', width: '90px' }] : [])]}
      rows={some.map(p => { const m = byId(p.memberId); return { key: p.memberId, cells: [<PersonCell key="p" name={m?.name ?? ''} color={m?.avatarColor} sub={m?.title} />, ...p.balances.map(b => <span key={b.kind} className={b.left !== null && b.left < 0 ? 'err' : ''}>{b.left ?? `${b.taken} taken`}{b.waiting > 0 && <small className="muted"> ({b.waiting} waiting)</small>}</span>),
        ...(hr ? [<button key="x" className="btn ghost small" aria-label={`Change the days of ${m?.name}`} onClick={() => setAdjust(p.memberId)}>Change</button>] : [])] } })} />
    {all.length === 0 && <p className="muted s-flat">Nobody matches.</p>}{more}
    {adjust && <AdjustModal id={adjust} kinds={kinds.filter(k => k.left !== null)} onClose={() => setAdjust(null)} />}
  </Section>
}

function AdjustModal({ id, kinds, onClose }: { id: string; kinds: LeaveBalance[]; onClose: () => void }) {
  const { byId } = useDirectory()
  const { run, busy } = useAction()
  const [v, setV] = useState<{ kind: string; way: string; days: string; note: string }>({ kind: kinds.find(k => k.kind === 'CompOff')?.kind ?? kinds[0]?.kind ?? '', way: '1', days: '1', note: '' })
  const name = byId(id)?.name ?? ''
  return <Modal title={`Change ${firstName(name)}'s days`} size="small" onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button><button className="btn" form="adjust" disabled={busy || !v.note.trim() || !Number(v.days) || !v.kind}>Save</button></>}>
    <form id="adjust" className="stack s-roomy" onSubmit={e => { e.preventDefault(); run(async () => { await post('/leave/adjust', { memberId: id, kind: v.kind, days: Number(v.days) * Number(v.way), note: v.note }); changed(); onClose() }, 'Saved.') }}>
      <Field label="Which leave">{i => <Select id={i} value={v.kind} onChange={kind => setV({ ...v, kind })} options={kinds.map(k => ({ value: k.kind, label: k.label }))} />}</Field>
      <div className="form-grid two"><Field label="What to do">{i => <Select id={i} value={v.way} onChange={way => setV({ ...v, way })} options={[{ value: '1', label: 'Add' }, { value: '-1', label: 'Take away' }]} />}</Field>
        <Field label="Days">{i => <NumberField id={i} value={v.days} onChange={days => setV({ ...v, days })} min={0.5} max={366} step={0.5} />}</Field></div>
      <Field label="Why" hint={`${firstName(name)} can read this.`}>{i => <input id={i} className="input" value={v.note} maxLength={200} onChange={e => setV({ ...v, note: e.target.value })} placeholder="e.g. Worked on Sunday 12 July" />}</Field>
    </form></Modal>
}
