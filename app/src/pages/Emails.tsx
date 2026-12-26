import { useEffect, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { ApiError, get, post, put } from '../api'
import { useAuth, useData, useToast } from '../lib'
import { Icon, Loading, Logo, Section, SwitchRow } from '../ui'

interface Choices { tasks: boolean; comments: boolean; projects: boolean; digest: boolean; weekly: boolean; time: boolean }
const SWITCHES: [string, [keyof Choices, string, string][]][] = [
  ['When something happens', [
    ['tasks', 'Tasks given to me', 'Several in a few minutes come as one email.'],
    ['comments', 'Comments and mentions', "On your tasks, or with your name in them. Not sent if you've already read it here."],
    ['projects', 'Projects', "When you're added to a project, or someone you invited joins."],
    ['time', 'Time and leave', 'Approvals, answers to your requests and timesheet reminders.'],
  ]],
  ['Regular emails', [
    ['digest', 'Daily list', "On work mornings: what's late, due today and due next. No email when there's nothing."],
    ['weekly', 'Weekly report', "Your week, or your team's if you lead one. An admin picks the day."],
  ]],
]

/** Settings: which emails this person gets. Each switch saves at once. */
export function EmailSettings() {
  const { me } = useAuth()
  const toast = useToast()
  const { data, setData, error } = useData<Choices>('/me/emails')
  if (!data) return error ? <p className="err" role="alert">{error.message}</p> : <Loading rows={3} />
  const flip = async (key: keyof Choices, on: boolean) => {
    const next = { ...data, [key]: on }
    setData(next)
    try { await put('/me/emails', next) } catch (e) { setData(data); toast(e instanceof ApiError ? e.message : "That didn't save. Please try again.", true) }
  }
  return <>
    {SWITCHES.map(([title, list]) => <Section key={title} title={title} white><div className="set-rows">
      {list.map(([key, name, about]) => <SwitchRow key={key} title={name} desc={about} checked={data[key]} onChange={on => flip(key, on)} />)}</div></Section>)}
    <p className="small muted s-flat">Emails go to {me?.email}. Everything also shows under the bell in the app. Sign-in codes, invitations, payments and privacy requests are always sent.</p>
  </>
}

/** Opened from the foot of an email, signed in or not. Nothing changes until the button is pressed: mail scanners open links too. */
export function Unsubscribe() {
  const [params] = useSearchParams()
  const query = `t=${encodeURIComponent(params.get('t') ?? '')}`
  const [state, setState] = useState<{ name: string; on: boolean } | null>(null)
  const [bad, setBad] = useState('')
  const [busy, setBusy] = useState(false)
  const [done, setDone] = useState(false)
  const say = (e: unknown) => setBad(e instanceof ApiError ? e.message : 'Network problem. Check your connection.')
  useEffect(() => { document.title = 'Your emails · Project Tracker'; get<{ name: string; on: boolean }>(`/email/choice?${query}`).then(setState).catch(say) }, [query])
  const set = async (on: boolean) => {
    setBusy(true); setBad('')
    try { setState(await post(`/email/unsubscribe?${query}${on ? '&on=true' : ''}`)); setDone(true) } catch (e) { say(e) } finally { setBusy(false) }
  }
  const cap = (s: string) => s[0].toUpperCase() + s.slice(1)
  return <main id="main" className="unsub">
    <Link to="/" className="brand" aria-label="Project Tracker"><Logo size={34} /><span className="brand-name">Project Tracker</span></Link>
    <section className="unsub-card" aria-live="polite" aria-busy={!state && !bad}>
      {state ? <>
        <span className={'tile-icon ' + (state.on ? 'lavender' : 'mint')}><Icon name={state.on ? 'bell' : 'check'} /></span>
        <h1>{state.on ? (done ? 'You will get these again' : `Stop emails about ${state.name}?`) : 'These emails are off'}</h1>
        <p>{state.on ? (done ? `${cap(state.name)}: emails are back on.` : 'You will still see everything in the app. Your other emails stay as they are.') : `We won't email you about ${state.name} any more. You will still see it in the app.`}</p>
        {bad && <p className="err" role="alert">{bad}</p>}
        <div className="unsub-foot">{state.on && !done ? <button className="btn" disabled={busy} onClick={() => set(false)}>Stop these emails</button>
          : <button className="btn ghost" disabled={busy} onClick={() => set(!state.on)}>{state.on ? 'Turn them off' : 'Turn them back on'}</button>}
          <Link to="/settings/emails">Choose all your emails</Link></div>
      </> : bad ? <><h1>This link didn't work</h1><p>{bad}</p><div className="unsub-foot"><Link to="/settings/emails" className="btn">Choose your emails</Link></div></> : <Loading rows={1} />}
    </section>
  </main>
}
