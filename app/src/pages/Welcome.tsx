import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { post } from '../api'
import { Segmented } from '../controls'
import { firstName, can, useAction, useAuth, useDirectory } from '../lib'
import { useCreate } from '../popups'
import { Page } from '../Shell'
import { Field, Icon } from '../ui'

const looksRight = (e: string) => /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(e)

/** After sign-up: invite the team, then start with a real or sample project. */
export default function Welcome() {
  const { me } = useAuth()
  const { reload } = useDirectory()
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
    setSent(s => s + r.length); setEmails(''); reload()
  }, 'Invitations sent.')

  return (
    <Page eyebrow="Welcome" title={`Hi ${firstName(me?.name)}, your workspace is ready.`} subtitle={can(me, 'people.invite') ? 'Two quick steps and your team can start.' : 'One quick step and you can start.'}
      actions={<Link to="/" className="btn on-dark-ghost">Skip for now</Link>}>
      <div className={can(me, 'people.invite') ? 'tm-cols even' : 'tm-cols one'}>
        {can(me, 'people.invite') && <section className="panel tm-step">
          <span className={'tm-step-no' + (sent ? ' ok' : '')}>{sent ? <Icon name="check" size={16} stroke={3} /> : 1}</span>
          <h2>Invite your team</h2>
          <p className="muted tm-p">They'll get an email with a link. No passwords to set up. You can arrange managers and teams later in Settings.</p>
          <Field label="Email addresses" hint="Separate with commas or new lines. Up to 50 at a time." error={shown.length ? `Check ${shown.slice(0, 3).join(', ')}` : undefined}>{id =>
            <textarea id={id} className="textarea" value={emails} onChange={e => setEmails(e.target.value)} placeholder="priya@company.in, karan@company.in" />}</Field>
          <div className="field"><span className="label">They join as</span><Segmented label="They join as" value={role} onChange={setRole} options={[{ value: 'Member', label: 'Team member' }, { value: 'Lead', label: 'Lead' }]} />
            <span className="hint">{role === 'Lead' ? 'Leads create projects and approve time and leave for their people.' : 'Members do the work: their tasks, their hours, their leave.'}</span></div>
          <div className="tm-step-foot"><button className="btn" disabled={busy || !list.length || list.length > 50 || wrong.length > 0} onClick={invite}>Send invites</button>
            <span className="small muted" role="status">{sent ? `${sent} invited so far` : list.length ? `${list.length} to invite` : ''}</span></div>
        </section>}
        <section className="panel tm-step">
          {can(me, 'people.invite') && <span className="tm-step-no">2</span>}
          <h2>{can(me, 'projects.create') ? 'Start a project' : 'See your work'}</h2>
          <p className="muted tm-p">{can(me, 'projects.create') ? 'Create your first real project, or open a sample to see how it all fits together.' : 'Your tasks, your hours and anything that needs you are on one page.'}</p>
          <ul className="tm-learn"><li><span className="tile-icon yellow"><Icon name="list" /></span><span><b>Tasks</b><small>Who does what, by when</small></span></li>
            <li><span className="tile-icon mint"><Icon name="calendar" /></span><span><b>Calendar</b><small>Due dates, leave and holidays together</small></span></li>
            <li><span className="tile-icon lavender"><Icon name="clock" /></span><span><b>Hours</b><small>A timer, a weekly timesheet and a report</small></span></li></ul>
          <div className="tm-step-foot">{can(me, 'projects.create') ? <><button className="btn" onClick={create.project}><Icon name="plus" />Create a project</button>
            <button className="btn ghost" disabled={busy} onClick={() => run(async () => { const r = await post<{ id: string }>('/sample-project'); nav(`/board?project=${r.id}`) }, 'Sample project added. Archive it when you are done.')}>Open a sample</button></>
            : <Link to="/my-work" className="btn">See my work</Link>}</div>
        </section>
      </div>
    </Page>
  )
}
