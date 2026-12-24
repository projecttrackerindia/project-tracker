import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import { DailyArt } from '../daily'
import { ApiError, post } from '../api'
import { afterSignIn, useAuth } from '../lib'
import type { Session } from '../types'
import { Field, Icon, Logo } from '../ui'

type Mode = 'signin' | 'signup'
interface Carried { email?: string; error?: string }
const WAIT = 30 // seconds before another code can be asked for

/** Six boxes to look at, one input underneath: typing, pasting and filling in the code from an email all work as in any text box. */
function CodeInput({ id, value, onChange, bad }: { id: string; value: string; onChange: (v: string) => void; bad: boolean }) {
  const input = useRef<HTMLInputElement>(null)
  const [on, setOn] = useState(false)
  const toEnd = () => { const n = input.current?.value.length ?? 0; input.current?.setSelectionRange(n, n) }
  return <div className={'code-boxes' + (on ? ' on' : '') + (bad ? ' bad' : '')}>
    {/* No maxLength: it would cut a pasted "123 456" before the space is taken out. */}
    <input ref={input} id={id} inputMode="numeric" autoComplete="one-time-code" value={value} aria-invalid={bad || undefined} autoFocus required
      onChange={e => onChange(e.target.value.replace(/\D/g, '').slice(0, 6))} onFocus={() => { setOn(true); toEnd() }} onBlur={() => setOn(false)} onClick={toEnd} />
    {Array.from({ length: 6 }, (_, i) => <span key={i} aria-hidden="true" className={i === Math.min(value.length, 5) ? 'next' : ''}>{value[i] ?? ''}</span>)}
  </div>
}

export default function SignIn({ initial = 'signin' }: { initial?: Mode }) {
  const [params] = useSearchParams()
  const loc = useLocation(), nav = useNavigate()
  const carried = (loc.state ?? {}) as Carried
  const mode = initial
  const invited = params.has('email') && mode === 'signin'
  const [step, setStep] = useState<'details' | 'code'>('details')
  const [email, setEmail] = useState(carried.email ?? params.get('email') ?? '')
  const [name, setName] = useState('')
  const [team, setTeam] = useState('')
  const [terms, setTerms] = useState(false)
  const [code, setCode] = useState('')
  const [error, setError] = useState(carried.error ?? '')
  const [busy, setBusy] = useState(false)
  const [wait, setWait] = useState(0)
  const [sentAgain, setSentAgain] = useState(false)
  const { signedIn } = useAuth()
  useEffect(() => { document.title = `${mode === 'signup' ? 'Create account' : 'Sign in'} · Project Tracker` }, [mode])
  useEffect(() => { if (wait <= 0) return; const t = setTimeout(() => setWait(w => w - 1), 1000); return () => clearTimeout(t) }, [wait])

  const say = (e: unknown) => setError(e instanceof ApiError ? e.message : 'Network problem. Check your connection.')
  const sendCode = async (e?: FormEvent) => {
    e?.preventDefault(); setError(''); setSentAgain(false)
    if (mode === 'signup' && (!name.trim() || !team.trim())) return setError('Add your name and your team or company name.')
    if (mode === 'signup' && !terms) return setError('Please accept the Terms and Privacy policy to continue.')
    setBusy(true)
    try { await post('/auth/start', { email: email.trim() }); setStep('code'); setCode(''); setWait(WAIT); setSentAgain(!e) }
    catch (err) { say(err) }
    finally { setBusy(false) }
  }

  const verify = async (e: FormEvent) => {
    e.preventDefault(); setError(''); setSentAgain(false); setBusy(true)
    try {
      const s = await post<Session>('/auth/verify', {
        email: email.trim(), code, acceptTerms: mode === 'signup' ? terms : false,
        name: mode === 'signup' || invited ? name || undefined : undefined, workspaceName: mode === 'signup' ? team : undefined,
      })
      const next = params.get('next')
      const deep = next && next.startsWith('/') && !/^\/[/\\]/.test(next) ? next : null
      // A new workspace or a team just joined gets its welcome. Someone who already had an account and used the sign-up page doesn't.
      afterSignIn.path = s.welcome === 'created' ? '/welcome' : deep ?? (s.welcome === 'joined' ? '/welcome' : '/')
      signedIn(s)
    } catch (err) {
      if (err instanceof ApiError && err.code === 'NO_ACCOUNT') {
        const text = "There's no account for this email yet. Add your name and team to create one."
        setStep('details'); setError(text); nav('/sign-up', { state: { email, error: text } satisfies Carried })
      } else if (err instanceof ApiError && (err.fields.name || err.fields.workspaceName)) { say(err); if (mode === 'signup') setStep('details') } // the code wasn't used
      else { say(err); setCode('') }
    } finally { setBusy(false) }
  }

  const other = mode === 'signin' ? { text: 'New to Project Tracker?', to: '/sign-up', label: 'Create account' } : { text: 'Already have an account?', to: '/sign-in', label: 'Sign in' }
  return (
    <div className="auth">
      <section className="auth-side"><DailyArt />
        <Link to="/sign-in" className="brand" aria-label="Project Tracker"><Logo size={38} /><span className="brand-name">Project Tracker</span></Link>
        <div className="auth-demo" aria-hidden="true">
          <div className="lavender"><small>This week</small><b>32.5h</b><span className="auth-bars">{[62, 88, 74, 95, 48].map((h, i) => <i key={i} style={{ height: `${h}%` }} />)}</span></div>
          <div className="mint"><small>Done</small><b>14</b><span>tasks, 3 more than last week</span></div>
          <div className="yellow"><small>Due soon</small><b>5</b><span>next on Friday</span></div>
        </div>
        <div className="auth-pitch"><h1>Know who's doing what, and who needs help.</h1>
          <p>Projects, hours and a weekly report, built for Indian teams.</p>
          <ul><li><Icon name="check" size={16} />Data stored in India</li><li><Icon name="check" size={16} />Messages encrypted when stored</li><li><Icon name="check" size={16} />No screen or keystroke tracking</li></ul></div>
      </section>

      <main id="main" className="auth-main">
        <div className="auth-box">
          {step === 'details' ? (
            <form onSubmit={sendCode}>
              <div><h2>{mode === 'signin' ? (invited ? 'Join your team' : 'Welcome back') : 'Start free'}</h2>
                <p className="muted">We'll email you a 6-digit code to {mode === 'signin' ? (invited ? 'join' : 'sign in') : 'create your account'}.</p></div>
              {error && <p className="auth-error" role="alert"><Icon name="alert" size={17} />{error}</p>}
              {mode === 'signup' && <Field label="Your name">{id => <input id={id} className="input" value={name} onChange={e => setName(e.target.value)} autoComplete="name" required autoFocus />}</Field>}
              <Field label="Work email">{id => <input id={id} className="input" type="email" value={email} onChange={e => setEmail(e.target.value)} autoComplete="email" required autoFocus={mode === 'signin'} placeholder="you@company.in" />}</Field>
              {mode === 'signup' && <Field label="Team or company name" hint="You can change this later.">{id => <input id={id} className="input" value={team} onChange={e => setTeam(e.target.value)} autoComplete="organization" required />}</Field>}
              {mode === 'signup' && <label className="check auth-terms"><input type="checkbox" checked={terms} onChange={e => setTerms(e.target.checked)} />
                <span>I agree to the <Link to="/legal/terms" target="_blank">Terms</Link> and <Link to="/legal/privacy" target="_blank">Privacy policy</Link>. My team's data is stored in India and is never sold.</span></label>}
              <button className="btn" disabled={busy}>{busy ? 'Sending…' : 'Email me a code'}</button>
            </form>
          ) : (
            <form onSubmit={verify}>
              <div><button type="button" className="auth-back" onClick={() => { setStep('details'); setError('') }}><Icon name="back" size={15} />Use a different email</button>
                <h2>Check your email</h2>
                <p className="muted">We sent a code to <strong>{email}</strong>{mode === 'signup' ? ' to create your account' : invited ? ' to join your team' : ''}. It works for 10 minutes.</p></div>
              <div className="code-field"><Field label="6-digit code">{id => <CodeInput id={id} value={code} onChange={v => { setCode(v); if (error) setError('') }} bad={!!error} />}</Field>
                {/* Always the same height, so an error or note never pushes the button down. */}
                <div className="code-note">{error ? <span className="err" role="alert">{error}</span> : <span className="muted" role={sentAgain ? 'status' : undefined}>{sentAgain ? 'A new code is on its way. Use the newest one.' : "Can't find it? Look in spam too."}</span>}</div></div>
              {invited && <Field label="Your name" hint="How your team will see you.">{id => <input id={id} className="input" value={name} onChange={e => setName(e.target.value)} autoComplete="name" />}</Field>}
              <button className="btn" disabled={busy || code.length !== 6}>{busy ? 'Checking…' : mode === 'signup' ? 'Create my workspace' : 'Sign in'}</button>
              <button type="button" className="auth-again" onClick={() => sendCode()} disabled={busy || wait > 0}>{wait > 0 ? <>Send a new code in <span>0:{String(wait).padStart(2, '0')}</span></> : 'Send a new code'}</button>
            </form>
          )}
          <p className="auth-other">{other.text} <Link to={other.to} onClick={() => { setStep('details'); setError('') }}>{other.label}</Link></p>
          <p className="small muted auth-foot">Single sign-on with Google or your company account is coming soon.</p>
        </div>
      </main>
    </div>
  )
}
