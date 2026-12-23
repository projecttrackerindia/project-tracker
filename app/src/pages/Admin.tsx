/* oxlint-disable react/jsx-key -- Table gives every cell its own key */
import { useEffect, useState, type ReactNode } from 'react'
import { Link, NavLink, useNavigate, useParams } from 'react-router-dom'
import { download, post, put } from '../api'
import { DatePicker, matches, NumberField, Segmented, Select, useConfirm } from '../controls'
import { useShown } from '../lists'
import { Page } from '../Shell'
import { PersonCell, SearchBox, Table, useParam, usePhone } from '../settings-ui'
import { ago, fileSize, fmtMoment, inr, iso, planName, prefetch, todayIso, useAction, useAuth, useData } from '../lib'
import { Bar, Empty, ErrorState, Field, Icon, Loading, Modal, Pill, Section, SwitchRow } from '../ui'
import { hostText, MeetHostSection, type HostState } from './AdminMeet'
import type { Sub } from './Billing'
import { NotFound } from './Static'

const TABS = [['', 'Overview', 'chart'], ['workspaces', 'Workspaces', 'org'], ['people', 'People', 'user'], ['payments', 'Payments', 'folder'], ['privacy', 'Privacy requests', 'lock'], ['controls', 'Controls', 'settings'], ['activity', 'Activity', 'clock']] as const
const TONE: Record<string, string> = { free: 'sand', team: 'lavender', business: 'mint', enterprise: 'yellow' }
const usd = (n: number) => '$' + n.toFixed(2)
const PLANS = ['free', 'team', 'business', 'enterprise']

export default function Admin() {
  const { me } = useAuth()
  const { tab = '', id } = useParams()
  const small = usePhone(), nav = useNavigate()
  const mine = !!me?.isPlatformAdmin
  useEffect(() => { if (mine) prefetch(['/platform/overview', '/platform/workspaces?q=&plan=&page=0', '/platform/users?q=', '/platform/payments', '/platform/privacy-requests', '/platform/settings', '/platform/meet', '/platform/audit']) }, [mine])
  if (!me?.isPlatformAdmin) return <NotFound />
  const at = id ? 'workspaces' : tab
  const body: Record<string, ReactNode> = { '': <Overview />, workspaces: id ? <Workspace key={id} id={id} /> : <Workspaces />, people: <People />, payments: <Payments />, privacy: <Privacy />, controls: <Controls />, activity: <Activity /> }
  return (
    <Page back={id ? { to: '/admin/workspaces', label: 'All workspaces' } : { to: '/', label: 'Home' }} title="Owner admin panel" subtitle="Accounts, plans and health. Customers' tasks, messages and files are never shown here.">
      <div className="set-page">
        {small ? <Select label="Section" value={at} onChange={k => nav(`/admin${k ? '/' + k : ''}`)} options={TABS.map(([value, label, icon]) => ({ value, label, icon: <Icon name={icon} size={18} /> }))} />
          : <nav aria-label="Admin sections" className="set-menu"><div className="set-group">
            {TABS.map(([k, l, icon]) => <NavLink key={k} to={`/admin${k ? '/' + k : ''}`} end={k === ''} className={({ isActive }) => (isActive ? 'on' : '')}><Icon name={icon} size={18} /><span className="set-name">{l}</span></NavLink>)}</div></nav>}
        <div className="set-body">{body[at] ?? <Empty title="There's no such section" action={<Link to="/admin" className="btn">Overview</Link>}>The link may be old.</Empty>}</div>
      </div>
    </Page>
  )
}

function Stat({ label, value, note, tone }: { label: string; value: ReactNode; note?: ReactNode; tone: string }) {
  return <div className={`card stat ${tone}`}><span>{label}</span><b>{value}</b>{note && <span className="small">{note}</span>}</div>
}
interface OverviewData {
  workspaces: number; suspended: number; newWorkspaces: number; people: number; activeWorkspaces: number; plans: { plan: string; count: number }[]; paying: number
  monthlyPaise: number; collectedPaise: number; failedPayments: number; signUps: { from: string; count: number }[]; fileBytes: number
  assistant: { configured: boolean; refused?: boolean; on: boolean; budgetUsd: number; spentUsd: number; requests: number; workspaces: number }
  health: { emailsWaiting: number; emailsSentToday: number; lastEmailError: string; payments: 'off' | 'test' | 'live'; paymentNotices: boolean; gst: boolean; encryption: string; openPrivacyRequests: number; calls?: HostState
    scanner?: { configured: boolean; paused: boolean; lastAnswer: string | null; signatures: string | null; lastProblem: string | null }; filesOnRulesOnly?: number }
}
/** Its virus list is renewed every week, so one older than 15 days means that the renewal stopped. It sleeps when unused: no answer since the last restart is normal. */
function scannerRow(s: NonNullable<OverviewData['health']['scanner']>, waiting: number): [string, boolean, string] {
  const old = !!s.signatures && Date.now() - +new Date(s.signatures) > 15 * 86400000, name = 'Virus check for files'
  if (!s.configured) return [name, false, "Switched off: files are checked by the app's own rules only. Run file-scanner.sh to add it."]
  if (s.paused || waiting) return [name, false, `Not answering${s.lastProblem ? ` (${s.lastProblem})` : ''}. ${waiting ? `${waiting} file${waiting === 1 ? '' : 's'} checked by our own rules only so far. ` : ''}It is tried again by itself.`]
  if (old) return [name, false, `Its virus list is from ${fmtMoment(s.signatures!)} and should be renewed every week. Run file-scanner.sh.`]
  return [name, true, s.signatures ? `Working. Its virus list is from ${fmtMoment(s.signatures)}.` : 'On. It sleeps until the next file.']
}
function Overview() {
  const { data: d, error, reload } = useData<OverviewData>('/platform/overview')
  if (error) return <ErrorState error={error} retry={reload} />
  if (!d) return <Loading rows={3} />
  const max = Math.max(1, ...d.signUps.map(s => s.count)), h = d.health, a = d.assistant
  const checks: [string, boolean, string][] = [
    ['AI agents', a.configured && !a.refused, !a.configured ? 'No Claude key is saved.' : a.refused ? 'Claude refused the saved key. Make a new one at platform.claude.com, save it in Secret Manager and run claude-key.sh.' : 'Claude accepts the key.'],
    ['Sign-in and report emails', h.emailsWaiting === 0, h.emailsWaiting ? `${h.emailsWaiting} stuck for over 15 minutes. ${h.lastEmailError}` : `${h.emailsSentToday} sent in the last day, none stuck.`],
    ['Payments', h.payments === 'live' && d.failedPayments === 0, h.payments === 'off' ? 'Switched off: no Razorpay key is set.' : h.payments === 'test' ? 'Test key: no real money moves.' : d.failedPayments ? `${d.failedPayments} renewal${d.failedPayments === 1 ? '' : 's'} failing.` : 'Live key, no failing renewals.'],
    ['Payment notices from Razorpay', h.paymentNotices, h.paymentNotices ? 'A webhook secret is set.' : 'No webhook secret: changes are picked up by a regular check instead, within a few hours.'],
    ['Assistant', a.configured && a.on && a.spentUsd < a.budgetUsd * 0.8, !a.configured ? 'Switched off: no Claude key is set.' : !a.on ? 'Switched off by you under Controls.' : a.spentUsd >= a.budgetUsd ? "This month's budget is used up, so it is paused until next month." : `Working. ${usd(Math.max(0, a.budgetUsd - a.spentUsd))} of this month's budget is left.`],
    ...(h.calls ? [['Google Meet calls', h.calls.ready, hostText(h.calls)] as [string, boolean, string]] : []),
    ...(h.scanner ? [scannerRow(h.scanner, h.filesOnRulesOnly ?? 0)] : []),
    ['GST', h.gst, h.gst ? 'Added to every price.' : 'Not charged, because your GST number is not set.'],
    ['Encryption keys', h.encryption.startsWith('Google'), h.encryption],
    ['Privacy requests', h.openPrivacyRequests === 0, h.openPrivacyRequests ? `${h.openPrivacyRequests} waiting. Act within 30 days.` : 'None waiting.'],
  ]
  return <>
    <div className="stats">
      <Stat tone="sand" label="Workspaces" value={d.workspaces} note={`${d.newWorkspaces} new in 30 days · ${d.activeWorkspaces} active this week`} />
      <Stat tone="sand" label="People" value={d.people} note={`${fileSize(d.fileBytes)} of files`} />
      <Stat tone={d.monthlyPaise ? 'mint' : 'sand'} label="Monthly income" value={inr(d.monthlyPaise)} note={`${d.paying} paying`} />
      <Stat tone="sand" label="Collected in 30 days" value={inr(d.collectedPaise)} note={d.failedPayments ? `${d.failedPayments} failing` : 'No failed renewals'} />
    </div>
    <div className="s-pair">
      <Section title="New workspaces" white>
        <div className="mini-bars" role="img" aria-label={'New workspaces a week, oldest first: ' + d.signUps.map(s => s.count).join(', ')}>
          {d.signUps.map(s => <div key={s.from}><span className="small">{s.count || ''}</span><i style={{ height: `${Math.max(3, (s.count / max) * 100)}px` }} /></div>)}</div>
        <span className="small muted">Each bar is one week. The last one is this week.</span>
      </Section>
      <Section title="Plans" white><div className="plan-list">{d.plans.map(p => <Link key={p.plan} to={`/admin/workspaces?plan=${p.plan}`}><Pill tone={TONE[p.plan]}>{planName(p.plan)}</Pill><b>{p.count}</b><Icon name="right" size={15} /></Link>)}
        {d.suspended > 0 && <Link to="/admin/workspaces?plan=suspended"><Pill tone="coral">Paused</Pill><b>{d.suspended}</b><Icon name="right" size={15} /></Link>}</div></Section>
    </div>
    {a.configured && <Section title="Assistant this month" white action={<Pill tone={a.on ? 'mint' : 'sand'}>{a.on ? 'On' : 'Off'}</Pill>}>
      <div className="stats"><Stat tone="sand" label="Requests" value={a.requests} note={`${a.workspaces} workspace${a.workspaces === 1 ? '' : 's'} turned it on`} /><Stat tone="sand" label="Estimated cost" value={usd(a.spentUsd)} note={`of ${usd(a.budgetUsd)} a month`} /><Stat tone="sand" label="Budget left" value={usd(Math.max(0, a.budgetUsd - a.spentUsd))} /></div>
      <Bar label="Assistant budget used" grey value={(a.spentUsd / Math.max(0.01, a.budgetUsd)) * 100} />
      <span className="small muted">Counted from Anthropic's list prices, in US dollars before tax. Your Anthropic bill is the exact figure. Questions and answers are not stored, so they can't be shown.</span>
    </Section>}
    <Section title="Health" white><ul className="promises">{checks.map(([t, ok, text]) => <li key={t}>
      <span className={`health ${ok ? 'mint' : 'yellow'}`}><Icon name={ok ? 'check' : 'alert'} size={15} /></span><span><b>{t}</b><small>{text}</small></span></li>)}</ul></Section>
  </>
}

/** What is typed in a search box, kept in the address and asked for once typing pauses. */
function useTyped() {
  const [text, setText] = useParam('q')
  const [q, setQ] = useState(text.trim())
  useEffect(() => { const t = setTimeout(() => setQ(text.trim()), 250); return () => clearTimeout(t) }, [text])
  return { text, setText, q }
}

interface Row { id: string; name: string; owner: string; people: number; seats: number | null; plan: string; source: string; suspended: boolean; createdAt: string; lastActiveAt: string | null }
function Workspaces() {
  const { text, setText, q } = useTyped()
  const [plan, setPlan] = useParam('plan')
  const [at, setAt] = useParam('page')
  const small = usePhone()
  const plans = ['', ...PLANS, 'suspended'].map(p => ({ value: p, label: p === '' ? 'All plans' : p === 'suspended' ? 'Paused' : planName(p) }))
  const page = Math.max(0, (Number(at) || 1) - 1)
  const { data, error, reload } = useData<{ total: number; size: number; items: Row[] }>(`/platform/workspaces?q=${encodeURIComponent(q)}&plan=${plan}&page=${page}`)
  return <Section title={data ? `${data.total} workspace${data.total === 1 ? '' : 's'}` : 'Workspaces'} white>
    <div className="s-tools"><SearchBox label="Search workspaces" placeholder="Search by name or email" value={text} onChange={setText} />
      {small ? <Select label="Plan" value={plan} onChange={setPlan} options={plans} /> : <Segmented label="Plan" value={plan} onChange={setPlan} options={plans} />}</div>
    {error ? <ErrorState error={error} retry={reload} /> : !data ? <Loading rows={2} /> : data.items.length === 0 ? <Empty title="No workspaces match">Try another name, or choose All.</Empty> :
      <Table label="Workspaces" cols={[{ label: 'Workspace', width: '36%' }, { label: 'Plan', width: '16%' }, { label: 'People', num: true, width: '14%' }, { label: 'Last active' }, { label: 'Created' }]} rows={data.items.map(w => ({ key: w.id, cells: [
        <span className="s-cut s-two"><Link to={`/admin/workspaces/${w.id}`} className="s-strong s-cut" title={w.name}>{w.name}</Link><small className="muted s-cut">{w.owner}</small></span>,
        <Pill tone={w.suspended ? 'coral' : TONE[w.plan]}>{w.suspended ? 'Paused' : planName(w.plan)}</Pill>,
        <span>{w.people}{w.seats !== null && <span className="muted"> of {w.seats}</span>}</span>, w.lastActiveAt ? ago(w.lastActiveAt) : <span className="muted">Never</span>, fmtMoment(w.createdAt)] }))} />}
    {data && data.total > data.size && <div className="spread"><button className="btn ghost small" disabled={page === 0} onClick={() => setAt(String(page))}>Previous</button><span className="small muted">Page {page + 1} of {Math.ceil(data.total / data.size)}</span>
      <button className="btn ghost small" disabled={(page + 1) * data.size >= data.total} onClick={() => setAt(String(page + 2))}>Next</button></div>}
  </Section>
}

interface Detail {
  id: string; name: string; createdAt: string; suspendedAt: string | null; suspendedReason: string; grantedPlan: string | null; grantedSeats: number | null; grantedUntil: string | null; billingName: string; billingGstin: string
  current: { plan: string; seats: number | null; until: string | null; source: string }; people: { userId: string; name: string; email: string; role: string; status: string }[]
  projects: number; tasks: number; fileBytes: number; assistantOn: boolean; assistantRequests: number; assistantCostUsd: number; subscriptions: (Sub & { providerId: string })[]; payments: { id: string; amountPaise: number; paidAt: string }[]
}
function Workspace({ id }: { id: string }) {
  const { me } = useAuth()
  const { data: w, error, reload } = useData<Detail>(`/platform/workspaces/${id}`)
  const [dialog, setDialog] = useState<'' | 'plan' | 'pause'>('')
  const [who, setWho] = useState('')
  const [some, more] = useShown(matches(w?.people ?? [], who, p => `${p.name} ${p.email}`), 50, who, 'people')
  const confirm = useConfirm()
  const { run, busy } = useAction()
  if (error) return <ErrorState error={error} retry={reload} />
  if (!w) return <Loading rows={3} />
  const act = (path: string, done: string, body?: unknown) => run(async () => { await post(`/platform/workspaces/${id}/${path}`, body); setDialog(''); reload() }, done)
  const cancel = async () => { if (await confirm({ title: 'Cancel their renewal?', body: `${w.name} won't be charged again and keeps its plan until the end of the time already paid for. To refund a payment, use the Razorpay dashboard.`, confirm: 'Cancel renewal', cancel: 'Keep it', danger: true })) act('billing/cancel', 'Renewal cancelled.') }
  const renews = w.subscriptions.some(s => ['active', 'pending', 'authenticated', 'halted'].includes(s.status) && !s.cancelAtPeriodEnd)
  return <>
    <Section title={w.name} white action={<Pill tone={w.suspendedAt ? 'coral' : TONE[w.current.plan]}>{w.suspendedAt ? 'Paused' : planName(w.current.plan)}</Pill>}>
      {w.suspendedAt && <p className="s-flat">Paused {fmtMoment(w.suspendedAt)}: {w.suspendedReason}</p>}
      <div className="stats"><Stat tone="sand" label="People" value={w.people.length} note={w.current.seats === null ? 'No limit' : `of ${w.current.seats} seats`} /><Stat tone="sand" label="Projects" value={w.projects} note={`${w.tasks} task${w.tasks === 1 ? '' : 's'}`} /><Stat tone="sand" label="Files" value={fileSize(w.fileBytes)} /><Stat tone="sand" label="Assistant" value={w.assistantOn ? 'On' : 'Off'} note={`${w.assistantRequests} request${w.assistantRequests === 1 ? '' : 's'} this month, ${usd(w.assistantCostUsd)}`} /></div>
      <p className="small muted s-flat">Created {fmtMoment(w.createdAt)}. {w.current.source === 'granted' ? `Plan given by you${w.current.until ? ` until ${fmtMoment(w.current.until)}` : ', no end date'}.` : w.current.source === 'paid' ? `Paid until ${fmtMoment(w.current.until)}.` : ''} {w.billingName && `Invoices to ${w.billingName}${w.billingGstin && `, GSTIN ${w.billingGstin}`}.`}</p>
      <div className="chips">
        <button className="btn small" onClick={() => setDialog('plan')}>Give a plan</button>
        {w.suspendedAt ? <button className="btn small ghost" disabled={busy} onClick={() => act('reactivate', 'Reopened.')}>Reopen</button> : id !== me?.workspaceId && <button className="btn small ghost" onClick={() => setDialog('pause')}>Pause workspace</button>}
        {renews && <button className="btn small ghost" onClick={cancel}>Cancel renewal</button>}
        {w.subscriptions.length > 0 && <button className="btn small ghost" disabled={busy} onClick={() => act('billing/refresh', 'Checked with Razorpay.')}>Check with Razorpay</button>}
      </div>
    </Section>
    <Section title="People" white action={w.people.length > 9 && <SearchBox label="Find a person" placeholder="Find a person" value={who} onChange={setWho} />}><Table label="People" cols={[{ label: 'Person', width: '56%' }, { label: 'Role' }, { label: 'Status' }]} rows={some.map(p => ({ key: p.userId, cells: [<PersonCell name={p.name} sub={p.email} />, p.role, p.status === 'Invited' ? <Pill tone="yellow">Invited</Pill> : p.status] }))} />{more}</Section>
    {w.subscriptions.length > 0 && <Section title="Subscriptions" white><Table label="Subscriptions" cols={[{ label: 'Plan', width: '30%' }, { label: 'People', num: true, width: '12%' }, { label: 'Status', width: '22%' }, { label: 'Paid until' }, { label: 'Amount', num: true }]} rows={w.subscriptions.map(s => ({ key: s.id, cells: [
      <span className="s-cut s-two"><b>{planName(s.plan)}, {s.period}</b><small className="muted s-cut">{s.providerId}</small></span>, s.seats, <>{planName(s.status)}{s.cancelAtPeriodEnd && ', will not renew'}</>, fmtMoment(s.paidThrough), <b>{inr(s.amountPaise)}</b>] }))} /></Section>}
    {w.payments.length > 0 && <Section title="Payments" white><Table label="Payments" cols={[{ label: 'Paid on', width: '30%' }, { label: 'Reference', width: '45%' }, { label: 'Amount', num: true }]} rows={w.payments.map(p => ({ key: p.id, cells: [fmtMoment(p.paidAt), <span className="muted s-cut">{p.id}</span>, <b>{inr(p.amountPaise)}</b>] }))} /></Section>}
    {dialog === 'plan' && <GivePlan w={w} onClose={() => setDialog('')} onDone={() => { setDialog(''); reload() }} />}
    {dialog === 'pause' && <Pause name={w.name} busy={busy} onClose={() => setDialog('')} onPause={reason => act('suspend', 'Paused.', { reason })} />}
  </>
}

function GivePlan({ w, onClose, onDone }: { w: Detail; onClose: () => void; onDone: () => void }) {
  const [plan, setPlan] = useState(w.grantedPlan ?? 'team')
  const [seats, setSeats] = useState(w.grantedSeats ? String(w.grantedSeats) : '')
  // Kept as the first moment after the last day, so a moment earlier is that day.
  const [until, setUntil] = useState(() => (w.grantedPlan && w.grantedUntil ? iso(new Date(new Date(w.grantedUntil).getTime() - 1000)) : ''))
  const { run, busy } = useAction()
  const save = (p: string | null) => run(async () => { await put(`/platform/workspaces/${w.id}/grant`, { plan: p, seats: p && seats ? Number(seats) : null, until: p && until ? until : null }); onDone() }, p ? 'Plan given.' : 'Removed.')
  return <Modal title={`Give ${w.name} a plan`} guard onClose={onClose} footer={<>{w.grantedPlan && <button className="btn ghost remove" disabled={busy} onClick={() => save(null)}>Take it back</button>}<button className="btn ghost" onClick={onClose}>Cancel</button><button className="btn" disabled={busy} onClick={() => save(plan)}>Give plan</button></>}>
    <p className="s-flat">For trials, partners or customers who pay by purchase order. Nothing is charged. If they also pay online, the higher plan counts.</p>
    <div className="form-grid s-three">
      <Field label="Plan">{i => <Select id={i} value={plan} onChange={setPlan} options={PLANS.slice(1).map(p => ({ value: p, label: planName(p) }))} />}</Field>
      <Field label="People" hint="Empty means no limit.">{i => <NumberField id={i} value={seats} onChange={setSeats} min={1} placeholder="No limit" />}</Field>
      <Field label="Until" hint="Empty means no end date.">{i => <DatePicker id={i} value={until} onChange={setUntil} min={todayIso()} placeholder="No end date" />}</Field>
    </div>
  </Modal>
}

function Pause({ name, busy, onClose, onPause }: { name: string; busy: boolean; onClose: () => void; onPause: (reason: string) => void }) {
  const [reason, setReason] = useState('')
  return <Modal title={`Pause ${name}?`} onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button><button className="btn danger" disabled={busy || !reason.trim()} onClick={() => onPause(reason)}>Pause workspace</button></>}>
    <p className="s-flat">Everyone in it is locked out at once and asked to write to support. Nothing is deleted, and you can reopen it any time. Payments are not stopped by this.</p>
    <Field label="Why?" hint="Kept in the activity log. Their admins can read it once you reopen.">{i => <input id={i} className="input" value={reason} maxLength={300} autoFocus onChange={e => setReason(e.target.value)} />}</Field>
  </Modal>
}

interface Person { id: string; name: string; email: string; createdAt: string; sessions: number; workspaces: { id: string; name: string; role: string }[] }
function People() {
  const { text, setText, q } = useTyped()
  const { data, error, reload } = useData<Person[]>(`/platform/users?q=${encodeURIComponent(q)}`)
  const { run, busy } = useAction()
  const confirm = useConfirm()
  const signOut = async (u: Person) => { if (await confirm({ title: `Sign ${u.name} out everywhere?`, body: 'They are signed out on every device within 15 minutes and can sign in again with a new code.', confirm: 'Sign out everywhere' })) run(async () => { await post(`/platform/users/${u.id}/sign-out`); reload() }, `${u.name} is signed out everywhere within 15 minutes.`) }
  return <Section title="People" white>
    <div className="s-tools"><SearchBox label="Search people" placeholder="Search by name or email" value={text} onChange={setText} /></div>
    {error ? <ErrorState error={error} retry={reload} /> : !data ? <Loading rows={2} /> : data.length === 0 ? <Empty title="Nobody matches" /> :
      <Table label="People" cols={[{ label: 'Person', width: '32%' }, { label: 'Workspaces', width: '24%' }, { label: 'Joined', width: '13%' }, { label: 'Signed in on', width: '12%' }, { label: '', width: '170px' }]} rows={data.map(u => ({ key: u.id, cells: [
        <PersonCell name={u.name} sub={u.email} />,
        u.workspaces.length === 0 ? <span className="muted">None</span> : <span className="s-cut s-two">{u.workspaces.map(w => <span key={w.id} className="s-cut"><Link to={`/admin/workspaces/${w.id}`}>{w.name}</Link> <span className="small muted">{w.role}</span></span>)}</span>,
        fmtMoment(u.createdAt), `${u.sessions} device${u.sessions === 1 ? '' : 's'}`,
        u.sessions > 0 && <button className="btn ghost small" disabled={busy} onClick={() => signOut(u)}>Sign out everywhere</button>] }))} />}
    <p className="small muted s-flat">Shows the 50 newest matches.</p>
  </Section>
}

interface Paid { id: string; paidAt: string; amountPaise: number; workspaceId: string; workspace: string; company: string; gstin: string; plan: string; period: string; seats: number }
function Payments() {
  const { data, error, reload } = useData<Paid[]>('/platform/payments')
  const [q, setQ] = useState('')
  const [some, more] = useShown(matches(data ?? [], q, p => `${p.workspace} ${p.company} ${p.id}`), 50, q, 'payments')
  const { run, busy } = useAction()
  return <Section title="Payments" white action={<button className="btn small ghost" disabled={busy} onClick={() => run(() => download('/platform/payments.csv', 'payments.csv'))}><Icon name="download" size={14} />Download for accounts</button>}>
    {error ? <ErrorState error={error} retry={reload} /> : !data ? <Loading rows={2} /> : data.length === 0 ? <Empty title="No payments yet">They appear here as soon as a customer pays.</Empty> : <>
      {data.length > 9 && <SearchBox label="Search payments" placeholder="Search by workspace or reference" value={q} onChange={setQ} />}
      <Table label="Payments" cols={[{ label: 'Paid on', width: '16%' }, { label: 'Workspace', width: '34%' }, { label: 'For', width: '32%' }, { label: 'Amount', num: true }]} rows={some.map(p => ({ key: p.id, cells: [fmtMoment(p.paidAt),
        <span className="s-cut s-two"><Link to={`/admin/workspaces/${p.workspaceId}`} className="s-strong s-cut">{p.workspace}</Link><small className="muted s-cut">{p.id}</small></span>, `${planName(p.plan)}, ${p.seats} people, ${p.period}`, <b>{inr(p.amountPaise)}</b>] }))} />{more}</>}
    <p className="small muted s-flat">Refunds are made in the Razorpay dashboard.</p>
  </Section>
}

function Privacy() {
  const { data, error, reload } = useData<{ id: string; kind: string; createdAt: string; completedAt: string | null; name: string; email: string; due: string; waiting: number; eraseAfter: string | null }[]>('/platform/privacy-requests')
  const { run, busy } = useAction()
  const confirm = useConfirm()
  const done = async (r: { id: string; name: string }) => { if (await confirm({ title: `Approve the deletion of ${r.name}?`, body: 'The owner of their workspace has not answered in time. Their details are erased 7 days from now, and they get an email when it is done.', confirm: 'Approve', danger: true })) run(async () => { await post(`/platform/privacy-requests/${r.id}/approve`); reload() }, 'Approved.') }
  if (error) return <ErrorState error={error} retry={reload} />
  return <Section title="Privacy requests" white>
    {!data ? <Loading rows={2} /> : data.length === 0 ? <Empty title="No requests">When someone asks for their data to be erased, it shows here.</Empty> : <Table label="Privacy requests" cols={[{ label: 'Person', width: '36%' }, { label: 'Asked for', width: '18%' }, { label: 'Asked on', width: '18%' }, { label: 'Status' }]} rows={data.map(r => ({ key: r.id, cells: [<PersonCell name={r.name} sub={r.email} />, planName(r.kind), fmtMoment(r.createdAt),
      r.completedAt ? <Pill tone="mint">Done {fmtMoment(r.completedAt)}</Pill> : r.waiting ? <span className="chips"><span className="muted">Owner answers by {fmtMoment(r.due)}</span><button className="btn small ghost" disabled={busy} onClick={() => done(r)}>Approve</button></span> : <Pill tone="yellow">Erased {fmtMoment(r.eraseAfter)}</Pill>] }))} />}
    <p className="small muted s-flat">Owners approve these themselves. You can approve one for them from day 23 on, so that it is done within 30 days.</p>
  </Section>
}

function Controls() {
  const { data, error, reload } = useData<{ signUpsOpen: boolean; announcement: string; assistantOn: boolean }>('/platform/settings')
  const [text, setText] = useState<string | null>(null)
  const { run, busy } = useAction()
  if (error) return <ErrorState error={error} retry={reload} />
  if (!data) return <Loading rows={2} />
  const save = (v: Partial<typeof data>) => run(async () => { await put('/platform/settings', { ...data, ...v }); setText(null); reload() }, 'Saved.')
  const value = text ?? data.announcement
  return <>
    <Section title="Switches" white><div className="set-rows"><SwitchRow title="Let new companies sign up" desc="When off, invited people can still join their team." checked={data.signUpsOpen} onChange={v => save({ signUpsOpen: v })} />
      <SwitchRow title="Assistant for all workspaces" desc="When off, no workspace can use it and nothing is sent to Anthropic. Their own setting is kept." checked={data.assistantOn} onChange={v => save({ assistantOn: v })} /></div></Section>
    <MeetHostSection />
    <Section title="Announcement" white>
      <Field label="Message to everyone" hint="Shows at the top of the main pages. Leave empty to remove it.">{i => <input id={i} className="input" value={value} maxLength={240} placeholder="Planned maintenance on Sunday, 6 to 7 am" onChange={e => setText(e.target.value)} />}</Field>
      <button className="btn small s-start" disabled={busy || value === data.announcement} onClick={() => save({ announcement: value })}>Save announcement</button>
    </Section>
  </>
}

const DID: Record<string, string> = { meet_connected: 'Connected Google Meet', meet_disconnected: 'Disconnected Google Meet', plan_given: 'Changed a given plan', erasure_approved: 'Approved a deletion', workspace_deleted: 'Deleted a closed workspace', workspace_paused: 'Paused a workspace', workspace_reopened: 'Reopened a workspace', renewal_cancelled: 'Cancelled a renewal', user_signed_out: 'Signed someone out', payments_exported: 'Downloaded payments', settings_changed: 'Changed controls', privacy_request_done: 'Closed a privacy request' }
function Activity() {
  const { data, error, reload } = useData<{ id: number; action: string; at: string; detail: string; actor: string; workspace: string }[]>('/platform/audit')
  if (error) return <ErrorState error={error} retry={reload} />
  return <Section title="What owners did" white>{!data ? <Loading rows={2} /> : data.length === 0 ? <Empty title="Nothing yet" /> : <ul className="s-log">{data.map(a => <li key={a.id}>
    <span><b>{DID[a.action.replace('platform.', '')] ?? a.action}</b>{a.workspace && ` · ${a.workspace}`}<small className="muted">{a.actor}{a.detail && ` · ${a.detail}`}</small></span><span className="muted">{ago(a.at)}</span></li>)}</ul>}</Section>
}
