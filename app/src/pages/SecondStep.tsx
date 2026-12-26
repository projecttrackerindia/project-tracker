import qrcode from 'qrcode-generator'
import { useMemo, useState } from 'react'
import { post } from '../api'
import { Checkbox } from '../controls'
import { fmtMoment, useAction, useAuth, useData, useToast } from '../lib'
import { Field, Icon, Loading, Logo, Modal, Pill, Section } from '../ui'
import { CodeField } from './Account'

/* The second step: a code from an authenticator app after the code from the email. Then someone who can read your mail still can't get in. */

interface State { on: boolean; since: string | null; codesLeft: number; askedBy: string[] }

/** Drawn here, in the page. The secret never goes to a picture service. */
function Qr({ text }: { text: string }) {
  const { n, path } = useMemo(() => {
    const q = qrcode(0, 'M'); q.addData(text); q.make()
    const n = q.getModuleCount(); let path = ''
    for (let y = 0; y < n; y++) for (let x = 0; x < n; x++) if (q.isDark(y, x)) path += `M${x} ${y}h1v1h-1z`
    return { n, path }
  }, [text])
  return <svg className="qr" viewBox={`-3 -3 ${n + 6} ${n + 6}`} role="img" aria-label="Square code for your authenticator app" shapeRendering="crispEdges"><rect x="-3" y="-3" width={n + 6} height={n + 6} fill="#fff" /><path d={path} fill="#111" /></svg>
}

/** Shown once, right after they are made. */
export function Codes({ codes, saved, setSaved, text: why }: { codes: string[]; saved?: boolean; setSaved?: (v: boolean) => void; /** Instead of the usual explanation. */ text?: string }) {
  const toast = useToast()
  const text = `Project Tracker recovery codes\nEach works once, if you don't have your ${why ? 'passkey' : 'phone'}.\n\n${codes.join('\n')}\n`
  const keep = () => { const a = document.createElement('a'); a.href = URL.createObjectURL(new Blob([text], { type: 'text/plain' })); a.download = 'project-tracker-recovery-codes.txt'; a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 1000) }
  return <>
    <p className="s-flat">{why ?? <>If you lose your phone, one of these lets you in. Each works once. Keep them away from your phone, for example on paper. We can't show them again.</>}</p>
    <ul className="rec-codes" aria-label="Recovery codes">{codes.map(c => <li key={c}>{c}</li>)}</ul>
    <div className="notice-acts"><button type="button" className="btn small ghost" onClick={keep}><Icon name="download" size={15} />Save as a file</button>
      <button type="button" className="btn small ghost" onClick={() => navigator.clipboard.writeText(text).then(() => toast('Copied.'), () => toast("Your browser didn't allow copying.", true))}>Copy</button></div>
    {setSaved && <Checkbox checked={!!saved} onChange={setSaved}>I have kept these codes somewhere safe.</Checkbox>}
  </>
}

/** Email code, then the app, then the recovery codes. */
export function SetUp({ onClose, onDone }: { onClose: () => void; onDone: () => void }) {
  const { me } = useAuth()
  const { run, busy } = useAction()
  const [step, setStep] = useState<'start' | 'email' | 'app' | 'codes'>('start')
  const [code, setCode] = useState(''), [made, setMade] = useState({ key: '', uri: '' }), [codes, setCodes] = useState<string[]>([]), [saved, setSaved] = useState(false)
  const go = {
    start: () => run(async () => { await post('/me/second-step/email-code'); setStep('email') }),
    email: () => run(async () => { setMade(await post<{ key: string; uri: string }>('/me/second-step/start', { code })); setCode(''); setStep('app') }),
    app: () => run(async () => { const r = await post<{ codes: string[] }>('/me/second-step/confirm', { code }); setCodes(r.codes); setStep('codes') }),
    codes: async () => { onDone() },
  }
  const label = { start: 'Email me a code', email: 'Next', app: 'Turn it on', codes: 'Done' }[step]
  return <Modal title={step === 'codes' ? 'Your recovery codes' : 'Set up your second step'} size="small" guard={step !== 'start'} onClose={step === 'codes' ? onDone : onClose} footer={<>
    {step !== 'codes' && <button className="btn ghost" onClick={onClose}>Cancel</button>}
    <button className="btn" form="second-form" disabled={busy || (step === 'email' || step === 'app') && code.length !== 6 || step === 'codes' && !saved}>{label}</button></>}>
    <form id="second-form" className="stack s-roomy" onSubmit={e => { e.preventDefault(); go[step]() }}>
      {step === 'start' && <>
        <p className="s-flat">After the code from your email, you will also type a code from an app on your phone. Someone who can read your email still can't get in.</p>
        <p className="s-flat">You need an authenticator app, such as Google Authenticator or Microsoft Authenticator. Both are free. First we send a code to <strong>{me?.email}</strong>, to be sure it is you.</p></>}
      {step === 'email' && <CodeField label="Code from your email" hint="It works for 10 minutes." value={code} onChange={setCode} />}
      {step === 'app' && <>
        <p className="s-flat">Open your authenticator app, add an account, and point the camera at this square.</p>
        <Qr text={made.uri} />
        <p className="small muted s-flat">On this phone, or no camera? <a href={made.uri}>Open it in the app</a>, or type this key: <code className="s-key">{made.key.match(/.{1,4}/g)?.join(' ')}</code></p>
        <CodeField label="Code from the app" hint="Your other devices are signed out when you turn it on." value={code} onChange={setCode} /></>}
      {step === 'codes' && <Codes codes={codes} saved={saved} setSaved={setSaved} />}
    </form></Modal>
}

/** Turning it off, or new recovery codes. Both ask for the app first. */
function Prove({ what, onClose, onDone }: { what: 'off' | 'codes'; onClose: () => void; onDone: () => void }) {
  const { run, busy } = useAction()
  const [code, setCode] = useState(''), [codes, setCodes] = useState<string[] | null>(null), [saved, setSaved] = useState(false)
  const go = () => codes ? onDone() : run(async () => {
    if (what === 'off') { await post('/me/second-step/off', { code }); onDone() } else setCodes((await post<{ codes: string[] }>('/me/second-step/codes', { code })).codes)
  }, what === 'off' ? 'Your second step is off.' : undefined)
  return <Modal title={codes ? 'Your new recovery codes' : what === 'off' ? 'Turn off the second step?' : 'Make new recovery codes?'} size="small" guard={!!codes} onClose={codes ? onDone : onClose} footer={<>
    {!codes && <button className="btn ghost" onClick={onClose}>Cancel</button>}<button className="btn" form="prove-form" disabled={busy || (codes ? !saved : code.trim().length < 6)}>{codes ? 'Done' : what === 'off' ? 'Turn it off' : 'Make new codes'}</button></>}>
    <form id="prove-form" className="stack s-roomy" onSubmit={e => { e.preventDefault(); go() }}>
      {codes ? <Codes codes={codes} saved={saved} setSaved={setSaved} /> : <>
        <p className="s-flat">{what === 'off' ? 'Then the code from your email is enough to sign in again.' : 'The old ones stop working.'}</p>
        <Field label="Code from your app" hint="Or one of your recovery codes.">{id => <input id={id} className="input" value={code} onChange={e => setCode(e.target.value)} autoComplete="one-time-code" autoCapitalize="characters" spellCheck={false} maxLength={24} autoFocus />}</Field></>}
    </form></Modal>
}

export function SecondStepSection() {
  const { data, reload } = useData<State>('/me/second-step')
  const { reloadMe } = useAuth()
  const [open, setOpen] = useState<'set' | 'off' | 'codes' | null>(null)
  const done = () => { setOpen(null); reload(); reloadMe().catch(() => {}) }
  if (!data) return <Section title="Second step" white><Loading rows={1} /></Section>
  return <Section title="Second step" white><div className="set-rows">
    <div className="set-row act"><span><b>Authenticator app {data.on && <Pill tone="mint">On</Pill>}</b><small>{data.on ? `Since ${fmtMoment(data.since)}. Signing in asks for a code from your app.` : 'After the code from your email, also a code from your phone. Then your mailbox alone opens nothing.'}</small>
      {data.askedBy.length > 0 && <small>{data.askedBy.join(' and ')} {data.askedBy.length === 1 ? 'asks' : 'ask'} for it.</small>}</span>
      {!data.on ? <button className="btn small" onClick={() => setOpen('set')}>Set it up</button> : !data.askedBy.length && <button className="btn small ghost remove" onClick={() => setOpen('off')}>Turn off</button>}</div>
    {data.on && <div className="set-row act"><span><b>Recovery codes</b><small>{data.codesLeft === 0 ? 'None are left. Make new ones now.' : `${data.codesLeft} of 10 left, for when you don't have your phone.`}</small></span><button className="btn small ghost" onClick={() => setOpen('codes')}>Make new ones</button></div>}</div>
    {open === 'set' ? <SetUp onClose={() => setOpen(null)} onDone={done} /> : open && <Prove what={open} onClose={() => setOpen(null)} onDone={done} />}
  </Section>
}

/** Instead of the app, once the days a workspace gave for it are over. */
export function SecondStepNeeded() {
  const { me, workspaces, reloadMe, switchTo, signOut } = useAuth()
  const [open, setOpen] = useState(false)
  const others = workspaces.filter(w => w.id !== me?.workspaceId)
  return <main id="main" className="s-notice"><div>
    <Logo size={48} />
    <h1>{me?.workspaceName} asks for a second step</h1>
    <p>From now on, signing in there needs a code from an app on your phone, after the one from your email. It takes about two minutes.</p>
    <div className="notice-acts"><button className="btn" onClick={() => setOpen(true)}>Set it up</button><button className="btn ghost" onClick={() => signOut()}>Sign out</button></div>
    {others.length > 0 && <div className="notice-others"><h2>Your other workspaces</h2>{others.map(w => <button key={w.id} type="button" onClick={() => switchTo(w.id)}><span className="s-cut">{w.name}</span><Icon name="right" size={16} /></button>)}</div>}
    {open && <SetUp onClose={() => setOpen(false)} onDone={() => { setOpen(false); reloadMe() }} />}
  </div></main>
}
