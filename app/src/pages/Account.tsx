import { useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { del, download, post, put } from '../api'
import { Checkbox, NumberField, Segmented, Select, useConfirm } from '../controls'
import { ago, askWho, changed, fileSize, firstName, fmtMoment, useAction, useAuth, useData, useDirectory, useToast } from '../lib'
import { useShown } from '../lists'
import { peopleOptions, PersonCell, SearchBox, SetRow } from '../settings-ui'
import type { Handover, LeaveRules, Member } from '../types'
import { InvitationsSection } from './Invitations'
import { SecondStepSection } from './SecondStep'
import { ErrorState, Field, Icon, Loading, Modal, Pill, Section, SwitchRow } from '../ui'

/* Your account (devices, address, deletion), people who leave, leave rules, and closing the workspace. */

const count = (n: number, one: string, many = one + 's') => `${n.toLocaleString('en-IN')} ${n === 1 ? one : many}`

/** A 6-digit code from an email, with a way to get it. The space is there from the start, so nothing moves when it arrives. */
export function CodeField({ label, hint, value, onChange }: { label: string; hint?: string; value: string; onChange: (v: string) => void }) {
  return <Field label={label} hint={hint}>{id => <input id={id} className="input ac-code" inputMode="numeric" autoComplete="one-time-code" placeholder="6 digits" value={value} onChange={e => onChange(e.target.value.replace(/\D/g, '').slice(0, 6))} />}</Field>
}

/* ---------------- Sign-in & devices ---------------- */
interface Device { id: string; device: string; signedInAt: string; lastUsedAt: string; current: boolean }
export function DevicesSection() {
  const { me } = useAuth()
  const { data, error, reload } = useData<Device[]>('/auth/sessions')
  const { run, busy } = useAction()
  const confirm = useConfirm()
  const [changing, setChanging] = useState(false)
  const [some, more] = useShown(data ?? [], 10, '', 'devices')
  const end = async (d: Device) => { if (await confirm({ title: `Sign out ${d.device}?`, body: 'It is signed out at once, also a page that is open there now.', confirm: 'Sign out', danger: true })) run(async () => { await del(`/auth/sessions/${d.id}`); reload() }, 'Signed out there.') }
  const endAll = async () => { if (await confirm({ title: 'Sign out everywhere else?', body: 'You stay signed in here. Every other device is signed out at once.', confirm: 'Sign out everywhere else', danger: true })) run(async () => { await post('/auth/sessions/end-others'); reload() }, 'Signed out everywhere else.') }
  return <>
    <Section title="Your email address" white><div className="set-rows">
      <div className="set-row act"><span className="s-cut"><b className="s-cut">{me?.email}</b><small>Sign-in codes go here. There is no password.</small></span><button className="btn small ghost" onClick={() => setChanging(true)}>Change</button></div></div></Section>
    <SecondStepSection />
    <InvitationsSection />
    <Section title="Where you are signed in" white action={(data?.length ?? 0) > 1 && <button className="btn small ghost remove" disabled={busy} onClick={endAll}>Sign out everywhere else</button>}>
      {error && !data ? <ErrorState error={error} retry={reload} /> : !data ? <Loading rows={2} /> : <ul className="s-lines">{some.map(d => <li key={d.id}><span className="line-mark sand"><Icon name={/iPhone|iPad|Android/.test(d.device) ? 'user' : 'board'} size={16} /></span>
        <span className="line-text"><b>{d.device}</b><small>{d.current ? 'You are using it now' : `Last used ${ago(d.lastUsedAt)}`} · signed in {fmtMoment(d.signedInAt)}</small></span>
        {d.current ? <Pill tone="mint">This device</Pill> : <button className="btn small ghost" disabled={busy} aria-label={`Sign out ${d.device}`} onClick={() => end(d)}>Sign out</button>}</li>)}</ul>}
      {more}
      <p className="small muted s-flat">We keep the browser's name and when it was last used. Never an address or a place. You get an email when a browser you haven't used before signs in.</p>
    </Section>
    {changing && <EmailModal onClose={() => setChanging(false)} />}
  </>
}

function EmailModal({ onClose }: { onClose: () => void }) {
  const { me, reloadMe } = useAuth()
  const { run, busy } = useAction()
  const [email, setEmail] = useState(''), [sent, setSent] = useState(false), [v, setV] = useState({ now: '', next: '' })
  const start = () => run(async () => { await post('/me/email/start', { email: email.trim() }); setSent(true); setV({ now: '', next: '' }) })
  const save = () => run(async () => { await post('/me/email/verify', { email: email.trim(), currentCode: v.now, newCode: v.next }); await reloadMe(); changed(); onClose() }, 'Your email address is changed.')
  return <Modal title="Change your email address" size="small" guard={sent} onClose={onClose} footer={<><button className="btn ghost" onClick={sent ? () => setSent(false) : onClose}>{sent ? 'Back' : 'Cancel'}</button>
    <button className="btn" form="email-form" disabled={busy || (sent ? v.now.length !== 6 || v.next.length !== 6 : !email.includes('@'))}>{sent ? 'Change address' : 'Send the codes'}</button></>}>
    <form id="email-form" className="stack s-roomy" onSubmit={e => { e.preventDefault(); (sent ? save : start)() }}>
      {!sent ? <Field label="New email address" hint="We send a code to this address and one to your present one.">{id => <input id={id} className="input" type="email" value={email} onChange={e => setEmail(e.target.value)} autoComplete="email" maxLength={320} autoFocus />}</Field> : <>
        <p className="s-flat">Two emails are on their way. The codes work for 10 minutes.</p>
        <CodeField label={`Code sent to ${me?.email}`} value={v.now} onChange={now => setV({ ...v, now })} />
        <CodeField label={`Code sent to ${email.trim()}`} hint="No code there? The address may already have an account." value={v.next} onChange={next => setV({ ...v, next })} /></>}
      <p className="small muted s-flat">You are signed out on your other devices. No access to the present address? Write to support@projecttracker.in.</p>
    </form></Modal>
}

/* ---------------- Deleting an account ---------------- */
interface MyRequest { asked: string | null; answerBy: string | null; workspaces: { name: string; approved: boolean; eraseAfter: string | null; done: boolean }[] }
export function DeleteAccountRow() {
  const { data, reload } = useData<MyRequest>('/me/delete-request')
  const { run, busy } = useAction()
  const confirm = useConfirm()
  const ask = async () => {
    if (await confirm({ title: 'Delete your account?', body: 'An owner of each workspace you are in approves it. 7 days after that we erase your name, email address, phone number and other personal details, and email you when all is done. You can change your mind until then. Work you did, your messages and your files stay with the company under “Former member”.', confirm: 'Ask to delete', cancel: 'Keep my account', danger: true }))
      run(async () => { await post('/me/delete-request'); reload() }, 'Request sent to the owner.')
  }
  const keep = () => run(async () => { await del('/me/delete-request'); reload() }, 'Your account stays.')
  if (!data?.asked) return <div className="set-row act"><span><b>Delete my account</b><small>An owner approves it, and you have 7 more days to change your mind.</small></span><button className="btn small ghost remove" disabled={busy || !data} onClick={ask}>Ask to delete</button></div>
  return <div className="set-row act"><span><b>You asked to delete your account</b>{data.workspaces.map(w => <small key={w.name}>{w.name}: {w.done ? 'your details are erased' : w.approved ? `erased on ${fmtMoment(w.eraseAfter)}` : `waiting for the owner, who should answer by ${fmtMoment(data.answerBy)}`}</small>)}</span>
    <button className="btn small" disabled={busy} onClick={keep}>Keep my account</button></div>
}

type Plan = Record<'goes' | 'stays', { what: string; count: number }[]>
interface Request { id: string; memberId: string; name: string; email: string; createdAt: string; answerBy: string; approvedAt: string | null; eraseAfter: string | null; plan: Plan }
/** For owners: people who want to be deleted. Not shown while there are none. */
export function DeletionRequests() {
  const { data, reload } = useData<Request[]>('/privacy/requests')
  const { run, busy } = useAction()
  const [open, setOpen] = useState<Request | null>(null)
  if (!data?.length) return null
  return <Section title="People who want to be deleted" white action={<Pill tone="yellow">{data.length}</Pill>}>
    <ul className="s-lines">{data.map(r => <li key={r.id}><span className="line-text"><b>{r.name}</b><small>{r.approvedAt ? `Approved. Erased on ${fmtMoment(r.eraseAfter)}` : `Asked on ${fmtMoment(r.createdAt)}. Please answer by ${fmtMoment(r.answerBy)}`}</small></span>
      {r.approvedAt ? <button className="btn small ghost" disabled={busy} onClick={() => run(async () => { await post(`/privacy/requests/${r.id}/undo`); reload() }, 'Taken back. Nothing will be erased for now.')}>Take back</button>
        : <button className="btn small" aria-label={`Review the request of ${r.name}`} onClick={() => setOpen(r)}>Review</button>}</li>)}</ul>
    {open && <EraseModal r={open} onClose={() => setOpen(null)} onDone={reload} />}
  </Section>
}

function EraseModal({ r, onClose, onDone }: { r: Request; onClose: () => void; onDone: () => void }) {
  const { run, busy } = useAction()
  const [code, setCode] = useState(''), [sent, setSent] = useState(false)
  const list = (side: ReactNode[]) => <ul className="ac-list">{side.map((x, i) => <li key={i}>{x}</li>)}</ul>
  const lines = (l: Plan['goes']) => l.filter(c => c.count > 0).map(c => `${c.count.toLocaleString('en-IN')} ${c.what}`)
  return <Modal title={`Delete ${r.name}?`} guard={sent} onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Not now</button>
    <button className="btn danger" disabled={busy || code.length !== 6} onClick={() => run(async () => { await post(`/privacy/requests/${r.id}/approve`, { code }); onDone(); onClose() }, `Approved. ${firstName(r.name)} has 7 days to change their mind.`)}>Approve deletion</button></>}>
    <div className="ac-two"><div><h3>Goes for good</h3>{list(['Name, email address, phone, job title', 'Their place in the org chart', ...lines(r.plan.goes)])}</div>
      <div><h3>Stays, under “Former member”</h3>{list(lines(r.plan.stays).length ? lines(r.plan.stays) : ['Nothing: they have no work here yet'])}</div></div>
    <p className="small muted s-flat">Nothing happens for 7 days. Where people wrote their name in a message, comment or task, it stays. To pass their open tasks to someone, <Link to="/settings/team" onClick={onClose}>remove them from the team</Link> first.</p>
    <Confirm what="erase" sent={sent} onSent={() => setSent(true)} code={code} setCode={setCode} />
  </Modal>
}
function Confirm({ what, sent, onSent, code, setCode }: { what: 'erase' | 'close'; sent: boolean; onSent: () => void; code: string; setCode: (v: string) => void }) {
  const { me } = useAuth()
  const { run, busy } = useAction()
  return <div className="ac-confirm"><CodeField label="Code from your email" hint={sent ? `Sent to ${me?.email}. It works for 10 minutes.` : 'So that nobody else can do this on your computer.'} value={code} onChange={setCode} />
    <button type="button" className="btn ghost" disabled={busy} onClick={() => run(async () => { await post('/me/confirm-code', { for: what }); onSent() })}>{sent ? 'Send again' : 'Email me a code'}</button></div>
}

/* ---------------- Removing someone, and bringing them back ---------------- */
export function RemoveModal({ member, onClose, onDone }: { member: Member; onClose: () => void; onDone: () => void }) {
  const { data: h, error, reload } = useData<Handover>(`/members/${member.id}/handover`)
  const { members } = useDirectory()
  const { run, busy } = useAction()
  const toast = useToast()
  const [v, setV] = useState({ tasks: '', projects: '' })
  const others = members.filter(m => m.id !== member.id && m.status === 'Active'), name = firstName(member.name)
  const go = () => run(async () => {
    const q = new URLSearchParams(); if (v.tasks) q.set('tasksTo', v.tasks); if (v.projects) q.set('projectsTo', v.projects)
    const r = await del<{ leftOpen: number }>(`/members/${member.id}?${q}`)
    changed(); onDone(); onClose(); toast(`${member.name} is removed.${r.leftOpen ? ` ${count(r.leftOpen, 'task has', 'tasks have')} no owner now.` : ''}`, false, r.leftOpen ? { label: 'See tasks', to: '/tasks' } : undefined)
  })
  const also = h ? [h.reports > 0 && `${count(h.reports, 'person', 'people')} will report to ${h.reportsMoveTo ?? 'no one'}`, h.approvals > 0 && `${count(h.approvals, 'request')} waiting for ${name} ${h.approvals === 1 ? 'goes' : 'go'} to the next manager`, h.backupFor > 0 && `${name} stops being a backup approver`, h.timerRunning && `${name}'s running timer is stopped and saved`, h.elsewhere && 'Work in projects you can\'t see is left without an owner'].filter(Boolean) as string[] : []
  return <Modal title={`Remove ${member.name}?`} onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button><button className="btn danger" disabled={busy || !h} onClick={go}>Remove</button></>}>
    {error ? <ErrorState error={error} retry={reload} /> : <>
      <p className="s-flat">{name} loses access right away. Hours and finished work stay.</p>
      {!h ? <Loading rows={2} /> : <>
        {h.tasks === 0 && h.leads.length === 0 && <p className="muted s-flat">There are no open tasks or projects to pass on.</p>}
        {h.tasks > 0 && <Field label={`Who takes over ${count(h.tasks, 'open task')}?`}>{id => <Select id={id} value={v.tasks} onChange={tasks => setV({ ...v, tasks })} options={peopleOptions(others, 'No one yet')} />}</Field>}
        {h.leads.length > 0 && <Field label={`Who leads ${h.leads.length === 1 ? h.leads[0] : `${h.leads.length} projects`}?`} hint={h.leads.length > 1 ? h.leads.slice(0, 5).join(', ') + (h.leads.length > 5 ? ` and ${h.leads.length - 5} more` : '') : undefined}>{id => <Select id={id} value={v.projects} onChange={projects => setV({ ...v, projects })} options={peopleOptions(others.filter(m => m.role !== 'Guest'), 'No one yet')} />}</Field>}
        {also.length > 0 && <ul className="ac-list">{also.map(x => <li key={x}>{x}</li>)}</ul>}</>}
    </>}
  </Modal>
}

interface Former { id: string; name: string; email: string; role: string; title: string; avatarColor: string }
export function FormerPeople({ onDone }: { onDone: () => void }) {
  const { data, reload } = useData<Former[]>('/members/former')
  const { run, busy } = useAction()
  const [q, setQ] = useState('')
  const [some, more] = useShown((data ?? []).filter(m => `${m.name} ${m.email}`.toLowerCase().includes(q.trim().toLowerCase())), 10, q, 'people')
  if (!data?.length) return null
  return <Section title="Left the team" white>
    {data.length > 5 && <SearchBox label="Search people who left" placeholder="Search by name or email" value={q} onChange={setQ} />}
    <ul className="s-lines">{some.map(m => <li key={m.id}><PersonCell name={m.name} color={m.avatarColor} sub={[m.title, m.name !== m.email && m.email].filter(Boolean).join(' · ')} /><span className="ac-end"><button className="btn small ghost" disabled={busy} aria-label={`Bring back ${m.name}`} onClick={() => run(async () => { await post(`/members/${m.id}/restore`); reload(); onDone() }, `${firstName(m.name)} gets an invitation by email.`)}>Bring back</button></span></li>)}</ul>{more}
    <p className="small muted s-flat">Someone you bring back starts without projects and chats, so add them again. Their tasks and hours are still theirs.</p>
  </Section>
}

/* ---------------- Leave rules ---------------- */
export function LeaveRulesSection() {
  const { data, setData } = useData<LeaveRules>('/leave/rules')
  const { run, busy } = useAction()
  const [draft, setDraft] = useState<LeaveRules | null>(null)
  if (!data) return <Loading rows={3} />
  const f = draft ?? data
  const set = (p: Partial<LeaveRules>) => setDraft({ ...f, ...p })
  const rule = (kind: string, p: Partial<LeaveRules['rules'][number]>) => set({ rules: f.rules.map(r => (r.kind === kind ? { ...r, ...p } : r)) })
  const save = () => run(async () => { setData(await put<LeaveRules>('/leave/rules', { ...f, rules: f.rules.map(r => ({ ...r, daysPerYear: Number(r.daysPerYear) || 0, carryOver: Number(r.carryOver) || 0 })) })); setDraft(null); changed() }, 'Saved. Everyone sees their balance on the Leave page.')
  return <>
    <Section title="Count leave" white><div className="set-rows">
      <SwitchRow title="Count leave against allowances" desc="People see what they have left when they ask, and you see it when you approve. Off until you set it up: how many days are due differs by state, so check with your advisor." checked={f.on} onChange={on => set({ on })} />
      <SetRow label="The leave year starts in">{id => <Segmented id={id} label="The leave year starts in" value={String(f.yearStartMonth)} onChange={m => set({ yearStartMonth: Number(m) })} options={[{ value: '1', label: 'January' }, { value: '4', label: 'April' }]} />}</SetRow>
    </div></Section>
    {f.on && <Section title="Kinds of leave" white><div className="ac-rules">{f.rules.map(r => <div key={r.kind} className={r.active ? 'on' : ''}>
      <Checkbox checked={r.active} onChange={active => rule(r.kind, { active })}><b>{r.label}</b></Checkbox>
      {r.kind === 'Unpaid' ? <p className="small muted s-flat">No limit. Counted for payroll.</p> : r.kind === 'CompOff' ? <p className="small muted s-flat">Starts at zero. Add days when someone works on a day off, on the Leave page.</p>
        : r.active && <div className="ac-rule"><Field label="Days a year">{id => <NumberField id={id} value={String(r.daysPerYear)} onChange={v => rule(r.kind, { daysPerYear: v as unknown as number })} max={366} step={0.5} />}</Field>
          <Field label="Given">{id => <Select id={id} value={r.monthly ? 'm' : 'y'} onChange={v => rule(r.kind, { monthly: v === 'm' })} options={[{ value: 'y', label: 'All at once' }, { value: 'm', label: 'Every month' }]} />}</Field>
          <Field label="Days carried over at most">{id => <NumberField id={id} value={String(r.carryOver)} onChange={v => rule(r.kind, { carryOver: v as unknown as number })} max={366} step={0.5} />}</Field></div>}
    </div>)}</div>
      <p className="small muted s-flat">People who are here when you turn this on get the whole year. Those who join later get a share for the months left. Changing a number changes this year for everyone; days added by hand stay.</p></Section>}
    <div className="ac-save"><button className="btn" disabled={busy || !draft} onClick={save}>Save</button>{draft && <button className="btn ghost" onClick={() => setDraft(null)}>Undo changes</button>}{!draft && data.on && <Link to="/leave" className="btn ghost">See everyone's balance</Link>}</div>
  </>
}

/* ---------------- Closing the workspace ---------------- */
interface Closure { closed: boolean; deleteAfter: string | null; owner: boolean; counts: { people: number; projects: number; tasks: number; messages: number; files: number; fileBytes: number } | null }
const inside = (c: NonNullable<Closure['counts']>) => [count(c.people, 'person', 'people'), count(c.projects, 'project'), count(c.tasks, 'task'), count(c.messages, 'message'), `${count(c.files, 'file')}${c.files ? ` (${fileSize(c.fileBytes)})` : ''}`]
const DownloadAll = ({ ghost }: { ghost?: boolean }) => { const { run, busy } = useAction(); return <button className={'btn' + (ghost ? ' small' : '')} disabled={busy} onClick={() => run(() => download('/workspace/export', 'workspace.zip'), 'Downloaded.')}><Icon name="download" size={16} />{busy ? 'Preparing…' : 'Download everything'}</button> }

export function CloseSection() {
  const { data } = useData<Closure>('/workspace/closure')
  const [open, setOpen] = useState(false)
  return <>
    <Section title="Download everything" white><div className="set-row act"><span><b>One zip with the whole workspace</b><small>People, projects, tasks, comments, hours and time off as spreadsheets, and the messages and files of the chats you are in. Private chats between others are not included.</small></span><DownloadAll ghost /></div></Section>
    <Section title="Close this workspace" white>
      <p className="s-flat">Everyone is locked out at once and your plan stops renewing. For 30 days an owner can still download everything or open it again. After that all of it is deleted for good.</p>
      <div><button className="btn ghost remove" disabled={!data} onClick={() => setOpen(true)}>Close the workspace</button></div>
    </Section>
    {open && data?.counts && <CloseModal counts={data.counts} onClose={() => setOpen(false)} />}
  </>
}

function CloseModal({ counts, onClose }: { counts: NonNullable<Closure['counts']>; onClose: () => void }) {
  const { me } = useAuth()
  const { run, busy } = useAction()
  const [name, setName] = useState(''), [code, setCode] = useState(''), [sent, setSent] = useState(false)
  const right = name.trim().toLowerCase() === me?.workspaceName.trim().toLowerCase()
  return <Modal title={`Close ${me?.workspaceName}?`} guard onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Keep it open</button>
    <button className="btn danger" disabled={busy || !right || code.length !== 6} onClick={() => run(async () => { await post('/workspace/close', { name, code }); location.assign('/') })}>Close the workspace</button></>}>
    <div><h3 className="ac-h">Deleted 30 days from now</h3><ul className="ac-list">{inside(counts).map(x => <li key={x}>{x}</li>)}</ul></div>
    <p className="small muted s-flat">Tell your team first: they can't get in any more. Amounts and dates of payments stay in our books. Encrypted backups are gone 30 days after the deletion.</p>
    <Field label={`Type “${me?.workspaceName}” to confirm`}>{id => <input id={id} className="input" value={name} onChange={e => setName(e.target.value)} autoComplete="off" />}</Field>
    <Confirm what="close" sent={sent} onSent={() => setSent(true)} code={code} setCode={setCode} />
  </Modal>
}

/** Shown instead of the app while a workspace is closed. Null when it was paused by support instead. */
export function ClosedNotice({ children }: { children: ReactNode }) {
  const { me } = useAuth()
  const { data } = useData<Closure>('/workspace/closure')
  const { run, busy } = useAction()
  if (!data?.closed) return <>{children}</>
  return <><h1>{me?.workspaceName} is closed</h1>
    <p>{data.owner ? `Everything in it is deleted on ${fmtMoment(data.deleteAfter)}. Until then you can download it or open it again.` : `Its owner closed it. Everything in it is deleted on ${fmtMoment(data.deleteAfter)}. ${askWho(me, 'if you still need something')}`}</p>
    {data.owner && data.counts && <p className="small muted">{inside(data.counts).join(', ')}</p>}
    {data.owner && <div className="notice-acts"><DownloadAll /><button className="btn ghost" disabled={busy} onClick={() => run(async () => { await post('/workspace/reopen'); location.assign('/') })}>Open it again</button></div>}</>
}
