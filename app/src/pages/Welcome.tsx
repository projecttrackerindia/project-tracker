import { useState, type ReactNode } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { post } from '../api'
import { Segmented } from '../controls'
import { changed, can, firstName, isGuest, useAction, useAuth, useData, useDirectory } from '../lib'
import { useCreate } from '../popups'
import { Page } from '../Shell'
import { Avatar, Bar, Field, Icon } from '../ui'

interface Steps {
  joined: boolean; project: boolean; task: boolean; invited: boolean; time: boolean; tasks: number
  manager: { id: string; name: string; title: string; avatarColor: string } | null; projects: { id: string; name: string; color: string }[]
}
const looksRight = (e: string) => /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(e)
/** The invite box is on the same page: take the person to it. */
const toInvite = () => { const box = document.querySelector<HTMLElement>('.wel-invite textarea'); box?.scrollIntoView({ block: 'center' }); box?.focus({ preventScroll: true }) }
const TONES = ['lavender', 'yellow', 'coral', 'pink', 'ink']

/** The happy part: a drawn tick and paper that falls once. With reduced motion the paper simply lies there. */
function Cheer({ title, children }: { title: string; children: ReactNode }) {
  return <section className="wel-cheer">
    <div className="wel-paper" aria-hidden="true">{Array.from({ length: 26 }, (_, i) =>
      <i key={i} className={TONES[i % 5]} style={{ left: `${(i * 61.8 + 4) % 97}%`, top: `${(i * i * 29 + i * 11 + 6) % 86}%`, animationDelay: `${(i % 9) * 70}ms`, rotate: `${(i * 47) % 180}deg` }} />)}</div>
    <svg className="wel-tick" viewBox="0 0 72 72" width="72" height="72" aria-hidden="true"><circle cx="36" cy="36" r="36" /><path d="M21 37.5 32 48l20-23" /></svg>
    <div><h2>{title}</h2><p>{children}</p></div>
  </section>
}

/** After sign-up or accepting an invitation: congratulations, then the first things to do. */
export default function Welcome() {
  const { data } = useData<Steps>('/me/first-steps')
  const { me } = useAuth()
  return can(me, 'people.invite') && !data?.joined ? <Founder steps={data} /> : <Joined steps={data} />
}

function Founder({ steps }: { steps: Steps | null }) {
  const { me } = useAuth()
  const { members, reload } = useDirectory()
  const [emails, setEmails] = useState('')
  const [role, setRole] = useState<'Member' | 'Lead'>('Member')
  const [sent, setSent] = useState(0)
  const { run, busy } = useAction()
  const nav = useNavigate()
  const create = useCreate()

  const list = [...new Set(emails.split(/[\s,;]+/).filter(Boolean))], wrong = list.filter(e => !looksRight(e))
  // The last word may still be half typed, so it is only called wrong once something follows it.
  const shown = /[\s,;]$/.test(emails) ? wrong : wrong.filter(e => e !== list.at(-1))
  const invite = () => run(async () => {
    const r = await post<unknown[]>('/members/invite', { emails: list, role, reportsToMemberId: me?.memberId })
    setSent(s => s + r.length); setEmails(''); reload(); changed()
  }, 'Invitations sent.')

  const todo: { done: boolean; title: string; text: string; go: string; act: () => void }[] = [
    { done: !!steps?.project, title: 'Create a project', text: 'A name, a lead and an end date.', go: 'Create', act: create.project },
    { done: !!steps?.task, title: 'Add a task', text: 'Who does it, and by when.', go: 'Add', act: () => (steps?.project ? create.task() : create.project()) },
    { done: !!steps?.invited || sent > 0 || members.length > 1, title: 'Invite your team', text: 'They join with a code. No passwords.', go: 'Invite', act: toInvite },
    { done: !!steps?.time, title: 'Log some time', text: 'Start a timer, or type the hours.', go: 'Log', act: () => create.time() },
  ]
  const count = todo.filter(t => t.done).length, next = todo.findIndex(t => !t.done)
  return (
    <Page eyebrow="Welcome" title={`Hi ${firstName(me?.name)}, your workspace is ready.`} subtitle="Four small steps and your team can start."
      actions={<Link to="/" className="btn on-dark-ghost">{count === 4 ? 'Go to Home' : 'Skip for now'}</Link>}>
      <Cheer title={count === 4 ? "You're all set" : `Congratulations, ${me?.workspaceName} is up and running`}>{count === 4 ? 'All four steps are done. Home shows what needs you each day.' : "You've done the hard part. We sent these steps to your email too, so you can come back to them."}</Cheer>
      <div className="tm-cols even">
        <section className="panel tm-step">
          <div className="spread wel-head"><h2>First steps</h2><span className="muted">{count} of 4 done</span></div>
          <Bar label="First steps done" value={count * 25} grey />
          <ol className="wel-steps">{todo.map((t, i) => <li key={t.title} className={t.done ? 'done' : ''}>
            <span className={'tm-step-no' + (t.done ? ' ok' : '')}>{t.done ? <Icon name="check" size={16} stroke={3} /> : i + 1}</span>
            <span className="wel-text"><b>{t.title}</b><small>{t.text}</small></span>
            {t.done ? <span className="small muted">Done</span> : <button className={'btn small' + (i === next ? '' : ' ghost')} aria-label={t.title} onClick={t.act}>{t.go}</button>}</li>)}</ol>
          <div className="tm-step-foot"><button className="wel-link" disabled={busy} onClick={() => run(async () => { const r = await post<{ id: string }>('/sample-project'); nav(`/board?project=${r.id}`) }, 'Sample project added. Archive it when you are done.')}>Just looking? Open a sample project</button></div>
        </section>
        <section className="panel tm-step wel-invite">
          <h2>Invite your team</h2>
          <p className="muted tm-p">They get an email with a link. You can set managers and teams later in Settings.</p>
          <Field label="Email addresses" hint="Separate with commas or new lines. Up to 50 at a time." error={shown.length ? `Check ${shown.slice(0, 3).join(', ')}` : undefined}>{id =>
            <textarea id={id} className="textarea" value={emails} onChange={e => setEmails(e.target.value)} placeholder="priya@company.in, karan@company.in" />}</Field>
          <div className="field"><span className="label">They join as</span><Segmented label="They join as" value={role} onChange={setRole} options={[{ value: 'Member', label: 'Team member' }, { value: 'Lead', label: 'Lead' }]} />
            <span className="hint">{role === 'Lead' ? 'Leads create projects and approve time and leave for their people.' : 'Members do the work: their tasks, their hours, their leave.'}</span></div>
          <div className="tm-step-foot"><button className="btn" disabled={busy || !list.length || list.length > 50 || wrong.length > 0} onClick={invite}>Send invites</button>
            <span className="small muted" role="status">{sent ? `${sent} invited so far` : list.length ? `${list.length} to invite` : ''}</span></div>
        </section>
      </div>
    </Page>
  )
}

function Joined({ steps }: { steps: Steps | null }) {
  const { me } = useAuth()
  const create = useCreate()
  return (
    <Page eyebrow="Welcome" title={`Welcome, ${firstName(me?.name)}.`} subtitle={`You're now part of ${me?.workspaceName}.`} actions={<Link to="/" className="btn on-dark-ghost">Go to Home</Link>}>
      <Cheer title={`You're in, ${firstName(me?.name)}`}>{steps?.tasks ? `Your team can see you now, and ${steps.tasks === 1 ? 'one task is' : `${steps.tasks} tasks are`} waiting for you.` : 'Your team can see you now. New tasks will show up here and in your email.'}</Cheer>
      <div className="tm-cols even">
        <section className="panel tm-step">
          <h2>Where you fit in</h2>
          <div className="wel-fit"><small>Your manager</small>
            {steps?.manager ? <div className="wel-person"><Avatar name={steps.manager.name} color={steps.manager.avatarColor} size={44} /><span><b>{steps.manager.name}</b><small>{steps.manager.title || 'Approves your time and leave'}</small></span></div>
              : <p>{steps ? 'Not set yet. An admin approves your time and leave until then.' : '\u00a0'}</p>}</div>
          <div className="wel-fit"><small>Your projects</small>
            {steps?.projects.length ? <div className="wel-projects">{steps.projects.map(p => <Link key={p.id} to={`/board?project=${p.id}`}><i style={{ background: p.color }} />{p.name}</Link>)}</div>
              : <p>{steps ? "None yet. You'll get an email when someone adds you." : '\u00a0'}</p>}</div>
          <div className="tm-step-foot">{can(me, 'projects.create') && <button className="btn ghost" onClick={create.project}><Icon name="plus" />Create a project</button>}{!isGuest(me) && <Link to="/org" className="wel-link">See the whole team</Link>}</div>
        </section>
        <section className="panel tm-step">
          <h2>Your first day</h2>
          <ul className="tm-learn"><li><span className="tile-icon yellow"><Icon name="list" /></span><span><b>Look at your tasks</b><small>Everything given to you, with dates, on one page</small></span></li>
            <li><span className="tile-icon lavender"><Icon name="clock" /></span><span><b>Log your hours as you go</b><small>Start a timer on a task, or type them in later</small></span></li>
            <li><span className="tile-icon pink"><Icon name="calendar" /></span><span><b>Ask for leave here</b><small>Your manager gets it at once</small></span></li></ul>
          <div className="tm-step-foot"><Link to="/my-work" className="btn">See my work</Link><Link to="/settings/emails" className="wel-link">Choose your emails</Link></div>
        </section>
      </div>
    </Page>
  )
}
