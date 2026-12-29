/* oxlint-disable react/jsx-key -- Table gives every cell its own key */
import { useEffect, useMemo, useState, type FormEvent, type ReactNode } from 'react'
import { Link, Navigate, NavLink, useParams } from 'react-router-dom'
import { del, download, get, post, put } from '../api'
import { AiNotice } from '../agents'
import { useAi } from '../ai'
import { Checkbox, Menu, NumberField, Segmented, Select, TimePicker, useConfirm, type Option } from '../controls'
import { HeaderLookSelect } from '../daily'
import { Page } from '../Shell'
import { ago, changed, firstName, askWho, can, fmtDate, isAdmin, isGuest, prefetch, useAction, useAuth, useData, useDirectory, useToast } from '../lib'
import { useShown } from '../lists'
import { managerOptions, peopleOptions, PersonCell, SaveBar, SearchBox, SetRow, Table, useDraft, useParam, usePhone } from '../settings-ui'
import { NotificationSettings, WorkHoursRow } from '../notify-settings'
import type { Me, Member, Office, Role, Team, WorkspaceSettings } from '../types'
import { useSpace } from '../files/parts'
import { above, AccessCard, roleOptions } from '../access'
import type { Permission } from '../lib'
import { BlockedPeople, ReportsSection } from '../safety'
import { CloseSection, DeleteAccountRow, DeletionRequests, DevicesSection, FormerPeople, LeaveRulesSection, RemoveModal } from './Account'
import Billing from './Billing'
import { SpaceUsed } from './Files'
import { EmailSettings } from './Emails'
import Roles from './Roles'
import Statuses from './Statuses'
import SecurityRules from './SecurityRules'
import { Avatar, Bar, Empty, Field, Icon, Loading, Modal, Pill, Section, SwitchRow } from '../ui'

interface Item { key: string; label: string; icon: string; about: string; /** Shown to people whose role includes this. */ needs?: Permission | 'admin' | 'staff' | 'owner'; to?: string }
const GROUPS: [string, Item[]][] = [
  ['You', [
    { key: 'profile', label: 'Your profile', icon: 'user', about: 'Your name, mobile number and reminders.' },
    { key: 'devices', label: 'Sign-in & devices', icon: 'shield', about: 'Your email address, and where you are signed in.' },
    { key: 'emails', label: 'Notifications & email', icon: 'bell', about: 'What reaches you, how, and when to stay quiet.' },
    { key: 'privacy', label: 'Privacy & your data', icon: 'lock', about: 'What we keep, and how to download or delete it.' },
  ]],
  ['Workspace', [
    { key: 'workspace', label: 'General', icon: 'settings', about: 'Name, work days and who can see hours.', needs: 'workspace.settings' },
    { key: 'team', label: 'Team & hours', icon: 'org', about: "Everyone in the workspace, their role and weekly hours.", needs: 'staff' },
    { key: 'roles', label: 'Roles & permissions', icon: 'shield', about: 'What each role can do, and who can see projects.', needs: 'admin' },
    { key: 'statuses', label: 'Statuses & priority', icon: 'board', about: 'Your own names for the steps of work, and for priorities.', needs: 'admin' },
    { key: 'security', label: 'Security', icon: 'lock', about: 'Who can be invited, the second step, and how long people stay signed in.', needs: 'owner' },
    { key: 'reports', label: 'Reported messages', icon: 'chat', about: 'What people reported in chat.', needs: 'admin' },
    { key: 'leave', label: 'Leave rules', icon: 'leave', about: 'Kinds of leave, days a year and what carries over.', needs: 'people.manage' },
    { key: 'offices', label: 'Teams & offices', icon: 'home', about: "Groups of people, and the offices that decide local holidays.", needs: 'places.manage' },
    { key: 'report', label: 'Weekly report & reminders', icon: 'chart', about: 'When the report and timesheet reminders go out.', needs: 'workspace.settings' },
    { key: 'assistant', label: 'AI agents', icon: 'spark', about: 'Turn it on or off, and see what it is sent.', needs: 'workspace.settings' },
    { key: 'billing', label: 'Plan & billing', icon: 'folder', about: 'Your plan, seats and payments.', needs: 'billing.manage' },
    { key: 'close', label: 'Download & close', icon: 'archive', about: 'Take everything with you, or close the workspace.', needs: 'owner' },
  ]],
  ['People', [
    { key: 'org', label: 'Org chart', icon: 'org', about: 'Who reports to whom.', to: '/org', needs: 'staff' },
    { key: 'holidays', label: 'Holidays & festivals', icon: 'sun', about: 'Days off and festival themes.', to: '/holidays' },
  ]],
]
const DAYS = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']
const dayOptions = DAYS.map(d => ({ value: d, label: d }))
const STATES: [string, string][] = [['AN', 'Andaman & Nicobar'], ['AP', 'Andhra Pradesh'], ['AR', 'Arunachal Pradesh'], ['AS', 'Assam'], ['BR', 'Bihar'], ['CH', 'Chandigarh'], ['CT', 'Chhattisgarh'], ['DL', 'Delhi'], ['GA', 'Goa'], ['GJ', 'Gujarat'], ['HR', 'Haryana'], ['HP', 'Himachal Pradesh'], ['JK', 'Jammu & Kashmir'], ['JH', 'Jharkhand'], ['KA', 'Karnataka'], ['KL', 'Kerala'], ['LA', 'Ladakh'], ['MP', 'Madhya Pradesh'], ['MH', 'Maharashtra'], ['MN', 'Manipur'], ['ML', 'Meghalaya'], ['MZ', 'Mizoram'], ['NL', 'Nagaland'], ['OD', 'Odisha'], ['PY', 'Puducherry'], ['PB', 'Punjab'], ['RJ', 'Rajasthan'], ['SK', 'Sikkim'], ['TN', 'Tamil Nadu'], ['TS', 'Telangana'], ['TR', 'Tripura'], ['UP', 'Uttar Pradesh'], ['UK', 'Uttarakhand'], ['WB', 'West Bengal']]
const stateName = (code: string) => STATES.find(s => s[0] === code)?.[1] ?? code

/** Desktop: menu on the left, section on the right. Phones: the menu is its own page and each section leads back to it. */
export default function Settings() {
  const { section: param } = useParams()
  const { me } = useAuth()
  const { status: ai } = useAi()
  const small = usePhone()
  const open = (i?: Item) => !i?.needs || (i.needs === 'owner' ? me?.role === 'Owner' : i.needs === 'admin' ? isAdmin(me) : i.needs === 'staff' ? !isGuest(me) : can(me, i.needs))
  const groups = GROUPS.map(([name, items]) => [name, items.filter(i => open(i) && (i.key !== 'assistant' || ai?.available))] as const)
  // Everything the sections show, fetched once on the way in, so moving between them is instant.
  const admin = isAdmin(me), guest = isGuest(me), owner = me?.role === 'Owner'
  useEffect(() => { prefetch(['/workspace', '/auth/sessions', '/me/delete-request', '/me/emails', '/alerts', '/me/receipts', '/me/second-step', '/me/invitations', ...(guest ? [] : ['/teams', '/offices']), ...(admin ? ['/billing', '/roles', '/leave/rules', '/reports', '/work-style'] : []), ...(owner ? ['/workspace/security'] : [])]) }, [admin, guest, owner])
  const section = param ?? ''
  const item = GROUPS.flatMap(g => g[1]).find(i => i.key === section && !i.to)
  const body: Record<string, ReactNode> = {
    workspace: <WorkspaceSection />, team: <TeamSection />, offices: <OfficesSection />, report: <ReportSection />, roles: <Roles />, statuses: <Statuses />, billing: <Billing />, assistant: <AssistantSection />, profile: <ProfileSection />, devices: <DevicesSection />, leave: <LeaveRulesSection />, security: <SecurityRules />, close: <CloseSection />, emails: <><NotificationSettings /><EmailSettings /></>, privacy: <PrivacySection />, reports: <ReportsSection />,
  }
  const menu = groups.map(([name, items]) => <div key={name} className="set-group"><h2>{name}</h2>
    {items.map(i => <NavLink key={i.key} to={i.to ?? `/settings/${i.key}`} className={!small && i.key === section ? 'on' : ''} aria-current={!small && i.key === section ? 'page' : undefined}>
      <Icon name={i.icon} size={18} /><span className="set-name">{i.label}{small && <small>{i.about}</small>}</span>{small && <Icon name="right" size={16} />}</NavLink>)}</div>)
  if (!section && !small) return <Navigate to={`/settings/${can(me, 'workspace.settings') ? 'workspace' : 'profile'}`} replace />
  if (!section) return <Page back={{ to: '/', label: 'Home' }} title="Settings" subtitle={me?.workspaceName}><nav aria-label="Settings sections" className="set-list">{menu}</nav></Page>
  const content = !item ? <Empty title="There's no such setting" action={<Link to="/settings" className="btn">All settings</Link>}>The link may be old.</Empty>
    : !open(item) ? <Empty title="This isn't part of your role">{askWho(me, 'if something needs to change')}</Empty> : body[section]
  return (
    <Page back={small ? { to: '/settings', label: 'Settings' } : { to: '/', label: 'Home' }} title={small ? item?.label ?? 'Settings' : 'Settings'} subtitle={small ? item?.about : me?.workspaceName}>
      <div className="set-page">
        {!small && <nav aria-label="Settings sections" className="set-menu">{menu}</nav>}
        <div className="set-body">
          {!small && item && <div className="set-title"><h2>{item.label}</h2><p>{item.about}</p></div>}
          {content}
        </div>
      </div>
    </Page>
  )
}

/* ---------------- Workspace ---------------- */
function useWorkspace() {
  const { data, setData } = useData<WorkspaceSettings>('/workspace')
  const { reloadMe } = useAuth()
  const { run, busy } = useAction()
  const draft = useDraft(data)
  const save = () => run(async () => {
    const next = { ...data!, ...draft.patch }
    // Number boxes hold text while someone types; an empty one keeps the saved number.
    const num = (k: 'dailyHours' | 'overtimeThresholdHours') => (String(next[k]) === '' ? data![k] : Number(next[k]))
    setData(await put<WorkspaceSettings>('/workspace', { ...next, dailyHours: num('dailyHours'), overtimeThresholdHours: num('overtimeThresholdHours') }))
    draft.reset()
    if (draft.patch.name !== undefined) await reloadMe()
    changed()
  }, 'Saved.')
  return { form: draft.form, set: draft.set, bar: <SaveBar dirty={draft.dirty} busy={busy} onSave={save} onReset={draft.reset} blocked={!draft.form?.name.trim()} /> }
}

/** Every time zone the browser knows, with the ones our teams use first. */
let zones: Option[] | null = null
function zoneOptions(now: string): Option[] {
  zones ??= (() => {
    const first = ['Asia/Kolkata', 'Asia/Dubai', 'Asia/Singapore', 'Europe/London', 'America/New_York', 'America/Los_Angeles', 'Australia/Sydney']
    const all = ((Intl as unknown as { supportedValuesOf?: (k: string) => string[] }).supportedValuesOf?.('timeZone') ?? []).filter(z => z.includes('/') && z !== 'Asia/Calcutta' && !first.includes(z))
    return [...first, ...all].map(z => {
      const [region, ...rest] = z.split('/')
      const offset = new Intl.DateTimeFormat('en-US', { timeZone: z, timeZoneName: 'shortOffset' }).formatToParts().find(p => p.type === 'timeZoneName')?.value
      return { value: z, label: z === 'Asia/Kolkata' ? 'India (Kolkata)' : rest.reverse().join(', ').replace(/_/g, ' '), hint: `${region.replace(/_/g, ' ')} · ${offset}` }
    })
  })()
  return !now || zones.some(z => z.value === now) ? zones : [{ value: now, label: now }, ...zones]
}

const PROGRAMS = [
  { value: 'NotAllowed', label: 'Not allowed', about: 'Recommended. Installers, programs and scripts that run on a double-click are refused, also inside a zip.' },
  { value: 'LockedZipOnly', label: 'Only inside a locked zip', about: 'The zip must have a password, so nobody starts one by accident. Other zips with programs are refused.' },
  { value: 'Warn', label: 'Warn before opening', about: 'People can share them, in a zip or not, without a password. Everyone sees a warning first.' },
]
const SEE = [
  ['AdminsOnly', 'Only admins', 'Each person sees their own hours. Admins see all.'],
  ['ManagersSeeTeam', 'Managers see their own team', 'Recommended. Managers see the people below them in the org chart.'],
  ['Everyone', 'Everyone sees everyone', 'Fully open. Good for small teams that like it that way.'],
] as const
function WorkspaceSection() {
  const { me } = useAuth()
  const { form: f, set, bar } = useWorkspace()
  const { data: space } = useSpace()
  const tz = useMemo(() => zoneOptions(f?.timeZone ?? ''), [f?.timeZone])
  if (!f) return <Loading rows={3} />
  return <>
    <Section title="Basics" white><div className="set-rows">
      <SetRow label="Workspace name" error={f.name.trim() ? undefined : 'Give your workspace a name.'}>{id => <input id={id} className="input" value={f.name} onChange={e => set({ name: e.target.value })} maxLength={120} />}</SetRow>
      <SetRow label="Time zone" hint="Reports and reminders use this.">{id => <Select id={id} value={f.timeZone} onChange={timeZone => set({ timeZone })} options={tz} />}</SetRow>
      <div className="set-row wide"><div className="field"><span className="label" id="work-days">Work days</span><span className="hint">Weekly targets count these days only.</span>
        <div className="set-ctl s-days" role="group" aria-labelledby="work-days">{DAYS.map((d, i) => { const bit = 1 << i, on = (f.workDays & bit) !== 0; return (
          <button key={d} type="button" aria-label={d} aria-pressed={on} disabled={on && f.workDays === bit} onClick={() => set({ workDays: f.workDays ^ bit })}>{d.slice(0, 3)}</button>) })}</div></div></div>
      <WorkHoursRow />
      <SetRow label="Hours in a work day">{id => <NumberField id={id} value={String(f.dailyHours)} onChange={v => set({ dailyHours: v as unknown as number })} min={1} max={16} step={0.5} suffix="hours" />}</SetRow>
      <SetRow label="Overtime above (hours a week)" hint="Shown in coral on reports.">{id => <NumberField id={id} value={String(f.overtimeThresholdHours)} onChange={v => set({ overtimeThresholdHours: v as unknown as number })} min={20} max={80} suffix="hours" />}</SetRow>
    </div></Section>
    {isAdmin(me) && <Section title="Who can see hours" white>
      <div className="s-choices" role="radiogroup" aria-label="Who can see hours">{SEE.map(([v, t, d]) => <label key={v} className={f.hoursVisibility === v ? 'on' : ''}>
        <input type="radio" name="vis" checked={f.hoursVisibility === v} onChange={() => set({ hoursVisibility: v })} /><span><b>{t}</b><small>{d}</small></span></label>)}</div>
    </Section>}
    <Section title="Files" white><div className="set-rows">
      <SetRow label="Programs and scripts" hint={PROGRAMS.find(p => p.value === (f.programFiles ?? 'NotAllowed'))!.about}>{id => <Select id={id} value={f.programFiles ?? 'NotAllowed'} onChange={v => set({ programFiles: v as WorkspaceSettings['programFiles'] })} options={PROGRAMS} />}</SetRow>
    </div>
      <p className="small muted s-flat">Every file is checked before anyone else can open it, and dangerous ones are erased. Source code can always be shared.</p>
      {space?.used != null && space.quota != null && <SpaceUsed used={space.used} quota={space.quota} />}</Section>
    <Section title="Festival themes" white><div className="set-rows">
      <SwitchRow title="Show festival themes" desc="The header changes on Diwali, Onam, Pongal and more, based on each office's state. Status colours never change." checked={f.festivalThemesEnabled} onChange={v => set({ festivalThemesEnabled: v })} />
      <SwitchRow title="Let people turn themes off for themselves" checked={f.allowThemeOptOut} onChange={v => set({ allowThemeOptOut: v })} />
    </div></Section>
    {bar}
  </>
}

function ReportSection() {
  const { form: f, set, bar } = useWorkspace()
  if (!f) return <Loading rows={2} />
  return <>
    <Section title="Weekly report email" white><div className="set-rows">
      <SwitchRow title="Send the weekly report" desc="A short summary of hours, tasks done and what's late, by email." checked={f.weeklyReportEnabled} onChange={v => set({ weeklyReportEnabled: v })} />
      <SetRow label="Day">{id => <Select id={id} value={f.weeklyReportDay} disabled={!f.weeklyReportEnabled} onChange={v => set({ weeklyReportDay: v })} options={dayOptions} />}</SetRow>
      <SetRow label="Time">{id => <TimePicker id={id} value={f.weeklyReportTime} disabled={!f.weeklyReportEnabled} onChange={v => set({ weeklyReportTime: v })} />}</SetRow>
      <SetRow label="Who gets the full report" hint="Others get their own personal summary.">{id => <Select id={id} value={f.weeklyReportAudience} disabled={!f.weeklyReportEnabled} onChange={v => set({ weeklyReportAudience: v })}
        options={[{ value: 'LeadsOnly', label: 'Leads and admins' }, { value: 'Everyone', label: 'Everyone', hint: 'If hours are visible to all' }]} />}</SetRow>
    </div></Section>
    <Section title="Timesheet reminders" white><div className="set-rows">
      <SetRow label="Timesheets due on">{id => <Select id={id} value={f.timesheetDueDay} onChange={v => set({ timesheetDueDay: v })} options={dayOptions} />}</SetRow>
      <SetRow label="Due by" hint="A reminder goes out 2 hours before.">{id => <TimePicker id={id} value={f.timesheetDueTime} onChange={v => set({ timesheetDueTime: v })} />}</SetRow>
    </div><p className="small muted s-flat">Reminders arrive in the app and by email, and on WhatsApp for people who turn it on in their profile.</p></Section>
    {bar}
  </>
}

/* ---------------- Assistant ---------------- */
/** Off until an owner or admin has read what is sent, to whom and where. */
function AssistantSection() {
  const { status: s, reload } = useAi()
  const { run, busy } = useAction()
  const [asking, setAsking] = useState(false)
  const [read, setRead] = useState(false)
  if (!s) return <Loading rows={2} />
  if (!s.available) return <Empty title="The assistant isn't set up yet">It will show up here once it is ready.</Empty>
  const set = (enabled: boolean) => run(async () => { await put('/ai/enabled', { enabled, understood: enabled }); setAsking(false); setRead(false); reload() }, enabled ? 'The assistant is on.' : 'The assistant is off. Nothing more is sent.')
  const notice = <AiNotice />
  return <>
    <Section title="Use the assistant" white>
      <div className="set-rows"><SwitchRow title="Let people use the assistant" desc="It plans projects, turns notes into tasks, helps start the day and answers questions about the work." checked={s.enabled} onChange={v => (v ? setAsking(true) : set(false))} /></div>
      <p className="s-flat">It only suggests. A person checks everything before it is saved. It does not score or compare people.</p>
      {s.enabled && <div className="s-meter"><div className="spread"><b>{s.used} request{s.used === 1 ? '' : 's'} this month</b><span className="muted">of {s.allowance}</span></div>
        <Bar label="Assistant requests used" grey value={(s.used / Math.max(1, s.allowance)) * 100} />
        <p className="small muted s-flat">Shared by everyone in the workspace. It starts again on {fmtDate(s.renewsOn)}.{!s.perPerson && ' Paid plans get more.'}</p></div>}
      {s.paused && <div className="card yellow">The assistant is resting for now. Everything else works as usual.</div>}
    </Section>
    <Section title="What happens to your data" white>{notice}<p className="small muted s-flat">Turning it on or off is written to the activity log. More in our <Link to="/legal/privacy">Privacy policy</Link>.</p></Section>
    {asking && <Modal title="Turn on the assistant?" onClose={() => { setAsking(false); setRead(false) }} footer={<><button className="btn ghost" onClick={() => { setAsking(false); setRead(false) }}>Not now</button><button className="btn" disabled={busy || !read} onClick={() => set(true)}>Turn it on</button></>}>
      {notice}
      <Checkbox checked={read} onChange={setRead}>I have read this and agree for my workspace. I will tell my team.</Checkbox>
    </Modal>}
  </>
}

/* ---------------- People ---------------- */
function TeamSection() {
  const { me } = useAuth()
  const admin = can(me, 'people.manage'), invites = can(me, 'people.invite')
  const { members, byId, reload } = useDirectory()
  const { data: teams } = useData<Team[]>('/teams')
  const { data: offices } = useData<Office[]>('/offices')
  const [q, setQ] = useParam('q')
  const [show, setShow] = useParam('show')
  const [inviteOpen, setInviteOpen] = useState(false)
  const [edit, setEdit] = useState<Member | null>(null)
  const [leaving, setLeaving] = useState<Member | null>(null)
  const { run, busy } = useAction()
  const toast = useToast()
  const teamName = (m: Member) => teams?.find(t => t.id === m.teamId)?.name
  const waiting = members.filter(m => m.status === 'Invited').length
  const s = q.trim().toLowerCase()
  const shown = members.filter(m => (show !== 'invited' || m.status === 'Invited') && (!s || `${m.name} ${m.email} ${m.title} ${m.role} ${teamName(m) ?? ''}`.toLowerCase().includes(s)))
  const [some, more] = useShown(shown, 50, `${show} ${q}`, 'people')
  if (!members.length) return <Loading rows={2} />
  const setRole = (m: Member, role: string) => run(async () => { await put(`/members/${m.id}`, { role }); reload() }, `${firstName(m.name)} is now ${role === 'Admin' ? 'an admin' : `a ${role.toLowerCase()}`}.`)
  const copy = (m: Member) => navigator.clipboard.writeText(`${location.origin}/invitation/${m.id}?email=${encodeURIComponent(m.email)}`).then(() => toast('Link copied. Only they can use it: the code goes to their email.'), () => toast("Your browser didn't allow copying.", true))
  const remove = (m: Member) => { setEdit(null); setLeaving(m) }
  const canRemove = (m: Member) => m.id !== me?.memberId && !above(m.role, me?.role)
  return <>
    <Section title={`${members.length} ${members.length === 1 ? 'person' : 'people'}`} white action={invites && <button className="btn small" onClick={() => setInviteOpen(true)}><Icon name="plus" size={14} />Invite</button>}>
      <div className="s-tools"><SearchBox label="Search people" placeholder="Search by name, email or team" value={q} onChange={setQ} />
        {(waiting > 0 || show) && <Segmented label="Show" value={show === 'invited' ? 'invited' : 'all'} onChange={v => setShow(v === 'all' ? '' : v)} options={[{ value: 'all', label: 'Everyone' }, { value: 'invited', label: `Invited (${waiting})` }]} />}</div>
      {shown.length === 0 ? <Empty title={show === 'invited' && !s ? 'No one is waiting to join' : 'Nobody matches'} action={<button className="btn ghost small" onClick={() => { if (q) setQ(''); else setShow('') }}>{q ? 'Clear search' : 'Show everyone'}</button>} /> :
        <Table label="People" cols={[{ label: 'Person', width: '32%' }, { label: 'Role', width: '17%' }, { label: 'Reports to', width: '18%' }, { label: 'Team', width: '13%' }, { label: 'Hours a week', width: '11%', num: true }, { label: '', width: '110px' }]}
          rows={some.map(m => ({ key: m.id, cells: [
            <PersonCell name={m.name} color={m.avatarColor} sub={[m.title, m.name !== m.email && m.email].filter(Boolean).join(' · ')} tag={m.status === 'Invited' && <Pill tone="yellow">Invited</Pill>}><Link to={`/tasks?assignee=${m.id}`} title={`${m.name}'s tasks`} className="s-cut">{m.name}</Link></PersonCell>,
            admin && m.role !== 'Owner' && !above(m.role, me?.role) ? <Select small label={`Role of ${m.name}`} value={m.role} disabled={busy || m.id === me?.memberId} onChange={r => setRole(m, r)} options={roleOptions(me?.role)} className="fit" /> : m.role,
            byId(m.reportsToMemberId) ? <Link className="s-quiet s-cut" to={`/org?person=${m.reportsToMemberId}`}>{byId(m.reportsToMemberId)!.name}</Link> : <span className="muted">No one</span>,
            teamName(m) ?? <span className="muted">None</span>, m.weeklyHours,
            <>{admin && !above(m.role, me?.role) && <button className="btn ghost small" aria-label={`Edit ${m.name}`} onClick={() => setEdit(m)}>Edit</button>}
              <Menu button={<Icon name="more" />} label={`More for ${m.name}`} className="round-btn" items={[
                { label: 'See tasks', icon: 'list', to: `/tasks?assignee=${m.id}` }, { label: 'See in org chart', icon: 'org', to: `/org?person=${m.id}` },
                invites && m.status === 'Invited' && { label: 'Send invitation again', icon: 'again', onClick: () => run(() => post(`/members/${m.id}/invite-again`), `Invitation sent to ${m.email}.`) },
                invites && m.status === 'Invited' && { label: 'Copy invite link', icon: 'send', onClick: () => copy(m) },
                admin && canRemove(m) && { label: 'Remove', icon: 'trash', danger: true, onClick: () => remove(m) }]} /></>] }))} />}
      {more}
    </Section>
    {admin && <FormerPeople onDone={reload} />}
    {leaving && <RemoveModal member={leaving} onClose={() => setLeaving(null)} onDone={reload} />}
    {inviteOpen && <InviteModal teams={teams ?? []} offices={offices ?? []} onClose={() => setInviteOpen(false)} onDone={reload} />}
    {edit && <EditMemberModal member={edit} teams={teams ?? []} offices={offices ?? []} onClose={() => setEdit(null)} onDone={reload} onRemove={canRemove(edit) ? () => remove(edit) : undefined} />}
  </>
}

const isEmail = (s: string) => /^[^\s@]+@[^\s@]+\.[^\s@]{2,}$/.test(s)
const splitEmails = (s: string) => s.split(/[\s,;<>"]+/).map(x => x.trim().toLowerCase()).filter(Boolean)
/** Many emails in one box: each becomes a chip on comma, space, Enter or paste. */
function EmailsInput({ id, value, onChange, text, setText, known }: { id: string; value: string[]; onChange: (v: string[]) => void; text: string; setText: (s: string) => void; known: Set<string> }) {
  const add = (all: string[]) => onChange([...new Set([...value, ...all])])
  const type = (s: string) => {
    if (!/[\s,;]/.test(s)) { setText(s); return }
    const parts = splitEmails(s), open = !/[\s,;]$/.test(s) ? parts.pop() ?? '' : ''
    add(parts); setText(open)
  }
  return <div className="email-box" onClick={e => { if (e.target === e.currentTarget) e.currentTarget.querySelector('input')?.focus() }}>
    {value.map(e => <span key={e} className={'s-email' + (!isEmail(e) ? ' bad' : known.has(e) ? ' known' : '')} title={!isEmail(e) ? "This isn't a full email address" : known.has(e) ? 'Already in this workspace' : undefined}><span className="s-cut">{e}</span>
      <button type="button" aria-label={`Take out ${e}`} onClick={() => onChange(value.filter(x => x !== e))}><Icon name="x" size={12} /></button></span>)}
    <input id={id} type="text" inputMode="email" autoCapitalize="none" autoComplete="off" spellCheck={false} autoFocus value={text} placeholder={value.length ? 'Add another' : 'priya@company.in, karan@company.in'} onChange={e => type(e.target.value)}
      onPaste={e => { const s = e.clipboardData.getData('text'); if (/[\s,;]/.test(s.trim())) { e.preventDefault(); add(splitEmails(text + s)); setText('') } }}
      onBlur={() => { if (text.trim()) { add(splitEmails(text)); setText('') } }}
      onKeyDown={e => { if (e.key === 'Enter') { e.preventDefault(); add(splitEmails(text)); setText('') } if (e.key === 'Backspace' && !text && value.length) onChange(value.slice(0, -1)) }} />
  </div>
}

function InviteModal({ teams, offices, onClose, onDone }: { teams: Team[]; offices: Office[]; onClose: () => void; onDone: () => void }) {
  const { members } = useDirectory()
  const { me } = useAuth()
  const [emails, setEmails] = useState<string[]>([])
  const [text, setText] = useState('')
  const [v, setV] = useState({ role: 'Member', manager: isAdmin(me) ? me?.memberId ?? '' : '', team: '', office: '', hours: '40' })
  const { run, busy } = useAction()
  const toast = useToast()
  const known = useMemo(() => new Set(members.map(m => m.email.toLowerCase())), [members])
  const all = [...new Set([...emails, ...splitEmails(text)])]
  const bad = emails.filter(e => !isEmail(e)).length, already = all.filter(e => known.has(e)).length
  const list = all.filter(e => isEmail(e) && !known.has(e))
  const send = () => run(async () => {
    const r = await post<unknown[]>('/members/invite', { emails: list, role: v.role, reportsToMemberId: v.manager || null, teamId: v.team || null, officeId: v.office || null, weeklyHours: Number(v.hours) || 0 })
    onDone(); onClose(); toast(`Invited ${r.length}. They'll get an email with a link.`)
  })
  const problem = bad ? `${bad === 1 ? 'One address is' : `${bad} addresses are`} not complete. Fix or take out the red ${bad === 1 ? 'one' : 'ones'}.` : list.length > 50 ? 'You can invite up to 50 people at a time.' : ''
  return (
    <Modal title="Invite people" guard={all.length > 0} onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button>
      <button className="btn" disabled={busy || !list.length || !!problem} onClick={send}>Send {list.length || ''} invite{list.length === 1 ? '' : 's'}</button></>}>
      <Field label="Emails" error={problem || undefined} hint={already ? `${already === 1 ? 'One is' : `${already} are`} already here and will be skipped.` : 'Paste a whole list if you like. Separate with commas or new lines.'}>{id => <EmailsInput id={id} value={emails} onChange={setEmails} text={text} setText={setText} known={known} />}</Field>
      <div className="form-grid two">
        <Field label="Role">{id => <Select id={id} value={v.role} onChange={role => setV({ ...v, role })} options={roleOptions(me?.role)} />}</Field>
        <Field label="Reports to">{id => <Select id={id} value={v.manager} onChange={manager => setV({ ...v, manager })} options={peopleOptions(isAdmin(me) ? members : members.filter(m => m.id !== me?.memberId), 'No one')} />}</Field>
        <Field label="Team">{id => <Select id={id} value={v.team} onChange={team => setV({ ...v, team })} options={teamOptions(teams, 'None')} />}</Field>
        <Field label="Office">{id => <Select id={id} value={v.office} onChange={office => setV({ ...v, office })} options={officeOptions(offices, 'None')} />}</Field>
        <Field label="Hours a week">{id => <NumberField id={id} value={v.hours} onChange={hours => setV({ ...v, hours })} max={80} />}</Field>
      </div>
    </Modal>
  )
}
const teamOptions = (teams: Team[], none?: string): Option[] => [...(none ? [{ value: '', label: none }] : []), ...teams.map(t => ({ value: t.id, label: t.name, icon: <span className="dot-sq" style={{ background: t.color }} /> }))]
const officeOptions = (offices: Office[], none?: string): Option[] => [...(none ? [{ value: '', label: none }] : []), ...offices.map(o => ({ value: o.id, label: o.city, hint: stateName(o.stateCode) }))]

function EditMemberModal({ member, teams, offices, onClose, onDone, onRemove }: { member: Member; teams: Team[]; offices: Office[]; onClose: () => void; onDone: () => void; onRemove?: () => void }) {
  const { members } = useDirectory()
  const [v, setV] = useState({ role: member.role, title: member.title, reportsTo: member.reportsToMemberId ?? '', backup: member.backupApproverMemberId ?? '', team: member.teamId ?? '', office: member.officeId ?? '', hours: String(member.weeklyHours) })
  const { run, busy } = useAction()
  const owner = member.role === 'Owner'
  const { me } = useAuth()
  return (
    <Modal title={member.name} guard onClose={onClose} footer={<>
      {onRemove && <button className="btn ghost remove" onClick={onRemove}>Remove</button>}
      <button className="btn ghost" onClick={onClose}>Cancel</button>
      <button className="btn" disabled={busy} onClick={() => run(async () => {
        await put(`/members/${member.id}`, { role: v.role, title: v.title, reportsToMemberId: v.reportsTo || null, clearManager: !v.reportsTo, backupApproverMemberId: v.backup || null, teamId: v.team || null, officeId: v.office || null, clearBackupApprover: !v.backup, clearTeam: !v.team, clearOffice: !v.office, weeklyHours: v.hours === '' ? null : Number(v.hours) })
        onDone(); onClose()
      }, 'Saved.')}>Save</button></>}>
      <div className="form-grid two">
        <Field label="Job title">{id => <input id={id} className="input" value={v.title} onChange={e => setV({ ...v, title: e.target.value })} maxLength={80} placeholder="e.g. Designer" />}</Field>
        <Field label="Role">{id => <Select id={id} value={v.role} disabled={owner} onChange={role => setV({ ...v, role: role as Role })} options={owner ? [{ value: 'Owner', label: 'Owner' }] : roleOptions(me?.role)} />}</Field>
        <Field label="Reports to" hint="Their timesheets and leave go to this person.">{id => <Select id={id} value={v.reportsTo} onChange={reportsTo => setV({ ...v, reportsTo })} options={managerOptions(isAdmin(me) ? members : members.filter(m => m.id !== me?.memberId || m.id === member.reportsToMemberId), member)} />}</Field>
        <Field label="Backup approver" hint="Approves for their team while they are away.">{id => <Select id={id} value={v.backup} onChange={backup => setV({ ...v, backup })} options={peopleOptions(members.filter(m => m.id !== member.id && (isAdmin(me) || m.id !== me?.memberId || m.id === member.backupApproverMemberId)), 'None')} />}</Field>
        <Field label="Team">{id => <Select id={id} value={v.team} onChange={team => setV({ ...v, team })} options={teamOptions(teams, 'None')} />}</Field>
        <Field label="Office" hint="Decides local holidays and festivals.">{id => <Select id={id} value={v.office} onChange={office => setV({ ...v, office })} options={officeOptions(offices, 'None')} />}</Field>
        <Field label="Hours a week" hint="Part-time? Lower this and their target follows.">{id => <NumberField id={id} value={v.hours} onChange={hours => setV({ ...v, hours })} max={80} />}</Field>
      </div>
      <AccessCard id={member.id} />
    </Modal>
  )
}

/* ---------------- Teams and offices ---------------- */
function OfficesSection() {
  const { members, byId, reload: reloadPeople } = useDirectory()
  const { data: teams, reload: rt } = useData<Team[]>('/teams')
  const { data: offices, reload: ro } = useData<Office[]>('/offices')
  const [team, setTeam] = useState<Partial<Team> | null>(null)
  const [adding, setAdding] = useState(false)
  const { run } = useAction()
  const confirm = useConfirm()
  const people = (n: number) => `${n} ${n === 1 ? 'person' : 'people'}`
  const drop = async (what: 'teams' | 'offices', id: string, name: string, body: string) => {
    if (await confirm({ title: `Remove ${name}?`, body, confirm: 'Remove', danger: true })) run(async () => { await del(`/${what}/${id}`); (what === 'teams' ? rt : ro)(); reloadPeople() }, `${name} removed.`)
  }
  return <>
    <Section title="Teams" white action={<button className="btn small" onClick={() => setTeam({})}><Icon name="plus" size={14} />Add team</button>}>
      {!teams ? <Loading rows={1} /> : teams.length === 0 ? <p className="muted s-flat">No teams yet. A team groups people, like Engineering or Sales, so reports are easier to read.</p> :
        <ul className="s-lines">{teams.map(t => <li key={t.id}><span className="line-mark" style={{ background: t.color }} /><span className="line-text"><b>{t.name}</b><small>{people(members.filter(m => m.teamId === t.id).length)}{byId(t.headMemberId) && ` · led by ${byId(t.headMemberId)!.name}`}</small></span>
          <Menu button={<Icon name="more" />} label={`More for ${t.name}`} className="round-btn" items={[{ label: 'Edit', icon: 'edit', onClick: () => setTeam(t) }, { label: 'See people', icon: 'user', to: `/settings/team?q=${encodeURIComponent(t.name)}` },
            { label: 'Remove', icon: 'trash', danger: true, onClick: () => drop('teams', t.id, t.name, 'The people in it stay in the workspace, without a team.') }]} /></li>)}</ul>}
    </Section>
    <Section title="Offices" white action={<button className="btn small" onClick={() => setAdding(true)}><Icon name="plus" size={14} />Add office</button>}>
      <p className="small muted s-flat">Each office's state decides its regional holidays and festival themes, e.g. Onam for Kerala, Pongal for Tamil Nadu.</p>
      {!offices ? <Loading rows={1} /> : offices.length === 0 ? <p className="muted s-flat">No offices yet.</p> :
        <ul className="s-lines">{offices.map(o => <li key={o.id}><span className="line-mark sand"><Icon name="home" size={16} /></span><span className="line-text"><b>{o.city}</b><small>{stateName(o.stateCode)} · {people(members.filter(m => m.officeId === o.id).length)}</small></span>
          <Menu button={<Icon name="more" />} label={`More for ${o.city}`} className="round-btn" items={[{ label: 'Holidays', icon: 'sun', to: '/holidays' },
            { label: 'Remove', icon: 'trash', danger: true, onClick: () => drop('offices', o.id, o.city, 'Holidays that apply only to this office are removed too. Its people stay in the workspace, without an office.') }]} /></li>)}</ul>}
    </Section>
    {team && <TeamModal team={team} onClose={() => setTeam(null)} onDone={rt} />}
    {adding && <OfficeModal onClose={() => setAdding(false)} onDone={ro} />}
  </>
}

const COLORS = ['#CDBEFF', '#8DE5BE', '#FFD54A', '#F7A8D0', '#FF8A65', '#9BD3FF']
function TeamModal({ team, onClose, onDone }: { team: Partial<Team>; onClose: () => void; onDone: () => void }) {
  const { members } = useDirectory()
  const [v, setV] = useState({ name: team.name ?? '', head: team.headMemberId ?? '', color: (team.color ?? COLORS[0]).toUpperCase() })
  const { run, busy } = useAction()
  const save = (e: FormEvent) => { e.preventDefault(); run(async () => { const b = { name: v.name, headMemberId: v.head || null, color: v.color }; await (team.id ? put(`/teams/${team.id}`, b) : post('/teams', b)); onDone(); onClose() }, team.id ? 'Saved.' : 'Team added.') }
  return <Modal title={team.id ? 'Edit team' : 'New team'} size="small" onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button><button className="btn" form="team-form" disabled={busy || !v.name.trim()}>{team.id ? 'Save' : 'Add team'}</button></>}>
    <form id="team-form" className="stack s-roomy" onSubmit={save}>
      <Field label="Team name">{id => <input id={id} className="input" value={v.name} onChange={e => setV({ ...v, name: e.target.value })} placeholder="e.g. Engineering" maxLength={60} required autoFocus />}</Field>
      <Field label="Team head">{id => <Select id={id} value={v.head} onChange={head => setV({ ...v, head })} options={peopleOptions(members, 'None')} />}</Field>
      <div className="field"><span className="label">Colour</span><div className="swatches">{COLORS.map((c, i) => <button key={c} type="button" aria-label={`Colour ${i + 1}`} aria-pressed={v.color === c} style={{ background: c }} onClick={() => setV({ ...v, color: c })}>{v.color === c && <Icon name="check" size={16} />}</button>)}</div></div>
    </form></Modal>
}
function OfficeModal({ onClose, onDone }: { onClose: () => void; onDone: () => void }) {
  const [v, setV] = useState({ city: '', stateCode: '' })
  const { run, busy } = useAction()
  return <Modal title="New office" size="small" onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button><button className="btn" form="office-form" disabled={busy || !v.city.trim() || !v.stateCode}>Add office</button></>}>
    <form id="office-form" className="stack s-roomy" onSubmit={e => { e.preventDefault(); run(async () => { await post('/offices', v); onDone(); onClose() }, 'Office added.') }}>
      <Field label="City">{id => <input id={id} className="input" value={v.city} onChange={e => setV({ ...v, city: e.target.value })} placeholder="e.g. Bengaluru" maxLength={60} required autoFocus />}</Field>
      <Field label="State">{id => <Select id={id} value={v.stateCode} onChange={stateCode => setV({ ...v, stateCode })} placeholder="Choose a state" options={STATES.map(([value, label]) => ({ value, label }))} />}</Field>
    </form></Modal>
}

/* ---------------- You ---------------- */
/** Waits for the saved details, so a slow connection can never overwrite what someone has started typing. */
function ProfileSection() {
  const { me } = useAuth()
  const m = useDirectory().byId(me?.memberId)
  return m && me ? <ProfileForm m={m} me={me} /> : <Loading rows={2} />
}

function ProfileForm({ m, me }: { m: Member; me: Me }) {
  const { reloadMe } = useAuth()
  const { reload } = useDirectory()
  const { data: ws } = useData<WorkspaceSettings>('/workspace')
  const saved = useMemo(() => ({ name: me.name, phone: m.phone ?? '', whatsAppOptIn: m.whatsAppOptIn, themeOptOut: me.themeOptOut }), [me.name, me.themeOptOut, m.phone, m.whatsAppOptIn])
  const { form, dirty, set, reset } = useDraft(saved)
  const { run, busy } = useAction()
  const v = form!
  const save = () => run(async () => {
    // An empty number is sent as empty text, which removes it. Reminders need a number.
    await put('/me/profile', { name: v.name, phone: v.phone.trim(), whatsAppOptIn: v.whatsAppOptIn && !!v.phone.trim(), themeOptOut: v.themeOptOut }); await reloadMe(); reload(); changed(); reset()
  }, 'Profile saved.')
  const lonely = v.whatsAppOptIn && !v.phone.trim()
  return <>
    <Section title="About you" white>
      <div className="profile-head"><Avatar name={v.name || me.name} color={me.avatarColor} size={60} /><span className="s-cut"><b className="s-cut">{v.name || me.name}</b><span className="small muted s-cut">{[m.title, me.role, me.workspaceName].filter(Boolean).join(' · ')}</span></span></div>
      <div className="set-rows">
        <SetRow label="Name" error={v.name.trim() ? undefined : 'Add your name.'}>{id => <input id={id} className="input" value={v.name} onChange={e => set({ name: e.target.value })} maxLength={120} autoComplete="name" />}</SetRow>
        <SetRow label="Email" hint={<>Sign-in codes go here. <Link to="/settings/devices">Change it</Link></>}>{id => <input id={id} className="input" value={me.email} readOnly disabled />}</SetRow>
        <SetRow label="Mobile number" hint="With country code. Used only for WhatsApp reminders." error={lonely ? 'Add your number to get WhatsApp reminders.' : undefined}>{id => <input id={id} className="input" type="tel" value={v.phone} placeholder="+91 98765 43210" onChange={e => set({ phone: e.target.value })} autoComplete="tel" />}</SetRow>
      </div>
    </Section>
    <Section title="Reminders and looks" white><div className="set-rows">
      <SwitchRow title="WhatsApp reminders" desc="Timesheet reminders on WhatsApp. Turn this off here any time." checked={v.whatsAppOptIn} onChange={x => set({ whatsAppOptIn: x })} />
      <SetRow label="Header look" hint="A new picture and colours each day, or one calm colour. Saved on this device.">{id => <HeaderLookSelect id={id} />}</SetRow>
      {ws?.allowThemeOptOut !== false && <SwitchRow title="Turn off festival themes for me" desc="Your usual header look stays on festival days." checked={v.themeOptOut} onChange={x => set({ themeOptOut: x })} />}
    </div></Section>
    <SaveBar dirty={dirty} busy={busy} onSave={save} onReset={reset} blocked={!v.name.trim() || lonely} />
  </>
}

function PrivacySection() {
  const { me } = useAuth()
  const { status: ai } = useAi()
  const { run, busy } = useAction()
  const [audit, setAudit] = useState<{ id: number; action: string; at: string; detail: string; actorName?: string }[] | null>(null)
  const [open, setOpen] = useState(false)
  return <>
    {me?.role === 'Owner' && <DeletionRequests />}
    <Section title="Your data" white><div className="set-rows">
      <div className="set-row act"><span><b>Download my data</b><small>Everything about you, in one file.</small></span><button className="btn small" disabled={busy} onClick={() => run(() => download('/me/export', 'my-data.json'), 'Your data is downloading.')} aria-label="Download my data"><Icon name="download" size={16} />Download</button></div>
      <div className="set-row act"><span><b>Correct something</b><small>Change it yourself, or ask an admin.</small></span><Link to="/settings/profile" className="btn small ghost">Your profile</Link></div>
      <DeleteAccountRow />
    </div>
      <p className="small muted s-flat">Questions or complaints? Write to <a href="mailto:support@projecttracker.in">support@projecttracker.in</a>, or to the Grievance Officer named in our <Link to="/legal/privacy">Privacy policy</Link>.</p>
    </Section>
    <BlockedPeople />
    <Section title="How we protect your data" white><ul className="promises">
      {[
        ['shield', 'Stored in India', `Your data is stored in secure data centres in India, with encrypted backups that are deleted after 30 days.${ai?.enabled ? ' The assistant is on in your workspace: what it needs for an answer is processed outside India by Anthropic.' : ''}`],
        ['lock', 'Encrypted', 'Messages, files, comments and leave reasons are locked with a key made only for your workspace.'],
        ['user', 'No spying', 'We never record screens, typing, apps or location. Hours come only from what people log or the timer they start.'],
        ['check', 'Your rights (DPDP Act 2023)', 'Download everything about you, correct it, or ask us to delete it. We never sell data or use it for ads.'],
      ].map(([icon, t, d]) => <li key={t}><span className="tile-icon sand"><Icon name={icon} /></span><span><b>{t}</b><small>{d}</small></span></li>)}</ul>
    </Section>
    {isAdmin(me) && <Section title="Activity log" white action={<button className="btn small ghost" aria-expanded={open} onClick={() => { if (!open) get<NonNullable<typeof audit>>('/audit').then(setAudit).catch(() => setAudit([])); setOpen(!open) }}>{open ? 'Hide' : 'Show'}</button>}>
      <p className="small muted s-flat">Who invited, removed, exported or changed settings. Kept for one year.</p>
      {open && (!audit ? <Loading rows={1} /> : audit.length === 0 ? <p className="muted s-flat">Nothing yet.</p> : <ul className="s-log">{audit.slice(0, 100).map(a => <li key={a.id}><span><b>{a.actorName ?? 'Someone'}</b> {a.action.replace(/[._]/g, ' ')} {a.detail && <span className="muted">{a.detail}</span>}</span><span className="muted">{ago(a.at)}</span></li>)}</ul>)}
    </Section>}
  </>
}
