import { useMemo, useState } from 'react'
import { post, put } from '../api'
import { Segmented, Select, useConfirm } from '../controls'
import { ago, changed, useAction, useAuth, useData, useDirectory } from '../lib'
import { VISIBILITY } from '../popups'
import { peopleOptions, SaveBar, usePhone } from '../settings-ui'
import type { Role, Visibility } from '../types'
import { ErrorState, Field, Icon, Loading, Modal, Section, SwitchRow, Toggle } from '../ui'

interface Perm { key: string; group: string; label: string; hint: string; lowest: Role; fixed: boolean }
interface RoleRow { name: Role; meaning: string; people: number; editable: boolean; can: string[] }
interface Preset { key: string; name: string; about: string; managersSeeHours: boolean; projects: Visibility; roles: Record<string, string[]> }
interface View {
  permissions: Perm[]; roles: RoleRow[]; managersSeeHours: boolean; managersEditTeam: boolean; newProjects: Visibility
  projects: { everyone: number; team: number }; presets: Preset[]; log: { id: number; action: string; at: string; detail: string; by: string | null }[]
}
interface Draft { roles: Record<string, string[]>; managersSeeHours: boolean; managersEditTeam: boolean; newProjects: Visibility }
const start = (v: View): Draft => ({ roles: Object.fromEntries(v.roles.map(r => [r.name, r.can])), managersSeeHours: v.managersSeeHours, managersEditTeam: v.managersEditTeam, newProjects: v.newProjects })
const flat = (d: Draft) => JSON.stringify([Object.entries(d.roles).map(([r, k]) => [r, [...k].sort()]).sort(), d.managersSeeHours, d.managersEditTeam, d.newProjects])
const LOW: Role[] = ['Guest', 'Member', 'Lead', 'Admin', 'Owner']

export default function Roles() {
  const { data, setData, error, reload } = useData<View>('/roles')
  const { me, reloadMe } = useAuth()
  const { run, busy } = useAction()
  const confirm = useConfirm(), phone = usePhone()
  const [edited, setEdited] = useState<Draft | null>(null)
  const [role, setRole] = useState<Role>('Member')
  const [handing, setHanding] = useState(false)
  const groups = useMemo(() => [...new Set(data?.permissions.map(p => p.group))], [data])
  if (!data) return error ? <ErrorState error={error} retry={reload} /> : <Loading rows={4} />
  const saved = start(data), d = edited ?? saved, dirty = flat(d) !== flat(saved)
  const set = (x: Partial<Draft>) => setEdited({ ...d, ...x })
  const flip = (r: Role, key: string, on: boolean) => set({ roles: { ...d.roles, [r]: on ? [...d.roles[r], key] : d.roles[r].filter(k => k !== key) } })
  const take = (v: View) => { setData(v); setEdited(null); changed(); reloadMe() }
  const save = () => run(async () => take(await put<View>('/roles', d)), 'Saved. It works from their next click.')

  /** What a preset would make of the table: roles this person can't change keep what they have. */
  const withPreset = (p: Preset): Draft => ({ ...d, roles: Object.fromEntries(data.roles.map(r => [r.name, r.editable ? p.roles[r.name] : d.roles[r.name]])), managersSeeHours: p.managersSeeHours, newProjects: p.projects })
  const why = (r: RoleRow, p: Perm) => (r.name === 'Owner' ? 'Owners can always do everything' : p.fixed ? p.hint : LOW.indexOf(r.name) < LOW.indexOf(p.lowest) ? 'Not for guests. They only see the projects they were added to' : !r.editable ? 'Only an owner can change this' : '')
  const cell = (r: RoleRow, p: Perm) => {
    const on = d.roles[r.name].includes(p.key), locked = why(r, p)
    return locked ? <span className={'role-lock' + (on ? ' on' : '')} title={locked} role="img" aria-label={`${r.name}: ${on ? 'yes' : 'no'}. ${locked}`}><Icon name={on ? 'check' : 'lock'} size={on ? 18 : 15} /></span>
      : <Toggle checked={on} onChange={v => flip(r.name, p.key, v)} label={`${r.name}: ${p.label}`} />
  }
  const all = async (v: Visibility) => {
    const n = v === 'Team' ? data.projects.everyone : data.projects.team
    if (await confirm({ title: v === 'Team' ? 'Make every project team-only?' : 'Open every project to everyone?', confirm: v === 'Team' ? 'Make team-only' : 'Open to everyone',
      body: v === 'Team' ? `${n} project${n === 1 ? '' : 's'} will disappear for people who aren't on the team, everywhere: lists, search, reports and chats. Managers still see their people's projects. New projects start the same way.`
        : `${n} project${n === 1 ? '' : 's'} will be visible to everyone except guests. New projects start the same way.` })) run(async () => take(await put<View>('/roles/projects', { visibility: v })), 'All projects changed.')
  }
  const shown = data.roles.find(r => r.name === role)!, yes = data.permissions.filter(p => d.roles[role].includes(p.key)), no = data.permissions.filter(p => !d.roles[role].includes(p.key))
  const pickRole = (label: string) => <Segmented<Role> label={label} value={role} onChange={setRole} options={[...data.roles].reverse().map(r => ({ value: r.name, label: r.name }))} />

  return <>
    <Section title="Start from a ready-made set" white>
      <div className="s-choices" role="radiogroup" aria-label="Ready-made sets">{data.presets.map(p => { const on = flat(withPreset(p)) === flat(d); return <label key={p.key} className={on ? 'on' : ''}>
        <input type="radio" name="preset" checked={on} onChange={() => setEdited(withPreset(p))} /><span><b>{p.name}</b><small>{p.about}</small></span></label> })}</div>
      <p className="small muted s-flat">Nothing changes until you save. You can still adjust single switches below.</p>
    </Section>

    <Section title="What each role can do" white>
      {phone ? <>{pickRole('Role')}<p className="small muted s-flat">{shown.meaning} {shown.people} {shown.people === 1 ? 'person' : 'people'}.</p>
        {groups.map(g => <div key={g} className="role-group"><h3>{g}</h3>{data.permissions.filter(p => p.group === g).map(p => <div key={p.key} className="switch"><div><b>{p.label}</b><div className="small muted">{why(shown, p) || p.hint}</div></div>{cell(shown, p)}</div>)}</div>)}</>
        : <div className="role-wrap"><table className="role-table" aria-label="Permissions by role">
          <thead><tr><th scope="col"><span className="sr-only">Permission</span></th>{data.roles.map(r => <th key={r.name} scope="col" title={r.meaning}>{r.name}<small>{r.people} {r.people === 1 ? 'person' : 'people'}</small></th>)}</tr></thead>
          {groups.map(g => <tbody key={g}><tr className="role-head"><th scope="rowgroup" colSpan={6}>{g}</th></tr>
            {data.permissions.filter(p => p.group === g).map(p => <tr key={p.key}><th scope="row">{p.label}<small>{p.hint}</small></th>{data.roles.map(r => <td key={r.name}>{cell(r, p)}</td>)}</tr>)}</tbody>)}
        </table></div>}
    </Section>

    <Section title="Managers and project leads" white><div className="set-rows">
      <SwitchRow title="Managers see the hours of people below them" desc="Everyone below them in the org chart, at any depth. Never anyone outside their line." checked={d.managersSeeHours} onChange={v => set({ managersSeeHours: v })} />
      <SwitchRow title="Managers change the job title and weekly hours of people below them" checked={d.managersEditTeam} onChange={v => set({ managersEditTeam: v })} />
    </div>
      <ul className="plain role-rules">
        <li><b>Managers</b> always approve the timesheets and time off of the people below them, and see the projects those people work on.</li>
        <li><b>Backup approvers</b> do the same while the manager is away, and only then.</li>
        <li><b>Project leads</b> always run their own projects: team, dates, tasks and archiving, whatever their role.</li>
        <li><b>Nobody</b> can change someone above them, or give a role higher than their own.</li>
      </ul></Section>

    <Section title="Who can see new projects" white>
      <div className="s-choices" role="radiogroup" aria-label="Who can see new projects">{VISIBILITY.map(([key, title, about]) => <label key={key} className={d.newProjects === key ? 'on' : ''}>
        <input type="radio" name="new-projects" checked={d.newProjects === key} onChange={() => set({ newProjects: key })} /><span><b>{title}</b><small>{about}</small></span></label>)}</div>
      <div className="set-row act role-all"><span><b>Projects you already have</b><small>{data.projects.everyone} for everyone, {data.projects.team} for only their team. Change one under Edit project, or all at once here.</small></span>
        <span className="chips"><button type="button" className="btn small ghost" disabled={busy || dirty || !data.projects.everyone} onClick={() => all('Team')}>Make all team-only</button>
          <button type="button" className="btn small ghost" disabled={busy || dirty || !data.projects.team} onClick={() => all('Everyone')}>Open all to everyone</button></span></div>
    </Section>

    <Section title={`See the app as ${role === 'Admin' || role === 'Owner' ? 'an' : 'a'} ${role.toLowerCase()}`} white>
      {!phone && pickRole('See the app as')}
      <p className="s-flat">{shown.meaning}</p>
      <div className="role-as"><div><h3>They can</h3><ul>{role === 'Guest' ? <li><Icon name="check" size={16} />Open the projects they were added to, comment and log time</li> : <li><Icon name="check" size={16} />{d.newProjects === 'Team' || data.projects.team ? 'Open every project that is for everyone, and the ones they are on' : 'Open every project, comment and log time'}</li>}
        {yes.map(p => <li key={p.key}><Icon name="check" size={16} />{p.label}</li>)}</ul></div>
        <div><h3>They can't</h3><ul className="muted">{role === 'Guest' && <li><Icon name="lock" size={16} />See the org chart, other projects, or who is away</li>}{no.map(p => <li key={p.key}><Icon name="lock" size={16} />{p.label}</li>)}{!no.length && role !== 'Guest' && <li>Nothing is closed to them</li>}</ul></div></div>
    </Section>

    {me?.role === 'Owner' && <Section title="Owner" white><div className="set-row act"><span><b>Hand over the workspace</b><small>Someone else becomes the owner, and you stay as an admin.</small></span><button type="button" className="btn small ghost" onClick={() => setHanding(true)}>Hand over</button></div></Section>}

    <Section title="Changes" white>{data.log.length === 0 ? <p className="muted s-flat">No one has changed roles or permissions yet.</p>
      : <ul className="plain role-log">{data.log.map(l => <li key={l.id}><span>{l.detail}</span><small className="muted">{l.by ?? 'System'}, {ago(l.at)}</small></li>)}</ul>}</Section>
    {handing && <HandOver onClose={() => setHanding(false)} onDone={() => { setHanding(false); setEdited(null); reload(); changed(); reloadMe() }} />}
    <SaveBar dirty={dirty} busy={busy} onSave={save} onReset={() => setEdited(null)} />
  </>
}

function HandOver({ onClose, onDone }: { onClose: () => void; onDone: () => void }) {
  const { me } = useAuth()
  const { members } = useDirectory()
  const [to, setTo] = useState('')
  const [name, setName] = useState('')
  const { run, busy } = useAction()
  const people = members.filter(m => m.id !== me?.memberId && m.status === 'Active' && m.role !== 'Guest')
  return <Modal title="Hand over the workspace" size="small" guard onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button>
    <button className="btn" disabled={busy || !to || name.trim().toLowerCase() !== me?.workspaceName.trim().toLowerCase()} onClick={() => run(async () => { await post('/roles/transfer-ownership', { memberId: to, confirmName: name }); onDone() }, 'Handed over. You are an admin now.')}>Hand over</button></>}>
    <p className="s-flat">They can then do everything, including changing your role. Only they can give it back.</p>
    <Field label="New owner" hint={people.length ? undefined : 'Nobody else has joined yet.'}>{id => <Select id={id} value={to} onChange={setTo} options={peopleOptions(people)} placeholder="Pick a person" />}</Field>
    <Field label={`Type ${me?.workspaceName} to confirm`}>{id => <input id={id} className="input" value={name} onChange={e => setName(e.target.value)} autoComplete="off" />}</Field>
  </Modal>
}
