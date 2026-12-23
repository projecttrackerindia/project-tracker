import { useEffect, useState, type ReactNode } from 'react'
import { Link, NavLink, useParams } from 'react-router-dom'
import { download, post, put } from '../api'
import { Page } from '../Shell'
import { ago, fileSize, fmtMoment, inr, planName, useAction, useAuth, useData } from '../lib'
import { Bar, Empty, ErrorState, Field, Icon, Loading, Modal, Pill, Section, SwitchRow } from '../ui'
import type { Sub } from './Billing'
import { NotFound } from './Static'

const TABS = [['', 'Overview'], ['workspaces', 'Workspaces'], ['people', 'People'], ['payments', 'Payments'], ['privacy', 'Privacy requests'], ['controls', 'Controls'], ['activity', 'Activity']] as const
const TONE: Record<string, string> = { free: 'sand', team: 'lavender', business: 'mint', enterprise: 'yellow' }
const usd = (n: number) => '$' + n.toFixed(2)
const PLANS = ['free', 'team', 'business', 'enterprise']

export default function Admin() {
  const { me } = useAuth()
  const { tab = '', id } = useParams()
  if (!me?.isPlatformAdmin) return <NotFound />
  const at = id ? 'workspaces' : tab
  const body: Record<string, ReactNode> = { '': <Overview />, workspaces: id ? <Workspace key={id} id={id} /> : <Workspaces />, people: <People />, payments: <Payments />, privacy: <Privacy />, controls: <Controls />, activity: <Activity /> }
  return (
    <Page compact eyebrow="Owner admin panel" title={TABS.find(t => t[0] === at)?.[1] ?? 'Not found'} subtitle="Accounts, plans and health. Customers' tasks, messages and files are never shown here.">
      <div className="row" style={{ alignItems: 'flex-start' }}>
        <nav aria-label="Admin sections" className="stack set-nav">
          {TABS.map(([k, l]) => <NavLink key={k} to={`/admin${k ? '/' + k : ''}`} end={k === ''} className={({ isActive }) => 'chip' + (isActive ? ' on' : '')} style={{ textDecoration: 'none', border: 0 }}>{l}</NavLink>)}
        </nav>
        <div className="stack" style={{ flex: '4 1 560px', gap: 16, minWidth: 0 }}>{body[at] ?? <Empty title="Not found" />}</div>
      </div>
    </Page>
  )
}

function Stat({ label, value, note, tone }: { label: string; value: ReactNode; note?: ReactNode; tone: string }) {
  return <div className="card stat" style={{ background: `var(--${tone})` }}><span>{label}</span><b>{value}</b>{note && <span className="small">{note}</span>}</div>
}
function Table({ label, head, children }: { label: string; head: string[]; children: ReactNode }) {
  return <div style={{ overflowX: 'auto' }} tabIndex={0} role="region" aria-label={`${label}, scrolls sideways`}><table className="grid-week"><thead><tr>{head.map(h => <th key={h}>{h}</th>)}</tr></thead><tbody>{children}</tbody></table></div>
}

interface OverviewData {
  workspaces: number; suspended: number; newWorkspaces: number; people: number; activeWorkspaces: number; plans: { plan: string; count: number }[]; paying: number
  monthlyPaise: number; collectedPaise: number; failedPayments: number; signUps: { from: string; count: number }[]; fileBytes: number
  assistant: { configured: boolean; on: boolean; budgetUsd: number; spentUsd: number; requests: number; workspaces: number }
  health: { emailsWaiting: number; emailsSentToday: number; lastEmailError: string; payments: 'off' | 'test' | 'live'; paymentNotices: boolean; gst: boolean; encryption: string; openPrivacyRequests: number }
}
function Overview() {
  const { data: d, error, reload } = useData<OverviewData>('/platform/overview')
  if (error) return <ErrorState error={error} retry={reload} />
  if (!d) return <Loading rows={3} />
  const max = Math.max(1, ...d.signUps.map(s => s.count)), h = d.health, a = d.assistant
  const checks: [string, boolean, string][] = [
    ['Sign-in and report emails', h.emailsWaiting === 0, h.emailsWaiting ? `${h.emailsWaiting} stuck for over 15 minutes. ${h.lastEmailError}` : `${h.emailsSentToday} sent in the last day, none stuck.`],
    ['Payments', h.payments === 'live' && d.failedPayments === 0, h.payments === 'off' ? 'Switched off: no Razorpay key is set.' : h.payments === 'test' ? 'Test key: no real money moves.' : d.failedPayments ? `${d.failedPayments} renewal${d.failedPayments === 1 ? '' : 's'} failing.` : 'Live key, no failing renewals.'],
    ['Payment notices from Razorpay', h.paymentNotices, h.paymentNotices ? 'A webhook secret is set.' : 'No webhook secret: changes are picked up by a regular check instead, within a few hours.'],
    ['Assistant', a.configured && a.on && a.spentUsd < a.budgetUsd * 0.8, !a.configured ? 'Switched off: no Claude key is set.' : !a.on ? 'Switched off by you under Controls.' : a.spentUsd >= a.budgetUsd ? "This month's budget is used up, so it is paused until next month." : `Working. ${usd(Math.max(0, a.budgetUsd - a.spentUsd))} of this month's budget is left.`],
    ['GST', h.gst, h.gst ? 'Added to every price.' : 'Not charged, because your GST number is not set.'],
    ['Encryption keys', h.encryption.startsWith('Google'), h.encryption],
    ['Privacy requests', h.openPrivacyRequests === 0, h.openPrivacyRequests ? `${h.openPrivacyRequests} waiting. Act within 30 days.` : 'None waiting.'],
  ]
  return <>
    <div className="stats">
      <Stat tone="lavender" label="Workspaces" value={d.workspaces} note={`${d.newWorkspaces} new in 30 days · ${d.activeWorkspaces} active this week`} />
      <Stat tone="yellow" label="People" value={d.people} note={`${fileSize(d.fileBytes)} of files`} />
      <Stat tone="mint" label="Monthly income" value={inr(d.monthlyPaise)} note={`${d.paying} paying`} />
      <Stat tone="sand" label="Collected in 30 days" value={inr(d.collectedPaise)} note={d.failedPayments ? `${d.failedPayments} failing` : 'No failed renewals'} />
    </div>
    <div className="row">
      <Section title="New workspaces" white style={{ flex: '1 1 300px' }}>
        <div className="mini-bars" role="img" aria-label={'New workspaces a week, oldest first: ' + d.signUps.map(s => s.count).join(', ')}>
          {d.signUps.map(s => <div key={s.from}><span className="small">{s.count || ''}</span><i style={{ height: `${Math.max(3, (s.count / max) * 100)}px` }} /></div>)}</div>
        <span className="small muted">Each bar is one week. The last one is this week.</span>
      </Section>
      <Section title="Plans" white style={{ flex: '1 1 260px' }}>{d.plans.map(p => <Link key={p.plan} to={`/admin/workspaces?plan=${p.plan}`} className="spread" style={{ color: 'inherit', textDecoration: 'none' }}><Pill tone={TONE[p.plan]}>{planName(p.plan)}</Pill><b>{p.count}</b></Link>)}
        {d.suspended > 0 && <div className="spread"><Pill tone="coral">Paused</Pill><b>{d.suspended}</b></div>}</Section>
    </div>
    {a.configured && <Section title="Assistant this month" white action={<Pill tone={a.on ? 'mint' : 'sand'}>{a.on ? 'On' : 'Off'}</Pill>}>
      <div className="stats"><Stat tone="sand" label="Requests" value={a.requests} note={`${a.workspaces} workspace${a.workspaces === 1 ? '' : 's'} turned it on`} /><Stat tone="sand" label="Estimated cost" value={usd(a.spentUsd)} note={`of ${usd(a.budgetUsd)} a month`} /><Stat tone="sand" label="Budget left" value={usd(Math.max(0, a.budgetUsd - a.spentUsd))} /></div>
      <Bar label="Assistant budget used" grey value={(a.spentUsd / Math.max(0.01, a.budgetUsd)) * 100} />
      <span className="small muted">Counted from Anthropic's list prices, in US dollars before tax. Your Anthropic bill is the exact figure. Questions and answers are not stored, so they can't be shown.</span>
    </Section>}
    <Section title="Health" white>{checks.map(([t, ok, text]) => <div key={t} style={{ display: 'flex', gap: 12, alignItems: 'flex-start' }}>
      <span className="health" style={{ background: ok ? 'var(--mint)' : 'var(--yellow)' }}><Icon name={ok ? 'check' : 'alert'} size={15} /></span><div style={{ minWidth: 0 }}><b>{t}</b><div className="small muted" style={{ overflowWrap: 'anywhere' }}>{text}</div></div></div>)}</Section>
  </>
}

function useTyped(ms = 250) {
  const [text, setText] = useState(''), [q, setQ] = useState('')
  useEffect(() => { const t = setTimeout(() => setQ(text.trim()), ms); return () => clearTimeout(t) }, [text, ms])
  return { text, setText, q }
}

interface Row { id: string; name: string; owner: string; people: number; seats: number | null; plan: string; source: string; suspended: boolean; createdAt: string; lastActiveAt: string | null }
function Workspaces() {
  const { text, setText, q } = useTyped()
  const [plan, setPlan] = useState(() => new URLSearchParams(location.search).get('plan') ?? '')
  const [page, setPage] = useState(0)
  useEffect(() => setPage(0), [q, plan])
  const { data, error, reload } = useData<{ total: number; size: number; items: Row[] }>(`/platform/workspaces?q=${encodeURIComponent(q)}&plan=${plan}&page=${page}`)
  return <Section title={data ? `${data.total} workspace${data.total === 1 ? '' : 's'}` : 'Workspaces'} white>
    <input className="input" type="search" placeholder="Search by name or email" aria-label="Search workspaces" value={text} onChange={e => setText(e.target.value)} />
    <div className="chips">{['', ...PLANS, 'suspended'].map(p => <button key={p} className={'chip' + (plan === p ? ' on' : '')} aria-pressed={plan === p} onClick={() => setPlan(p)}>{p === '' ? 'All' : p === 'suspended' ? 'Paused' : planName(p)}</button>)}</div>
    {error ? <ErrorState error={error} retry={reload} /> : !data ? <Loading rows={2} /> : data.items.length === 0 ? <Empty title="No workspaces match" /> :
      <Table label="Workspaces" head={['Workspace', 'Plan', 'People', 'Last active', 'Created']}>{data.items.map(w => <tr key={w.id}>
        <td style={{ minWidth: 200 }}><Link to={`/admin/workspaces/${w.id}`}><b>{w.name}</b></Link><div className="small muted">{w.owner}</div></td>
        <td><Pill tone={w.suspended ? 'coral' : TONE[w.plan]}>{w.suspended ? 'Paused' : planName(w.plan)}</Pill></td>
        <td style={{ whiteSpace: 'nowrap' }}>{w.people}{w.seats !== null && <span className="muted"> of {w.seats}</span>}</td><td style={{ whiteSpace: 'nowrap' }}>{w.lastActiveAt ? ago(w.lastActiveAt) : '—'}</td><td style={{ whiteSpace: 'nowrap' }}>{fmtMoment(w.createdAt)}</td></tr>)}</Table>}
    {data && data.total > data.size && <div className="spread"><button className="btn ghost small" disabled={page === 0} onClick={() => setPage(p => p - 1)}>Previous</button><span className="small muted">Page {page + 1} of {Math.ceil(data.total / data.size)}</span>
      <button className="btn ghost small" disabled={(page + 1) * data.size >= data.total} onClick={() => setPage(p => p + 1)}>Next</button></div>}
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
  const [dialog, setDialog] = useState<'' | 'plan' | 'pause' | 'cancel'>('')
  const { run, busy } = useAction()
  if (error) return <ErrorState error={error} retry={reload} />
  if (!w) return <Loading rows={3} />
  const act = (path: string, done: string, body?: unknown) => run(async () => { await post(`/platform/workspaces/${id}/${path}`, body); setDialog(''); reload() }, done)
  const renews = w.subscriptions.some(s => ['active', 'pending', 'authenticated', 'halted'].includes(s.status) && !s.cancelAtPeriodEnd)
  return <>
    <Link to="/admin/workspaces" className="small">← All workspaces</Link>
    <Section title={w.name} white action={<Pill tone={w.suspendedAt ? 'coral' : TONE[w.current.plan]}>{w.suspendedAt ? 'Paused' : planName(w.current.plan)}</Pill>}>
      {w.suspendedAt && <p style={{ margin: 0 }}>Paused {fmtMoment(w.suspendedAt)}: {w.suspendedReason}</p>}
      <div className="stats"><Stat tone="sand" label="People" value={w.people.length} note={w.current.seats === null ? 'No limit' : `of ${w.current.seats} seats`} /><Stat tone="sand" label="Projects" value={w.projects} note={`${w.tasks} task${w.tasks === 1 ? '' : 's'}`} /><Stat tone="sand" label="Files" value={fileSize(w.fileBytes)} /><Stat tone="sand" label="Assistant" value={w.assistantOn ? 'On' : 'Off'} note={`${w.assistantRequests} request${w.assistantRequests === 1 ? '' : 's'} this month, ${usd(w.assistantCostUsd)}`} /></div>
      <p className="small muted" style={{ margin: 0 }}>Created {fmtMoment(w.createdAt)}. {w.current.source === 'granted' ? `Plan given by you${w.current.until ? ` until ${fmtMoment(w.current.until)}` : ', no end date'}.` : w.current.source === 'paid' ? `Paid until ${fmtMoment(w.current.until)}.` : ''} {w.billingName && `Invoices to ${w.billingName}${w.billingGstin && `, GSTIN ${w.billingGstin}`}.`}</p>
      <div className="chips">
        <button className="btn small" onClick={() => setDialog('plan')}>Give a plan</button>
        {w.suspendedAt ? <button className="btn small ghost" disabled={busy} onClick={() => act('reactivate', 'Reopened.')}>Reopen</button> : id !== me?.workspaceId && <button className="btn small ghost" onClick={() => setDialog('pause')}>Pause workspace</button>}
        {renews && <button className="btn small ghost" onClick={() => setDialog('cancel')}>Cancel renewal</button>}
        {w.subscriptions.length > 0 && <button className="btn small ghost" disabled={busy} onClick={() => act('billing/refresh', 'Checked with Razorpay.')}>Check with Razorpay</button>}
      </div>
    </Section>
    <Section title="People" white><Table label="People" head={['Person', 'Role', 'Status']}>{w.people.map(p => <tr key={p.userId}><td style={{ minWidth: 200 }}><b>{p.name}</b><div className="small muted">{p.email}</div></td><td>{p.role}</td><td>{p.status}</td></tr>)}</Table></Section>
    {w.subscriptions.length > 0 && <Section title="Subscriptions" white>{w.subscriptions.map(s => <div key={s.id} className="spread card" style={{ border: '1px solid var(--line)' }}><span><b>{planName(s.plan)}</b> · {s.seats} people · {s.period}<span className="small muted" style={{ display: 'block' }}>{s.providerId} · {s.status}{s.cancelAtPeriodEnd && ', will not renew'}{s.paidThrough && ` · paid until ${fmtMoment(s.paidThrough)}`}</span></span><b>{inr(s.amountPaise)}</b></div>)}</Section>}
    {w.payments.length > 0 && <Section title="Payments" white>{w.payments.map(p => <div key={p.id} className="spread"><span>{fmtMoment(p.paidAt)} <span className="small muted">{p.id}</span></span><b>{inr(p.amountPaise)}</b></div>)}</Section>}
    {dialog === 'plan' && <GivePlan w={w} onClose={() => setDialog('')} onDone={() => { setDialog(''); reload() }} />}
    {dialog === 'pause' && <Pause name={w.name} busy={busy} onClose={() => setDialog('')} onPause={reason => act('suspend', 'Paused.', { reason })} />}
    {dialog === 'cancel' && <Modal title="Cancel their renewal?" onClose={() => setDialog('')} footer={<><button className="btn ghost" onClick={() => setDialog('')}>Keep it</button><button className="btn danger" disabled={busy} onClick={() => act('billing/cancel', 'Renewal cancelled.')}>Cancel renewal</button></>}><p style={{ margin: 0 }}>{w.name} won't be charged again and keeps its plan until the end of the time already paid for. To refund a payment, use the Razorpay dashboard.</p></Modal>}
  </>
}

function GivePlan({ w, onClose, onDone }: { w: Detail; onClose: () => void; onDone: () => void }) {
  const [plan, setPlan] = useState(w.grantedPlan ?? 'team')
  const [seats, setSeats] = useState(w.grantedSeats ? String(w.grantedSeats) : '')
  const [until, setUntil] = useState('')
  const { run, busy } = useAction()
  const save = (p: string | null) => run(async () => { await put(`/platform/workspaces/${w.id}/grant`, { plan: p, seats: p && seats ? Number(seats) : null, until: p && until ? until : null }); onDone() }, p ? 'Plan given.' : 'Removed.')
  return <Modal title={`Give ${w.name} a plan`} onClose={onClose} footer={<>{w.grantedPlan && <button className="btn ghost" style={{ marginRight: 'auto' }} disabled={busy} onClick={() => save(null)}>Take it back</button>}<button className="btn ghost" onClick={onClose}>Cancel</button><button className="btn" disabled={busy} onClick={() => save(plan)}>Give plan</button></>}>
    <p style={{ margin: 0 }}>For trials, partners or customers who pay by purchase order. Nothing is charged. If they also pay online, the higher plan counts.</p>
    <div className="form-grid">
      <Field label="Plan">{i => <select id={i} className="select" value={plan} onChange={e => setPlan(e.target.value)}>{PLANS.slice(1).map(p => <option key={p} value={p}>{planName(p)}</option>)}</select>}</Field>
      <Field label="People" hint="Empty means no limit.">{i => <input id={i} type="number" min="1" className="input" value={seats} onChange={e => setSeats(e.target.value)} />}</Field>
      <Field label="Until" hint="Empty means no end date.">{i => <input id={i} type="date" className="input" value={until} onChange={e => setUntil(e.target.value)} />}</Field>
    </div>
  </Modal>
}

function Pause({ name, busy, onClose, onPause }: { name: string; busy: boolean; onClose: () => void; onPause: (reason: string) => void }) {
  const [reason, setReason] = useState('')
  return <Modal title={`Pause ${name}?`} onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button><button className="btn danger" disabled={busy || !reason.trim()} onClick={() => onPause(reason)}>Pause workspace</button></>}>
    <p style={{ margin: 0 }}>Everyone in it is locked out at once and asked to write to support. Nothing is deleted, and you can reopen it any time. Payments are not stopped by this.</p>
    <Field label="Why?" hint="Kept in the activity log. Their admins can read it once you reopen.">{i => <input id={i} className="input" value={reason} maxLength={300} onChange={e => setReason(e.target.value)} />}</Field>
  </Modal>
}

interface Person { id: string; name: string; email: string; createdAt: string; sessions: number; workspaces: { id: string; name: string; role: string }[] }
function People() {
  const { text, setText, q } = useTyped()
  const { data, error, reload } = useData<Person[]>(`/platform/users?q=${encodeURIComponent(q)}`)
  const { run, busy } = useAction()
  return <Section title="People" white>
    <input className="input" type="search" placeholder="Search by name or email" aria-label="Search people" value={text} onChange={e => setText(e.target.value)} />
    {error ? <ErrorState error={error} retry={reload} /> : !data ? <Loading rows={2} /> : data.length === 0 ? <Empty title="Nobody matches" /> :
      <Table label="People" head={['Person', 'Workspaces', 'Joined', 'Signed in on', '']}>{data.map(u => <tr key={u.id}>
        <td style={{ minWidth: 200 }}><b>{u.name}</b><div className="small muted">{u.email}</div></td>
        <td>{u.workspaces.map(w => <div key={w.id}><Link to={`/admin/workspaces/${w.id}`}>{w.name}</Link> <span className="small muted">{w.role}</span></div>)}</td>
        <td style={{ whiteSpace: 'nowrap' }}>{fmtMoment(u.createdAt)}</td><td style={{ whiteSpace: 'nowrap' }}>{u.sessions} device{u.sessions === 1 ? '' : 's'}</td>
        <td>{u.sessions > 0 && <button className="link-btn small" style={{ whiteSpace: 'nowrap' }} disabled={busy} onClick={() => run(async () => { await post(`/platform/users/${u.id}/sign-out`); reload() }, `${u.name} is signed out everywhere within 15 minutes.`)}>Sign out everywhere</button>}</td></tr>)}</Table>}
    <p className="small muted" style={{ margin: 0 }}>Shows the 50 newest matches.</p>
  </Section>
}

interface Paid { id: string; paidAt: string; amountPaise: number; workspaceId: string; workspace: string; company: string; gstin: string; plan: string; period: string; seats: number }
function Payments() {
  const { data, error, reload } = useData<Paid[]>('/platform/payments')
  const { run, busy } = useAction()
  return <Section title="Payments" white action={<button className="btn small ghost" disabled={busy} onClick={() => run(() => download('/platform/payments.csv', 'payments.csv'))}><Icon name="download" size={14} />Download for accounts</button>}>
    {error ? <ErrorState error={error} retry={reload} /> : !data ? <Loading rows={2} /> : data.length === 0 ? <Empty title="No payments yet">They appear here as soon as a customer pays.</Empty> :
      <Table label="Payments" head={['Paid', 'Workspace', 'For', 'Amount']}>{data.map(p => <tr key={p.id}><td style={{ whiteSpace: 'nowrap' }}>{fmtMoment(p.paidAt)}</td><td><Link to={`/admin/workspaces/${p.workspaceId}`}><b>{p.workspace}</b></Link><div className="small muted">{p.id}</div></td>
        <td>{planName(p.plan)}, {p.seats} people, {p.period}</td><td><b>{inr(p.amountPaise)}</b></td></tr>)}</Table>}
    <p className="small muted" style={{ margin: 0 }}>Refunds are made in the Razorpay dashboard.</p>
  </Section>
}

function Privacy() {
  const { data, error, reload } = useData<{ id: string; kind: string; createdAt: string; completedAt: string | null; name: string; email: string }[]>('/platform/privacy-requests')
  const { run, busy } = useAction()
  if (error) return <ErrorState error={error} retry={reload} />
  return <Section title="Privacy requests" white>
    {!data ? <Loading rows={2} /> : data.length === 0 ? <Empty title="No requests">When someone asks for their data to be erased, it shows here.</Empty> : data.map(r => <div key={r.id} className="spread card" style={{ border: '1px solid var(--line)' }}>
      <span><b>{r.name}</b> · {r.kind}<span className="small muted" style={{ display: 'block' }}>{r.email} · asked {fmtMoment(r.createdAt)}</span></span>
      {r.completedAt ? <Pill tone="mint">Done {fmtMoment(r.completedAt)}</Pill> : <button className="btn small ghost" disabled={busy} onClick={() => run(async () => { await post(`/platform/privacy-requests/${r.id}/done`); reload() }, 'Marked as done.')}>Mark as done</button>}</div>)}
    <p className="small muted" style={{ margin: 0 }}>Marking a request as done only records it. Erase the data first.</p>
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
    <Section title="Sign-ups" white><SwitchRow title="Let new companies sign up" desc="When off, invited people can still join their team." checked={data.signUpsOpen} onChange={v => save({ signUpsOpen: v })} /></Section>
    <Section title="Assistant" white><SwitchRow title="Assistant for all workspaces" desc="When off, no workspace can use it and nothing is sent to Anthropic. Their own setting is kept." checked={data.assistantOn} onChange={v => save({ assistantOn: v })} /></Section>
    <Section title="Announcement" white>
      <Field label="Message to everyone" hint="Shows at the top of the main pages. Leave empty to remove it.">{i => <input id={i} className="input" value={value} maxLength={240} placeholder="Planned maintenance on Sunday, 6 to 7 am" onChange={e => setText(e.target.value)} />}</Field>
      <button className="btn" style={{ alignSelf: 'flex-start' }} disabled={busy || value === data.announcement} onClick={() => save({ announcement: value })}>Save announcement</button>
    </Section>
  </>
}

const DID: Record<string, string> = { plan_given: 'Changed a given plan', workspace_paused: 'Paused a workspace', workspace_reopened: 'Reopened a workspace', renewal_cancelled: 'Cancelled a renewal', user_signed_out: 'Signed someone out', payments_exported: 'Downloaded payments', settings_changed: 'Changed controls', privacy_request_done: 'Closed a privacy request' }
function Activity() {
  const { data, error, reload } = useData<{ id: number; action: string; at: string; detail: string; actor: string; workspace: string }[]>('/platform/audit')
  if (error) return <ErrorState error={error} retry={reload} />
  return <Section title="What owners did" white>{!data ? <Loading rows={2} /> : data.length === 0 ? <Empty title="Nothing yet" /> : data.map(a => <div key={a.id} className="spread card" style={{ border: '1px solid var(--line)' }}>
    <span><b>{DID[a.action.replace('platform.', '')] ?? a.action}</b>{a.workspace && ` · ${a.workspace}`}<span className="small muted" style={{ display: 'block' }}>{a.actor}{a.detail && ` · ${a.detail}`}</span></span><span className="small muted">{ago(a.at)}</span></div>)}</Section>
}
