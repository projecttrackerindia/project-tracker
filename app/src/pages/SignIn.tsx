import { useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { ApiError, post } from '../api'
import { afterSignIn, useAuth } from '../lib'
import type { Session } from '../types'
import { Field, Icon } from '../ui'

type Mode = 'signin' | 'signup'

export default function SignIn({ initial = 'signin' }: { initial?: Mode }) {
  const [params] = useSearchParams()
  const invited = params.has('email')
  const [mode, setMode] = useState<Mode>(initial)
  const [step, setStep] = useState<'details' | 'code'>('details')
  const [email, setEmail] = useState(params.get('email') ?? '')
  const [name, setName] = useState('')
  const [team, setTeam] = useState('')
  const [terms, setTerms] = useState(false)
  const [code, setCode] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const { signedIn } = useAuth()

  const sendCode = async (e?: React.FormEvent) => {
    e?.preventDefault(); setError('')
    if (mode === 'signup' && (!name.trim() || !team.trim())) return setError('Add your name and your team or company name.')
    if (mode === 'signup' && !terms) return setError('Please accept the Terms and Privacy policy to continue.')
    setBusy(true)
    try { await post('/auth/start', { email }); setStep('code'); setCode('') }
    catch (err) { setError(err instanceof ApiError ? err.message : 'Network problem. Check your connection.') }
    finally { setBusy(false) }
  }

  const verify = async (e: React.FormEvent) => {
    e.preventDefault(); setError(''); setBusy(true)
    try {
      const s = await post<Session>('/auth/verify', {
        email, code, acceptTerms: mode === 'signup' ? terms : false,
        name: mode === 'signup' || invited ? name || undefined : undefined, workspaceName: mode === 'signup' ? team : undefined,
      })
      const next = params.get('next')
      afterSignIn.path = mode === 'signup' ? '/welcome' : next && next.startsWith('/') && !next.startsWith('//') ? next : '/'
      signedIn(s)
    } catch (err) {
      if (err instanceof ApiError && err.code === 'NO_ACCOUNT') {
        setMode('signup'); setStep('details'); setError("There's no account for this email yet. Add your name and team to create one.")
      } else setError(err instanceof ApiError ? err.message : 'Network problem. Check your connection.')
    } finally { setBusy(false) }
  }

  return (
    <div style={{ minHeight: '100vh', display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(340px, 1fr))' }}>
      <section className="hdr" style={{ borderRadius: '0 0 36px 36px', justifyContent: 'space-between', minHeight: 320 }}>
        <div className="brand"><span className="brand-mark"><Icon name="list" stroke={2.6} /></span><span className="brand-name">Project Tracker</span></div>
        <div className="hero-text" style={{ position: 'relative' }}>
          <h1 style={{ fontSize: 'clamp(34px, 5vw, 56px)', fontWeight: 800, letterSpacing: '-0.045em', lineHeight: 1.02 }}>
            Know who's doing what,<br />and who needs help.
          </h1>
          <p style={{ margin: 0, color: 'var(--muted-on-dark)', fontSize: 17 }}>Projects, hours and a weekly report, built for Indian teams.</p>
          <div className="chips" style={{ marginTop: 8 }}>
            {['Data stays in India', 'Messages encrypted when stored', 'No screen or keystroke tracking'].map(t =>
              <span key={t} className="pill" style={{ background: 'var(--ink-3)', color: '#e5e5e5', fontWeight: 500 }}><Icon name="shield" size={14} />{t}</span>)}
          </div>
        </div>
      </section>

      <main id="main" style={{ display: 'grid', placeItems: 'center', padding: '40px 20px' }}>
        <div style={{ width: 'min(440px, 100%)', display: 'flex', flexDirection: 'column', gap: 22 }}>
          <div className="chips" role="tablist">
            <button role="tab" aria-selected={mode === 'signin'} className={'chip' + (mode === 'signin' ? ' on' : '')} onClick={() => { setMode('signin'); setStep('details'); setError('') }}>Sign in</button>
            <button role="tab" aria-selected={mode === 'signup'} className={'chip' + (mode === 'signup' ? ' on' : '')} onClick={() => { setMode('signup'); setStep('details'); setError('') }}>Create account</button>
          </div>

          {step === 'details' ? (
            <form className="stack" style={{ gap: 16 }} onSubmit={sendCode}>
              <h2 style={{ fontSize: 34, fontWeight: 800 }}>{mode === 'signin' ? (invited ? 'Join your team' : 'Welcome back') : 'Start free'}</h2>
              <p className="muted" style={{ margin: 0 }}>No password to remember. We'll email you a 6-digit code.</p>
              {mode === 'signup' && <Field label="Your name">{id => <input id={id} className="input" value={name} onChange={e => setName(e.target.value)} autoComplete="name" required />}</Field>}
              <Field label="Work email">{id => <input id={id} className="input" type="email" value={email} onChange={e => setEmail(e.target.value)} autoComplete="email" required autoFocus />}</Field>
              {mode === 'signup' && <Field label="Team or company name" hint="You can change this later.">{id => <input id={id} className="input" value={team} onChange={e => setTeam(e.target.value)} autoComplete="organization" required />}</Field>}
              {mode === 'signup' && (
                <label style={{ display: 'flex', gap: 10, alignItems: 'flex-start', fontSize: 14 }}>
                  <input type="checkbox" checked={terms} onChange={e => setTerms(e.target.checked)} style={{ marginTop: 3, width: 18, height: 18 }} />
                  <span>I agree to the <Link to="/legal/terms" target="_blank">Terms</Link> and <Link to="/legal/privacy" target="_blank">Privacy policy</Link>. My team's data is stored in India and is never sold.</span>
                </label>
              )}
              {error && <p className="err" role="alert" style={{ margin: 0, color: '#b3261e' }}>{error}</p>}
              <button className="btn" disabled={busy}>{busy ? 'Sending…' : 'Email me a code'}</button>
            </form>
          ) : (
            <form className="stack" style={{ gap: 16 }} onSubmit={verify}>
              <h2 style={{ fontSize: 34, fontWeight: 800 }}>Check your email</h2>
              <p className="muted" style={{ margin: 0 }}>We sent a code to <strong style={{ color: 'var(--ink)' }}>{email}</strong>. It works for 10 minutes.</p>
              <Field label="6-digit code">{id =>
                <input id={id} className="input code-input" inputMode="numeric" autoComplete="one-time-code" maxLength={6} pattern="\d{6}"
                  value={code} onChange={e => setCode(e.target.value.replace(/\D/g, ''))} autoFocus required />}</Field>
              {invited && mode === 'signin' && <Field label="Your name" hint="How your team will see you.">{id => <input id={id} className="input" value={name} onChange={e => setName(e.target.value)} autoComplete="name" />}</Field>}
              {error && <p role="alert" style={{ margin: 0, color: '#b3261e' }}>{error}</p>}
              <button className="btn" disabled={busy || code.length !== 6}>{busy ? 'Checking…' : mode === 'signup' ? 'Create my workspace' : 'Sign in'}</button>
              <div className="spread small">
                <button type="button" className="link-btn" onClick={() => setStep('details')}>Use a different email</button>
                <button type="button" className="link-btn" onClick={() => sendCode()} disabled={busy}>Send a new code</button>
              </div>
            </form>
          )}
          <p className="small muted" style={{ margin: 0 }}>Single sign-on with Google or your company account is coming soon.</p>
        </div>
      </main>
    </div>
  )
}
