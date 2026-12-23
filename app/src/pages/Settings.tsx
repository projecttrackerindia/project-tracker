import { useEffect, useState, type ReactNode } from 'react'
import { NavLink, useParams } from 'react-router-dom'
import { del, download, get, post, put } from '../api'
import { useAi } from '../ai'
import { Page } from '../Shell'
import { ago, fmtDate, isAdmin, useAction, useAuth, useData, useDirectory } from '../lib'
import type { Member, Office, Team, WorkspaceSettings } from '../types'
import Billing from './Billing'
import { Avatar, Bar, Empty, Field, Icon, Loading, Modal, Pill, Section, SwitchRow } from '../ui'

const MENU = [
  ['', 'Workspace'], ['team', 'Team & hours'], ['offices', 'Teams & offices'], ['report', 'Weekly report & reminders'],
  ['billing', 'Plan & billing'], ['assistant', 'Assistant'], ['profile', 'Your profile'], ['privacy', 'Privacy & your data'],
] as const
/** Sections only admins can change; others go straight to their profile. */
const ADMIN_ONLY = ['', 'offices', 'report', 'billing', 'assistant']
const DAYS = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']
const STATES: [string, string][] = [['AN', 'Andaman & Nicobar'], ['AP', 'Andhra Pradesh'], ['AR', 'Arunachal Pradesh'], ['AS', 'Assam'], ['BR', 'Bihar'], ['CH', 'Chandigarh'], ['CT', 'Chhattisgarh'], ['DL', 'Delhi'], ['GA', 'Goa'], ['GJ', 'Gujarat'], ['HR', 'Haryana'], ['HP', 'Himachal Pradesh'], ['JK', 'Jammu & Kashmir'], ['JH', 'Jharkhand'], ['KA', 'Karnataka'], ['KL', 'Kerala'], ['LA', 'Ladakh'], ['MP', 'Madhya Pradesh'], ['MH', 'Maharashtra'], ['MN', 'Manipur'], ['ML', 'Meghalaya'], ['MZ', 'Mizoram'], ['NL', 'Nagaland'], ['OD', 'Odisha'], ['PY', 'Puducherry'], ['PB', 'Punjab'], ['RJ', 'Rajasthan'], ['SK', 'Sikkim'], ['TN', 'Tamil Nadu'], ['TS', 'Telangana'], ['TR', 'Tripura'], ['UP', 'Uttar Pradesh'], ['UK', 'Uttarakhand'], ['WB', 'West Bengal']]

export default function Settings() {
  const { section: param } = useParams()
  const { me } = useAuth()
  const { status: ai } = useAi()
  const section = param ?? (isAdmin(me) ? '' : 'profile')
  const title = MENU.find(m => m[0] === section)?.[1] ?? 'Settings'
  const body: Record<string, ReactNode> = {
    '': <WorkspaceSection />, team: <TeamSection />, offices: <OfficesSection />, report: <ReportSection />, billing: <AdminOnly><Billing /></AdminOnly>, assistant: <AdminOnly><AssistantSection /></AdminOnly>, profile: <ProfileSection />, privacy: <PrivacySection />,
  }
  return (
    <Page compact eyebrow="Settings" title={title} subtitle={me?.workspaceName}>
      <div className="row" style={{ alignItems: 'flex-start' }}>
        <nav aria-label="Settings sections" className="stack set-nav">
          {MENU.filter(([k]) => (isAdmin(me) || !ADMIN_ONLY.includes(k)) && (k !== 'assistant' || ai?.available)).map(([k, l]) => <NavLink key={k} to={`/settings${k ? '/' + k : ''}`} end className={({ isActive }) => 'chip' + (isActive ? ' on' : '')} style={{ textDecoration: 'none', border: 0 }}>{l}</NavLink>)}
          <NavLink to="/org" className="chip" style={{ textDecoration: 'none', border: 0 }}>Org chart</NavLink>
          <NavLink to="/holidays" className="chip" style={{ textDecoration: 'none', border: 0 }}>Holidays & festivals</NavLink>
        </nav>
        <div className="stack" style={{ flex: '4 1 560px', gap: 16, minWidth: 0 }}>{body[section] ?? <Empty title="Not found" />}</div>
      </div>
    </Page>
  )
}

function useWorkspace() {
  const r = useData<WorkspaceSettings>('/workspace')
  const { run, busy } = useAction()
  const save = (patch: Partial<WorkspaceSettings>) => run(async () => { r.setData(await put<WorkspaceSettings>('/workspace', { ...r.data!, ...patch })) }, 'Saved.')
  return { ...r, save, busy }
}

function AdminOnly({ children }: { children: ReactNode }) {
  const { me } = useAuth()
  return isAdmin(me) ? <>{children}</> : <Empty title="Only admins can change this">Ask the owner of your workspace if something needs to change.</Empty>
}

function WorkspaceSection() {
  const { data: w, save, busy } = useWorkspace()
  const [form, setForm] = useState<WorkspaceSettings | null>(null)
  useEffect(() => { if (w) setForm(w) }, [w])
  if (!form) return <Loading rows={2} />
  const up = <K extends keyof WorkspaceSettings>(k: K, v: WorkspaceSettings[K]) => setForm(f => f && { ...f, [k]: v })
  return <AdminOnly>
    <Section title="Basics" white>
      <div className="form-grid">
        <Field label="Workspace name">{id => <input id={id} className="input" value={form.name} onChange={e => up('name', e.target.value)} maxLength={120} />}</Field>
        <Field label="Time zone" hint="Reports and reminders use this.">{id => <select id={id} className="select" value={form.timeZone} onChange={e => up('timeZone', e.target.value)}>
          {['Asia/Kolkata', 'Asia/Dubai', 'Asia/Singapore', 'Europe/London', 'America/New_York', 'America/Los_Angeles', 'Australia/Sydney'].map(z => <option key={z}>{z}</option>)}</select>}</Field>
        <Field label="Hours in a work day">{id => <input id={id} type="number" min="1" max="16" step="0.5" className="input" value={form.dailyHours} onChange={e => up('dailyHours', Number(e.target.value))} />}</Field>
        <Field label="Overtime above (hours a week)" hint="Shown in coral on reports.">{id => <input id={id} type="number" min="20" max="80" className="input" value={form.overtimeThresholdHours} onChange={e => up('overtimeThresholdHours', Number(e.target.value))} />}</Field>
      </div>
      <div className="field"><span className="label">Work days</span>
        <div className="chips">{DAYS.map((d, i) => { const bit = 1 << i, on = (form.workDays & bit) !== 0; return (
          <button key={d} type="button" className={'chip' + (on ? ' on' : '')} aria-pressed={on} onClick={() => up('workDays', on ? form.workDays & ~bit : form.workDays | bit)}>{d.slice(0, 3)}</button>)})}</div></div>
    </Section>
    <Section title="Who can see hours" white>
      {(['AdminsOnly', 'ManagersSeeTeam', 'Everyone'] as const).map(v => (
        <label key={v} className="card" style={{ display: 'flex', gap: 12, border: '1px solid var(--line)', cursor: 'pointer' }}>
          <input type="radio" name="vis" checked={form.hoursVisibility === v} onChange={() => up('hoursVisibility', v)} />
          <span><b>{v === 'AdminsOnly' ? 'Only admins' : v === 'ManagersSeeTeam' ? 'Managers see their own team' : 'Everyone sees everyone'}</b>
            <div className="small muted">{v === 'AdminsOnly' ? 'Each person sees their own hours. Admins see all.' : v === 'ManagersSeeTeam' ? 'Recommended. Managers see the people below them in the org chart.' : 'Fully open. Good for small teams that like transparency.'}</div></span>
        </label>))}
    </Section>
    <Section title="Festival themes" white>
      <SwitchRow title="Show festival themes" desc="The header changes colour on Diwali, Onam, Pongal and more, based on each office's state. Status colours never change." checked={form.festivalThemesEnabled} onChange={v => up('festivalThemesEnabled', v)} />
      <SwitchRow title="Let people turn themes off for themselves" checked={form.allowThemeOptOut} onChange={v => up('allowThemeOptOut', v)} />
    </Section>
    <button className="btn" style={{ alignSelf: 'flex-start' }} disabled={busy} onClick={() => save(form)}>Save changes</button>
  </AdminOnly>
}

/** Off until an owner or admin has read what is sent, to whom and where. */
function AssistantSection() {
  const { status: s, reload } = useAi()
  const { run, busy } = useAction()
  const [asking, setAsking] = useState(false)
  const [read, setRead] = useState(false)
  if (!s) return <Loading rows={2} />
  if (!s.available) return <Empty title="The assistant isn't set up yet">It will show up here once it is ready.</Empty>
  const set = (enabled: boolean) => run(async () => { await put('/ai/enabled', { enabled, understood: enabled }); setAsking(false); setRead(false); reload() }, enabled ? 'The assistant is on.' : 'The assistant is off. Nothing more is sent.')
  const notice = <ul className="plain">
    <li><b>What is sent:</b> what a person types to the assistant, and the projects, tasks, comments, names, job titles, dates away and that person's own time notes needed to answer. Hours only if that person may already see them.</li>
    <li><b>What is never sent:</b> chat messages, files, leave reasons, and the email addresses and phone numbers in people's profiles.</li>
    <li><b>To whom:</b> Anthropic, the company that makes Claude. It does not train its models on this. It normally deletes it within 30 days, and keeps it longer only if it suspects misuse or the law requires it.</li>
    <li><b>Where:</b> outside India. Your data is still stored in India, but these requests leave the country.</li>
    <li><b>What we keep:</b> how many requests each person made and what they cost. Never the questions or the answers.</li>
  </ul>
  return <>
    <Section title="Assistant" white>
      <SwitchRow title="Let people use the assistant" desc="It plans projects, turns notes into tasks, helps start the day and answers questions about the work." checked={s.enabled} onChange={v => (v ? setAsking(true) : set(false))} />
      <p style={{ margin: 0 }}>It only suggests. A person checks everything before it is saved. It does not score or compare people.</p>
      {s.enabled && <div><div className="spread" style={{ marginBottom: 8 }}><b>{s.used} request{s.used === 1 ? '' : 's'} this month</b><span className="muted">of {s.allowance}</span></div>
        <Bar label="Assistant requests used" grey value={(s.used / Math.max(1, s.allowance)) * 100} />
        <p className="small muted" style={{ margin: '8px 0 0' }}>Shared by everyone in the workspace. It starts again on {fmtDate(s.renewsOn)}.{!s.perPerson && ' Paid plans get more.'}</p></div>}
      {s.paused && <div className="card yellow">The assistant is resting for now. Everything else works as usual.</div>}
    </Section>
    <Section title="What happens to your data" white>{notice}<p className="small muted" style={{ margin: 0 }}>Turning it on or off is written to the activity log. More in our <a href="/legal/privacy">Privacy policy</a>.</p></Section>
    {asking && <Modal title="Turn on the assistant?" onClose={() => setAsking(false)} footer={<><button className="btn ghost" onClick={() => setAsking(false)}>Not now</button><button className="btn" disabled={busy || !read} onClick={() => set(true)}>Turn it on</button></>}>
      {notice}
      <label style={{ display: 'flex', gap: 12, alignItems: 'flex-start' }}><input type="checkbox" checked={read} onChange={e => setRead(e.target.checked)} style={{ width: 20, height: 20, flex: 'none' }} /><span>I have read this and agree for my workspace. I will tell my team.</span></label>
    </Modal>}
  </>
}

function TeamSection() {
  const { me } = useAuth()
  const { members, byId, reload } = useDirectory()
  const { data: teams } = useData<Team[]>('/teams')
  const { data: offices } = useData<Office[]>('/offices')
  const [inviteOpen, setInviteOpen] = useState(false)
  const [edit, setEdit] = useState<Member | null>(null)
  const { run } = useAction()
  return <>
    <Section title={`${members.length} people`} white action={isAdmin(me) && <button className="btn small" onClick={() => setInviteOpen(true)}><Icon name="plus" size={14} />Invite</button>}>
      <div style={{ overflowX: 'auto' }} tabIndex={0} role="region" aria-label="Team table, scrolls sideways">
        <p className="small muted phone-only" style={{ margin: 0, position: 'sticky', left: 0 }}>Swipe the table sideways to see more.</p>
        <table className="grid-week">
          <thead><tr><th>Person</th><th>Role</th><th>Reports to</th><th className="hide-phone">Team</th><th className="num">Hours/week</th><th /></tr></thead>
          <tbody>{members.map(m => (
            <tr key={m.id}>
              <td style={{ minWidth: 220 }}><span style={{ display: 'flex', gap: 10, alignItems: 'center' }}><Avatar name={m.name} color={m.avatarColor} />
                <span><b>{m.name}</b>{m.status === 'Invited' && <Pill tone="yellow">Invited</Pill>}<div className="small muted">{m.title ? `${m.title} · ` : ''}{m.email}</div></span></span></td>
              <td>{m.role}</td>
              <td>{byId(m.reportsToMemberId)?.name ?? <span className="muted">—</span>}</td>
              <td className="hide-phone">{teams?.find(t => t.id === m.teamId)?.name ?? <span className="muted">—</span>}</td>
              <td className="num">{m.weeklyHours}</td>
              <td>{isAdmin(me) && <button className="link-btn small" onClick={() => setEdit(m)}>Edit</button>}</td>
            </tr>))}</tbody>
        </table>
      </div>
    </Section>
    {inviteOpen && <InviteModal teams={teams ?? []} offices={offices ?? []} onClose={() => setInviteOpen(false)} onDone={reload} />}
    {edit && <EditMemberModal member={edit} teams={teams ?? []} offices={offices ?? []} onClose={() => setEdit(null)} onDone={reload}
      onRemove={() => { if (confirm(`Remove ${edit.name}? They lose access right away. Their hours and tasks stay.`)) run(async () => { await del(`/members/${edit.id}`); setEdit(null); reload() }, 'Removed.') }} />}
  </>
}

function InviteModal({ teams, offices, onClose, onDone }: { teams: Team[]; offices: Office[]; onClose: () => void; onDone: () => void }) {
  const { members } = useDirectory()
  const { me } = useAuth()
  const [emails, setEmails] = useState('')
  const [role, setRole] = useState('Member')
  const [manager, setManager] = useState(me?.memberId ?? '')
  const [team, setTeam] = useState('')
  const [office, setOffice] = useState('')
  const [hours, setHours] = useState('40')
  const { run, busy } = useAction()
  const list = emails.split(/[\s,;]+/).filter(Boolean)
  return (
    <Modal title="Invite people" onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button>
      <button className="btn" disabled={busy || !list.length} onClick={() => run(async () => {
        await post('/members/invite', { emails: list, role, reportsToMemberId: manager || null, teamId: team || null, officeId: office || null, weeklyHours: Number(hours) }); onDone(); onClose()
      }, `Invited ${list.length}.`)}>Send {list.length || ''} invite{list.length === 1 ? '' : 's'}</button></>}>
      <Field label="Emails" hint="Separate with commas or new lines.">{id => <textarea id={id} className="textarea" value={emails} onChange={e => setEmails(e.target.value)} />}</Field>
      <div className="form-grid">
        <Field label="Role">{id => <select id={id} className="select" value={role} onChange={e => setRole(e.target.value)}><option>Member</option><option>Lead</option>{me?.role === 'Owner' && <option>Admin</option>}</select>}</Field>
        <Field label="Reports to">{id => <select id={id} className="select" value={manager} onChange={e => setManager(e.target.value)}><option value="">No one</option>{members.map(m => <option key={m.id} value={m.id}>{m.name}</option>)}</select>}</Field>
        <Field label="Team">{id => <select id={id} className="select" value={team} onChange={e => setTeam(e.target.value)}><option value="">None</option>{teams.map(t => <option key={t.id} value={t.id}>{t.name}</option>)}</select>}</Field>
        <Field label="Office" hint="Sets local holidays and festivals.">{id => <select id={id} className="select" value={office} onChange={e => setOffice(e.target.value)}><option value="">None</option>{offices.map(o => <option key={o.id} value={o.id}>{o.city}</option>)}</select>}</Field>
        <Field label="Hours a week">{id => <input id={id} type="number" min="0" max="80" className="input" value={hours} onChange={e => setHours(e.target.value)} />}</Field>
      </div>
      <p className="small muted" style={{ margin: 0 }}>Roles: <b>Member</b> works on tasks. <b>Lead</b> also creates projects and approves their team. <b>Admin</b> manages settings and people.</p>
    </Modal>
  )
}

function EditMemberModal({ member, teams, offices, onClose, onDone, onRemove }: { member: Member; teams: Team[]; offices: Office[]; onClose: () => void; onDone: () => void; onRemove: () => void }) {
  const { members } = useDirectory()
  const { me } = useAuth()
  const [v, setV] = useState({ role: member.role, title: member.title, reportsTo: member.reportsToMemberId ?? '', backup: member.backupApproverMemberId ?? '', team: member.teamId ?? '', office: member.officeId ?? '', hours: String(member.weeklyHours) })
  const { run, busy } = useAction()
  const others = members.filter(m => m.id !== member.id)
  return (
    <Modal title={member.name} onClose={onClose} footer={<>
      {member.id !== me?.memberId && member.role !== 'Owner' && <button className="btn ghost" style={{ marginRight: 'auto', color: '#b3261e' }} onClick={onRemove}>Remove</button>}
      <button className="btn ghost" onClick={onClose}>Cancel</button>
      <button className="btn" disabled={busy} onClick={() => run(async () => {
        await put(`/members/${member.id}`, { role: v.role, title: v.title, reportsToMemberId: v.reportsTo || null, clearManager: !v.reportsTo, backupApproverMemberId: v.backup || null, teamId: v.team || null, officeId: v.office || null, weeklyHours: Number(v.hours) })
        onDone(); onClose()
      }, 'Saved.')}>Save</button></>}>
      <div className="form-grid">
        <Field label="Job title">{id => <input id={id} className="input" value={v.title} onChange={e => setV({ ...v, title: e.target.value })} maxLength={80} />}</Field>
        <Field label="Role">{id => <select id={id} className="select" value={v.role} disabled={member.role === 'Owner'} onChange={e => setV({ ...v, role: e.target.value as Member['role'] })}>
          <option>Member</option><option>Lead</option><option>Admin</option>{member.role === 'Owner' && <option>Owner</option>}</select>}</Field>
        <Field label="Reports to" hint="Their timesheets and leave go to this person.">{id => <select id={id} className="select" value={v.reportsTo} onChange={e => setV({ ...v, reportsTo: e.target.value })}><option value="">No one</option>{others.map(m => <option key={m.id} value={m.id}>{m.name}</option>)}</select>}</Field>
        <Field label="Backup approver" hint="Approves for them when they're on leave.">{id => <select id={id} className="select" value={v.backup} onChange={e => setV({ ...v, backup: e.target.value })}><option value="">None</option>{others.map(m => <option key={m.id} value={m.id}>{m.name}</option>)}</select>}</Field>
        <Field label="Team">{id => <select id={id} className="select" value={v.team} onChange={e => setV({ ...v, team: e.target.value })}><option value="">None</option>{teams.map(t => <option key={t.id} value={t.id}>{t.name}</option>)}</select>}</Field>
        <Field label="Office">{id => <select id={id} className="select" value={v.office} onChange={e => setV({ ...v, office: e.target.value })}><option value="">None</option>{offices.map(o => <option key={o.id} value={o.id}>{o.city}</option>)}</select>}</Field>
        <Field label="Hours a week" hint="Part-time? Lower this and their target follows.">{id => <input id={id} type="number" min="0" max="80" className="input" value={v.hours} onChange={e => setV({ ...v, hours: e.target.value })} />}</Field>
      </div>
    </Modal>
  )
}

function OfficesSection() {
  const { members } = useDirectory()
  const { data: teams, reload: rt } = useData<Team[]>('/teams')
  const { data: offices, reload: ro } = useData<Office[]>('/offices')
  const [team, setTeam] = useState({ name: '', head: '' })
  const [office, setOffice] = useState({ city: '', state: 'KA' })
  const { run, busy } = useAction()
  return <AdminOnly>
    <Section title="Teams" white>
      {teams?.map(t => <div key={t.id} className="card spread" style={{ border: '1px solid var(--line)' }}><span><span style={{ display: 'inline-block', width: 10, height: 10, borderRadius: 3, background: t.color, marginRight: 8 }} /><b>{t.name}</b>{t.headMemberId && <span className="small muted"> · led by {members.find(m => m.id === t.headMemberId)?.name}</span>}</span>
        <button className="link-btn small" onClick={() => run(async () => { await del(`/teams/${t.id}`); rt() })}>Remove</button></div>)}
      <form className="form-grid" onSubmit={e => { e.preventDefault(); run(async () => { await post('/teams', { name: team.name, headMemberId: team.head || null }); setTeam({ name: '', head: '' }); rt() }, 'Team added.') }}>
        <Field label="New team">{id => <input id={id} className="input" value={team.name} onChange={e => setTeam({ ...team, name: e.target.value })} placeholder="e.g. Engineering" required />}</Field>
        <Field label="Team head">{id => <select id={id} className="select" value={team.head} onChange={e => setTeam({ ...team, head: e.target.value })}><option value="">None</option>{members.map(m => <option key={m.id} value={m.id}>{m.name}</option>)}</select>}</Field>
        <button className="btn" style={{ alignSelf: 'end' }} disabled={busy}>Add team</button>
      </form>
    </Section>
    <Section title="Offices" white>
      <p className="small muted" style={{ margin: 0 }}>Each office's state decides its regional holidays and festival themes (e.g. Onam for Kerala, Pongal for Tamil Nadu).</p>
      {offices?.map(o => <div key={o.id} className="card spread" style={{ border: '1px solid var(--line)' }}><span><b>{o.city}</b> <span className="small muted">· {STATES.find(s => s[0] === o.stateCode)?.[1] ?? o.stateCode}</span></span>
        <button className="link-btn small" onClick={() => run(async () => { await del(`/offices/${o.id}`); ro() })}>Remove</button></div>)}
      <form className="form-grid" onSubmit={e => { e.preventDefault(); run(async () => { await post('/offices', { city: office.city, stateCode: office.state }); setOffice({ city: '', state: office.state }); ro() }, 'Office added.') }}>
        <Field label="City">{id => <input id={id} className="input" value={office.city} onChange={e => setOffice({ ...office, city: e.target.value })} placeholder="e.g. Bengaluru" required />}</Field>
        <Field label="State">{id => <select id={id} className="select" value={office.state} onChange={e => setOffice({ ...office, state: e.target.value })}>{STATES.map(([c, n]) => <option key={c} value={c}>{n}</option>)}</select>}</Field>
        <button className="btn" style={{ alignSelf: 'end' }} disabled={busy}>Add office</button>
      </form>
    </Section>
  </AdminOnly>
}

function ReportSection() {
  const { data: w, save, busy } = useWorkspace()
  const [f, setF] = useState<WorkspaceSettings | null>(null)
  useEffect(() => { if (w) setF(w) }, [w])
  if (!f) return <Loading rows={2} />
  const up = <K extends keyof WorkspaceSettings>(k: K, v: WorkspaceSettings[K]) => setF(x => x && { ...x, [k]: v })
  return <AdminOnly>
    <Section title="Weekly report email" white>
      <SwitchRow title="Send the weekly report" desc="A short summary of hours, tasks done and what's late, by email." checked={f.weeklyReportEnabled} onChange={v => up('weeklyReportEnabled', v)} />
      <div className="form-grid">
        <Field label="Day">{id => <select id={id} className="select" value={f.weeklyReportDay} onChange={e => up('weeklyReportDay', e.target.value)}>{DAYS.map(d => <option key={d}>{d}</option>)}</select>}</Field>
        <Field label="Time">{id => <input id={id} type="time" className="input" value={f.weeklyReportTime.slice(0, 5)} onChange={e => up('weeklyReportTime', e.target.value)} />}</Field>
        <Field label="Who gets the full report" hint="Others get their own personal summary.">{id => <select id={id} className="select" value={f.weeklyReportAudience} onChange={e => up('weeklyReportAudience', e.target.value)}>
          <option value="LeadsOnly">Leads and admins</option><option value="Everyone">Everyone (if hours are visible to all)</option></select>}</Field>
      </div>
    </Section>
    <Section title="Timesheet reminders" white>
      <div className="form-grid">
        <Field label="Timesheets due on">{id => <select id={id} className="select" value={f.timesheetDueDay} onChange={e => up('timesheetDueDay', e.target.value)}>{DAYS.map(d => <option key={d}>{d}</option>)}</select>}</Field>
        <Field label="By" hint="A reminder goes out 2 hours before.">{id => <input id={id} type="time" className="input" value={f.timesheetDueTime.slice(0, 5)} onChange={e => up('timesheetDueTime', e.target.value)} />}</Field>
      </div>
      <p className="small muted" style={{ margin: 0 }}>Reminders arrive in the app, and on WhatsApp for people who turn it on in their profile.</p>
    </Section>
    <button className="btn" style={{ alignSelf: 'flex-start' }} disabled={busy} onClick={() => save(f)}>Save changes</button>
  </AdminOnly>
}

/** Waits for the saved details, so a slow connection can never overwrite what someone has started typing. */
function ProfileSection() {
  const { me } = useAuth()
  const m = useDirectory().byId(me?.memberId)
  return m ? <ProfileForm m={m} /> : <Loading rows={2} />
}

function ProfileForm({ m }: { m: Member }) {
  const { me, reloadMe } = useAuth()
  const { reload } = useDirectory()
  const [v, setV] = useState({ name: me?.name ?? '', phone: m.phone ?? '', whatsAppOptIn: m.whatsAppOptIn ?? false, themeOptOut: me?.themeOptOut ?? false })
  const { run, busy } = useAction()
  return <>
    <Section title="You" white>
      <div className="form-grid">
        <Field label="Name">{id => <input id={id} className="input" value={v.name} onChange={e => setV({ ...v, name: e.target.value })} maxLength={120} />}</Field>
        <Field label="Email" hint="Sign-in codes go here.">{id => <input id={id} className="input" value={me?.email ?? ''} disabled />}</Field>
        <Field label="Mobile number" hint="With country code, e.g. +91 98765 43210. Used only for WhatsApp reminders.">{id => <input id={id} className="input" type="tel" value={v.phone} onChange={e => setV({ ...v, phone: e.target.value })} autoComplete="tel" />}</Field>
      </div>
      <SwitchRow title="WhatsApp reminders" desc="Timesheet reminders on WhatsApp. Turn this off here any time." checked={v.whatsAppOptIn} onChange={x => setV({ ...v, whatsAppOptIn: x })} />
      <SwitchRow title="Turn off festival themes for me" checked={v.themeOptOut} onChange={x => setV({ ...v, themeOptOut: x })} />
      <button className="btn" style={{ alignSelf: 'flex-start' }} disabled={busy} onClick={() => run(async () => {
        await put('/me/profile', { name: v.name, phone: v.phone || null, whatsAppOptIn: v.whatsAppOptIn && !!v.phone, themeOptOut: v.themeOptOut }); await reloadMe(); reload()
      }, 'Profile saved.')}>Save</button>
    </Section>
  </>
}

function PrivacySection() {
  const { me } = useAuth()
  const { status: ai } = useAi()
  const { run, busy } = useAction()
  const [audit, setAudit] = useState<{ id: number; action: string; at: string; detail: string; actorName?: string }[] | null>(null)
  const [confirmDelete, setConfirmDelete] = useState(false)
  return <>
    <Section title="How we protect your data" white>
      {[
        ['shield', 'Stored in India', `Your data is stored in secure data centres in India, with daily encrypted backups.${ai?.enabled ? ' The assistant is on in your workspace: what it needs for an answer is processed outside India by Anthropic.' : ''}`],
        ['lock', 'Encrypted, with quantum-safe connections', 'Messages, files, comments and leave reasons are encrypted with a key unique to your workspace. Connections use post-quantum key exchange where your browser supports it.'],
        ['user', 'No spying', 'We never record screens, keystrokes, apps or location. Hours come only from what people log or the timer they start.'],
        ['check', 'Your rights (DPDP Act 2023)', 'Download everything about you, correct it, or ask us to delete it. We never sell data or use it for ads.'],
      ].map(([icon, t, d]) => <div key={t} style={{ display: 'flex', gap: 14 }}><span className="tile-icon sand" style={{ flex: 'none' }}><Icon name={icon} /></span><span><b>{t}</b><div className="small muted">{d}</div></span></div>)}
    </Section>
    <Section title="Your data" white>
      <div className="chips">
        <button className="btn" disabled={busy} onClick={() => run(() => download('/me/export', 'my-data.json'), 'Your data is downloading.')}><Icon name="download" size={16} />Download my data</button>
        <button className="btn ghost" onClick={() => setConfirmDelete(true)}>Ask to delete my account</button>
      </div>
      <p className="small muted" style={{ margin: 0 }}>To correct anything, edit it in <a href="/settings/profile">Your profile</a>, or ask an admin. For questions or complaints, email <b>support@projecttracker.in</b> or contact the Grievance Officer listed in our <a href="/legal/privacy">Privacy policy</a>.</p>
    </Section>
    {isAdmin(me) && <Section title="Activity log" white action={<button className="link-btn small" onClick={() => get<typeof audit>('/audit').then(setAudit)}>Show</button>}>
      <p className="small muted" style={{ margin: 0 }}>Who invited, removed, exported or changed settings. Kept for one year.</p>
      {audit?.slice(0, 100).map(a => <div key={a.id} className="spread small" style={{ borderBottom: '1px solid var(--line)', padding: '6px 0' }}><span><b>{a.actorName ?? 'Someone'}</b> {a.action.replace(/[._]/g, ' ')} {a.detail}</span><span className="muted">{ago(a.at)}</span></div>)}
    </Section>}
    {confirmDelete && <Modal title="Delete your account?" onClose={() => setConfirmDelete(false)} footer={<><button className="btn ghost" onClick={() => setConfirmDelete(false)}>Keep my account</button>
      <button className="btn danger" disabled={busy} onClick={() => run(async () => { await post('/me/delete-request'); setConfirmDelete(false) }, "Request sent. We'll confirm by email within 30 days.")}>Send delete request</button></>}>
      <p style={{ margin: 0 }}>We'll remove your profile and personal details within 30 days and email you when it's done. Your company may keep work records like hours and tasks, without your name, where the law requires it.</p>
    </Modal>}
  </>
}
