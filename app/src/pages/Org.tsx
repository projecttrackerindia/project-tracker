import { useState } from 'react'
import { del, post, put } from '../api'
import { FestivalThumb } from '../FestivalArt'
import { Page } from '../Shell'
import { fmtDate, fmtDay, isAdmin, parseDate, todayIso, useAction, useAuth, useData, useDirectory } from '../lib'
import type { Festival, Holiday, Member, Office, Team } from '../types'
import { Avatar, Empty, Field, Icon, Loading, Modal, Pill, Section, SwitchRow } from '../ui'

export function OrgChart() {
  const { me } = useAuth()
  const { members, byId, reload } = useDirectory()
  const { data: teams } = useData<Team[]>('/teams')
  const [moving, setMoving] = useState<Member | null>(null)
  const { run } = useAction()
  const roots = members.filter(m => !m.reportsToMemberId || !byId(m.reportsToMemberId))
  const children = (id: string) => members.filter(m => m.reportsToMemberId === id)

  const Node = ({ m, depth }: { m: Member; depth: number }) => {
    const kids = children(m.id)
    const backup = byId(m.backupApproverMemberId)
    return (
      <div className="org-tree">
        <div className="card" style={{ display: 'flex', gap: 12, alignItems: 'center', border: '1px solid var(--line)', maxWidth: 560 }}>
          <Avatar name={m.name} color={m.avatarColor} size={40} />
          <span style={{ flex: 1 }}><b>{m.name}</b> {m.status === 'Invited' && <Pill tone="yellow">Invited</Pill>}
            <div className="small muted">{m.title || m.role}{teams?.find(t => t.id === m.teamId) && ` · ${teams.find(t => t.id === m.teamId)!.name}`}{kids.length ? ` · ${kids.length} report${kids.length === 1 ? '' : 's'}` : ''}{backup ? ` · backup: ${backup.name.split(' ')[0]}` : ''}</div></span>
          {isAdmin(me) && <button className="link-btn small" onClick={() => setMoving(m)}>Change manager</button>}
        </div>
        {kids.length > 0 && depth < 12 && <div className="org-children">{kids.map(k => <Node key={k.id} m={k} depth={depth + 1} />)}</div>}
      </div>
    )
  }

  return (
    <Page compact eyebrow="Org chart" title="Who reports to whom" subtitle="Timesheets and leave go to each person's manager. If the manager is away, their backup, then the next manager up, approves.">
      {members.length === 0 ? <Loading /> : <Section title={`${members.length} people`} white>{roots.map(r => <Node key={r.id} m={r} depth={0} />)}</Section>}
      {moving && <MoveModal m={moving} onClose={() => setMoving(null)} onSave={(mgr, backup) => run(async () => {
        await put(`/members/${moving.id}`, { reportsToMemberId: mgr || null, clearManager: !mgr, backupApproverMemberId: backup || null }); setMoving(null); reload()
      }, 'Saved.')} />}
    </Page>
  )
}

function MoveModal({ m, onClose, onSave }: { m: Member; onClose: () => void; onSave: (mgr: string, backup: string) => void }) {
  const { members } = useDirectory()
  const [mgr, setMgr] = useState(m.reportsToMemberId ?? '')
  const [backup, setBackup] = useState(m.backupApproverMemberId ?? '')
  const others = members.filter(x => x.id !== m.id)
  return (
    <Modal title={`${m.name}'s manager`} onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button><button className="btn" onClick={() => onSave(mgr, backup)}>Save</button></>}>
      <Field label="Reports to" hint="We stop you from creating a loop.">{id => <select id={id} className="select" value={mgr} onChange={e => setMgr(e.target.value)}><option value="">No one (top of the chart)</option>{others.map(x => <option key={x.id} value={x.id}>{x.name}</option>)}</select>}</Field>
      <Field label="Backup approver" hint="Approves for this person's team while they're away.">{id => <select id={id} className="select" value={backup} onChange={e => setBackup(e.target.value)}><option value="">None</option>{others.map(x => <option key={x.id} value={x.id}>{x.name}</option>)}</select>}</Field>
    </Modal>
  )
}

export function Holidays() {
  const { me } = useAuth()
  const year = parseDate(todayIso()).getFullYear()
  const [y, setY] = useState(year)
  const { data: holidays, reload } = useData<Holiday[]>(`/holidays?year=${y}`)
  const { data: offices } = useData<Office[]>('/offices')
  const { data: festivals, reload: reloadF } = useData<Festival[]>('/festivals')
  const { data: ws, setData: setWs } = useData<{ disabledFestivals: string[] } & Record<string, unknown>>('/workspace')
  const [adding, setAdding] = useState(false)
  const { run } = useAction()
  const upcoming = (holidays ?? []).filter(h => h.date >= todayIso())

  return (
    <Page compact eyebrow={`Holidays ${y}`} title={upcoming[0] ? `Next: ${upcoming[0].name}, ${fmtDay(upcoming[0].date)}` : 'Holidays & festivals'}
      subtitle="Days off lower everyone's hours target automatically. Regional holidays apply only to that office."
      actions={isAdmin(me) && <button className="btn light" onClick={() => setAdding(true)}><Icon name="plus" />Add holiday</button>}>
      <div className="chips"><button className="chip" onClick={() => setY(y - 1)}>← {y - 1}</button><button className="chip on" aria-pressed="true">{y}</button><button className="chip" onClick={() => setY(y + 1)}>{y + 1} →</button></div>
      <div className="row">
        <Section title="Days off" white style={{ flex: '1 1 520px' }}>
          {!holidays ? <Loading rows={2} /> : holidays.length === 0 ? <Empty title="No holidays yet">Add your company's holiday list for the year.</Empty> : holidays.map(h => (
            <div key={h.id} className="card spread" style={{ border: '1px solid var(--line)', background: h.date < todayIso() ? 'var(--sand)' : undefined }}>
              <span><b>{h.name}</b> <span className="small muted">· {fmtDay(h.date)} · {h.officeId ? offices?.find(o => o.id === h.officeId)?.city ?? 'One office' : 'All offices'}</span></span>
              <span className="chips">{h.date < todayIso() && <Pill tone="outline">Past</Pill>}{!h.isDayOff && <Pill tone="sand">Optional</Pill>}{h.festivalKey && <Pill tone="yellow">Theme</Pill>}
                {isAdmin(me) && <button className="link-btn small" aria-label={`Remove ${h.name}`} onClick={() => { if (confirm(`Remove ${h.name} from the holiday list?`)) run(async () => { await del(`/holidays/${h.id}`); reload() }, 'Holiday removed.') }}>Remove</button>}</span>
            </div>))}
        </Section>
      </div>
        <Section title="Festival themes">
          <p className="small muted" style={{ margin: 0 }}>On the day (and the day before), the header shows the festival's scene and colours for offices in those states. Point at a picture, or tap it, to see it move. Late, due and done colours never change.</p>
          <div className="fest-grid">
          {festivals?.map(f => (
            <div key={f.key} className="card">
              <FestivalThumb festivalKey={f.key} />
              <div className="garland" style={{ position: 'static', height: 8, borderRadius: 8, overflow: 'hidden', marginBottom: 8 }}>{f.garland.map((c, i) => <span key={i} style={{ background: c, height: 8, borderRadius: 0 }} />)}</div>
              {isAdmin(me) && ws ? <SwitchRow title={f.name} desc={f.stateCodes.length ? `Offices in ${f.stateCodes.join(', ')}` : 'All offices'} checked={f.enabled}
                onChange={on => run(async () => {
                  const disabled = on ? ws.disabledFestivals.filter(k => k !== f.key) : [...ws.disabledFestivals, f.key]
                  setWs(await put('/workspace', { ...ws, disabledFestivals: disabled })); reloadF()
                })} /> : <div><b>{f.name}</b><div className="small muted">{f.stateCodes.length ? `Offices in ${f.stateCodes.join(', ')}` : 'All offices'}</div></div>}
            </div>))}
          </div>
        </Section>
      {adding && <AddHoliday offices={offices ?? []} festivals={festivals ?? []} onClose={() => setAdding(false)} onDone={reload} />}
    </Page>
  )
}

function AddHoliday({ offices, festivals, onClose, onDone }: { offices: Office[]; festivals: Festival[]; onClose: () => void; onDone: () => void }) {
  const [v, setV] = useState({ name: '', date: todayIso(), officeId: '', isDayOff: true, festivalKey: '' })
  const { run, busy } = useAction()
  return (
    <Modal title="Add a holiday" onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button>
      <button className="btn" disabled={busy || !v.name} onClick={() => run(async () => { await post('/holidays', { ...v, officeId: v.officeId || null, festivalKey: v.festivalKey || null }); onDone(); onClose() }, `${v.name} added for ${fmtDate(v.date)}.`)}>Add</button></>}>
      <div className="form-grid">
        <Field label="Name">{id => <input id={id} className="input" value={v.name} onChange={e => setV({ ...v, name: e.target.value })} placeholder="e.g. Diwali" />}</Field>
        <Field label="Date">{id => <input id={id} type="date" className="input" value={v.date} onChange={e => setV({ ...v, date: e.target.value })} />}</Field>
        <Field label="Applies to">{id => <select id={id} className="select" value={v.officeId} onChange={e => setV({ ...v, officeId: e.target.value })}><option value="">All offices</option>{offices.map(o => <option key={o.id} value={o.id}>{o.city}</option>)}</select>}</Field>
        <Field label="Festival theme">{id => <select id={id} className="select" value={v.festivalKey} onChange={e => setV({ ...v, festivalKey: e.target.value })}><option value="">None</option>{festivals.map(f => <option key={f.key} value={f.key}>{f.name}</option>)}</select>}</Field>
      </div>
      <SwitchRow title="Day off" desc="Turn off for an optional holiday that doesn't lower the target." checked={v.isDayOff} onChange={x => setV({ ...v, isDayOff: x })} />
    </Modal>
  )
}
