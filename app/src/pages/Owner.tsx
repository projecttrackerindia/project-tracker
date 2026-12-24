import { useCallback, useEffect, useLayoutEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { Link, NavLink, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { ApiError, del, get, onStepUp, post } from '../api'
import { Select, useConfirm } from '../controls'
import { ago, fmtMoment, forgetPages, prefetch, useAction, useData } from '../lib'
import { usePhone } from '../settings-ui'
import { Empty, ErrorState, Field, Icon, Loading, Logo, Pill, Section } from '../ui'
import { ADMIN_TABS, adminPage } from './Admin'
import { Codes } from './SecondStep'

/* The console of the people who run Project Tracker. It shares nothing with a workspace: its own sign-in, its own frame, no team menus. */

interface State { state: 'passkey' | 'key' | 'add' | 'in'; email: string; mayAdd: boolean; endsAt: string }

/* ---------------- Passkeys: fingerprint, face or the PIN of this device ---------------- */
type Ask = { challenge: string }
const PK = () => window.PublicKeyCredential as unknown as { parseCreationOptionsFromJSON: (o: Ask) => PublicKeyCredentialCreationOptions; parseRequestOptionsFromJSON: (o: Ask) => PublicKeyCredentialRequestOptions } | undefined
const works = () => typeof PK()?.parseRequestOptionsFromJSON === 'function'
const plain = (c: Credential | null) => { if (!c) throw new ApiError(0, 'Nothing was chosen. Please try again.'); return (c as unknown as { toJSON: () => unknown }).toJSON() }
/** The browser says "NotAllowed" for a closed window, a wrong finger and too long a wait alike. */
const calm = (e: unknown) => e instanceof ApiError ? e : (e as Error)?.name === 'InvalidStateError' ? new ApiError(0, 'This device has a passkey here already.') : new ApiError(0, 'That was cancelled or took too long. Please try again.')
async function usePasskey() {
  try {
    const asked = await post<Ask>('/platform/session/ask')
    await post('/platform/session/use', { answer: plain(await navigator.credentials.get({ publicKey: PK()!.parseRequestOptionsFromJSON(asked) })) })
  } catch (e) { throw calm(e) }
}
async function addPasskey(): Promise<string[]> {
  try {
    const asked = await post<Ask>('/platform/session/passkeys/ask')
    return (await post<{ recoveryCodes: string[] }>('/platform/session/passkeys', { answer: plain(await navigator.credentials.create({ publicKey: PK()!.parseCreationOptionsFromJSON(asked) })) })).recoveryCodes
  } catch (e) { throw calm(e) }
}

const WHY = 'Each code opens this console once if you lose your passkey. Print them or keep them somewhere safe, away from this device. They are shown only now.'

/* ---------------- Getting in ---------------- */
function Card({ title, text, children }: { title: string; text?: ReactNode; children: ReactNode }) {
  return <main id="main" className="own-gate"><div className="own-card">
    <span className="own-brand"><Logo size={34} /><b>Project Tracker</b><Pill tone="yellow">Owner</Pill></span>
    <div><h1>{title}</h1>{text && <p className="muted">{text}</p>}</div>{children}</div></main>
}

function Gate({ s, again }: { s: State; again: () => void }) {
  const [step, setStep] = useState<'' | 'recover' | 'key'>(s.state === 'key' ? 'key' : '')
  const [text, setText] = useState(''), [error, setError] = useState(''), [busy, setBusy] = useState(false), [codes, setCodes] = useState<string[] | null>(null)
  const go = async (fn: () => Promise<unknown>) => { setBusy(true); setError(''); try { await fn() } catch (e) { setError(e instanceof ApiError ? e.message : 'Network problem. Check your connection.') } finally { setBusy(false) } }
  const leave = <button type="button" className="link-btn" onClick={() => go(async () => { await post('/platform/session/sign-out'); location.assign('/owner') })}>Use another email</button>
  const wrong = error && <p className="auth-error" role="alert"><Icon name="alert" size={17} />{error}</p>
  useEffect(() => { document.title = 'Owner sign-in · Project Tracker' }, [])

  if (codes) return <Card title="Save your recovery codes" ><Codes codes={codes} text={WHY} /><button className="btn" onClick={again}>I have saved them</button></Card>
  if (!works()) return <Card title="This browser is too old" text="Please open this page in an up-to-date Chrome, Edge, Safari or Firefox.">{leave}</Card>
  if (s.mayAdd) return <Card title="Add your passkey" text="It is your fingerprint, your face or the PIN of this device. It never leaves the device, and nobody can read it out to a stranger.">{wrong}
    <button className="btn" disabled={busy} autoFocus onClick={() => go(async () => { const c = await addPasskey(); if (c.length) setCodes(c); else again() })}><Icon name="lock" size={16} />{busy ? 'Waiting for your device…' : 'Add a passkey'}</button>{leave}</Card>
  if (step === 'key') return <Card title={s.state === 'key' ? 'Set up the owner sign-in' : 'Use a key from the server'} text="Your email alone doesn't open this console. For the first passkey, make a one-time key on the server. It works for 15 minutes.">
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); go(async () => { await post('/platform/session/setup', { code: text }); again() }) }}>{wrong}
      <Field label="In Google Cloud Shell, run">{() => <code className="own-cmd">cd ~/pt2 && ./deploy/side-by-side/owner-key.sh</code>}</Field>
      <Field label="The key it prints">{i => <input id={i} className="input" value={text} onChange={e => setText(e.target.value)} autoComplete="off" autoCapitalize="characters" spellCheck={false} required autoFocus placeholder="XXXX-XXXX-XXXX-XXXX-XXXX" />}</Field>
      <button className="btn" disabled={busy || !text.trim()}>{busy ? 'Checking…' : 'Go on'}</button></form>
    {s.state === 'passkey' ? <button className="link-btn" onClick={() => { setStep(''); setError(''); setText('') }}>Back</button> : leave}</Card>
  if (step === 'recover') return <Card title="Use a recovery code" text="One of the ten codes you saved. It works once.">
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); go(async () => { await post('/platform/session/recover', { code: text }); again() }) }}>{wrong}
      <Field label="Recovery code">{i => <input id={i} className="input" value={text} onChange={e => setText(e.target.value)} autoComplete="off" autoCapitalize="characters" spellCheck={false} required autoFocus placeholder="XXXX-XXXX-XXXX-XXXX" />}</Field>
      <button className="btn" disabled={busy || !text.trim()}>{busy ? 'Checking…' : 'Open the console'}</button></form>
    <span className="own-links"><button className="link-btn" onClick={() => { setStep(''); setError(''); setText('') }}>Back</button><button className="link-btn" onClick={() => { setStep('key'); setError(''); setText('') }}>I have no codes either</button></span></Card>
  return <Card title="Confirm it's you" text={<>The code for <strong>{s.email}</strong> was right. Now use your passkey: fingerprint, face or the PIN of this device.</>}>{wrong}
    <button className="btn" disabled={busy} autoFocus onClick={() => go(async () => { await usePasskey(); again() })}><Icon name="lock" size={16} />{busy ? 'Waiting for your device…' : 'Use my passkey'}</button>
    <span className="own-links"><button className="link-btn" onClick={() => { setStep('recover'); setError('') }}>I don't have my passkey</button>{leave}</span></Card>
}

/* ---------------- The console ---------------- */
interface SecurityData {
  email: string; admins: string[]; recoveryCodesLeft: number; passkeys: { id: string; name: string; createdAt: string; lastUsedAt: string | null }[]
  sessions: { id: string; device: string; createdAt: string; lastUsedAt: string; current: boolean }[]
}
function Security() {
  const { data: d, error, reload } = useData<SecurityData>('/platform/security')
  const { run, busy } = useAction(), confirm = useConfirm()
  const [codes, setCodes] = useState<string[] | null>(null)
  if (error) return <ErrorState error={error} retry={reload} />
  if (!d) return <Loading rows={3} />
  const renew = async () => { if (await confirm({ title: 'Make new recovery codes?', body: 'The old ones stop working at once.', confirm: 'Make new codes' })) run(async () => { setCodes((await post<{ recoveryCodes: string[] }>('/platform/security/recovery-codes')).recoveryCodes); reload() }) }
  const drop = async (k: { id: string; name: string }) => { if (await confirm({ title: `Remove the passkey "${k.name}"?`, body: 'It can no longer open this console.', confirm: 'Remove', danger: true })) run(async () => { await del(`/platform/security/passkeys/${k.id}`); reload() }, 'Removed.') }
  return <>
    <Section title="Who can open this console" white><ul className="s-log">{d.admins.map(a => <li key={a}><span><b>{a}</b><small className="muted">Set on the server. It can't be changed from here, and no role inside a workspace opens this console.</small></span><Pill tone="mint">Owner</Pill></li>)}</ul>
      {d.admins.length > 1 && <p className="auth-error"><Icon name="alert" size={17} />More than one address has access. If that isn't wanted, set ADMINS and release again.</p>}</Section>
    <Section title="Passkeys" white action={<button className="btn small ghost" disabled={busy} onClick={() => run(async () => { const c = await addPasskey(); if (c.length) setCodes(c); reload() }, 'Passkey added.')}><Icon name="plus" size={14} />Add</button>}>
      <ul className="s-log">{d.passkeys.map(k => <li key={k.id}><span><b>{k.name}</b><small className="muted">Added {fmtMoment(k.createdAt)}{k.lastUsedAt && ` · used ${ago(k.lastUsedAt)}`}</small></span>
        {d.passkeys.length > 1 && <button className="btn small ghost" disabled={busy} onClick={() => drop(k)}>Remove</button>}</li>)}</ul>
      {d.passkeys.length === 1 && <p className="small muted s-flat">Add a second one, on your phone or another computer, so that losing this device doesn't lock you out.</p>}</Section>
    <Section title="Recovery codes" white action={<button className="btn small ghost" disabled={busy} onClick={renew}>Make new codes</button>}>
      {codes ? <Codes codes={codes} text={WHY} /> : <p className="s-flat">{d.recoveryCodesLeft} of 10 left.{d.recoveryCodesLeft < 4 && ' Make new ones soon.'}</p>}</Section>
    <Section title="Signed in now" white action={d.sessions.length > 1 && <button className="btn small ghost" disabled={busy} onClick={() => run(async () => { await post('/platform/security/end-others'); reload() }, 'The other devices are signed out.')}>Sign out the others</button>}>
      <ul className="s-log">{d.sessions.map(x => <li key={x.id}><span><b>{x.device}</b><small className="muted">Since {fmtMoment(x.createdAt)}</small></span>{x.current ? <Pill tone="mint">This one</Pill> : <span className="muted">{ago(x.lastUsedAt)}</span>}</li>)}</ul>
      <p className="small muted s-flat">A sign-in ends after 30 minutes without use, and after 12 hours at the latest. Changing something asks for your passkey again after 10 minutes.</p></Section>
  </>
}

const TABS = [...ADMIN_TABS, ['security', 'Security', 'shield']] as [string, string, string][]
function Console({ s }: { s: State }) {
  const { tab = '', id } = useParams(), nav = useNavigate(), small = usePhone()
  const at = id ? 'workspaces' : tab, title = TABS.find(t => t[0] === at)?.[1] ?? 'Not found'
  const out = async () => { try { await post('/platform/session/sign-out') } finally { forgetPages(); location.assign('/owner') } }
  useEffect(() => { prefetch(['/platform/overview', '/platform/workspaces?q=&plan=&page=0', '/platform/users?q=', '/platform/payments', '/platform/privacy-requests', '/platform/settings', '/platform/meet', '/platform/audit', '/platform/security']) }, [])
  useEffect(() => { document.title = `${title} · Owner console` }, [title])
  useLayoutEffect(() => { window.scrollTo(0, 0) }, [at, id]) // the menu stays where it is, so a section starts at its top
  return <div className="own">
    <a href="#main" className="skip">Skip to content</a>
    <aside className="own-side">
      <Link to="/admin" className="own-brand" aria-label="Owner console"><Logo size={32} /><b>Project Tracker</b><Pill tone="yellow">Owner</Pill></Link>
      {small ? <Select label="Section" value={at} onChange={k => nav(`/admin${k ? '/' + k : ''}`)} options={TABS.map(([value, label, icon]) => ({ value, label, icon: <Icon name={icon} size={18} /> }))} />
        : <nav aria-label="Owner console" className="set-group">{TABS.map(([k, l, icon]) => <NavLink key={k} to={`/admin${k ? '/' + k : ''}`} end={k === ''} className={({ isActive }) => (isActive ? 'on' : '')}><Icon name={icon} size={18} /><span className="set-name">{l}</span></NavLink>)}</nav>}
      <div className="own-me"><span title={s.email}>{s.email}</span><button className="btn small ghost" onClick={out}><Icon name="signout" size={15} />Sign out</button></div>
    </aside>
    <main id="main" className="own-main">
      <header>{id && <Link to="/admin/workspaces" className="own-back"><Icon name="back" size={15} />All workspaces</Link>}<h1>{id ? 'Workspace' : title}</h1>
        {at === '' && <p className="muted">Accounts, plans and health. What customers write is never shown here.</p>}</header>
      <div className="set-body">{at === 'security' ? <Security /> : adminPage(at, id) ?? <Empty title="There's no such section" action={<Link to="/admin" className="btn">Overview</Link>}>The link may be old.</Empty>}</div>
    </main>
  </div>
}

export default function Owner({ meet }: { meet?: boolean }) {
  const [s, setS] = useState<State | null>(null), [error, setError] = useState<ApiError | null>(null)
  const load = useCallback(() => { setError(null); get<State>('/platform/session').then(setS).catch(e => {
    if (e instanceof ApiError && (e.status === 404 || e.status === 401)) location.replace('/owner'); else setError(e instanceof ApiError ? e : new ApiError(0, 'Network problem. Check your connection.')) }) }, [])
  useEffect(load, [load])
  useEffect(() => { const over = () => { forgetPages(); location.replace('/owner') }; addEventListener('pt:owner-out', over); const off = onStepUp(usePasskey); return () => { removeEventListener('pt:owner-out', over); off() } }, [])
  if (error) return <div className="own-gate"><ErrorState error={error} retry={load} /></div>
  if (!s) return <div className="own-gate"><Loading rows={1} /></div>
  if (s.state !== 'in') return <Gate key={s.state + s.mayAdd} s={s} again={load} />
  return meet ? <MeetBack /> : <Console s={s} />
}

/** Back from Google, after connecting the account that hosts everybody's calls. */
function MeetBack() {
  const [params] = useSearchParams(), nav = useNavigate(), { run } = useAction(), once = useRef(false)
  useEffect(() => {
    if (once.current) return
    once.current = true
    const code = params.get('code'), state = params.get('state')
    if (!code || !state) { nav('/admin/controls', { replace: true }); return }
    run(() => post('/platform/meet/connect', { code, state }), 'Google connected. One press starts a call now.').finally(() => nav('/admin/controls', { replace: true }))
  }, [params, nav, run])
  return <div className="own-gate"><Loading rows={1} /></div>
}
