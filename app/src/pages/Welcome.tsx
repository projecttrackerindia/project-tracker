import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { post } from '../api'
import { Page } from '../Shell'
import { firstName, isAdmin, isLead, useAction, useAuth, useDirectory } from '../lib'
import { Field, Icon } from '../ui'

/** After sign-up: invite the team, then start with a real or sample project. */
export default function Welcome() {
  const { me } = useAuth()
  const { reload } = useDirectory()
  const [emails, setEmails] = useState('')
  const [sent, setSent] = useState(0)
  const { run, busy } = useAction()
  const nav = useNavigate()

  const list = emails.split(/[\s,;]+/).map(e => e.trim()).filter(Boolean)
  const invite = () => run(async () => {
    const r = await post<unknown[]>('/members/invite', { emails: list, role: 'Member', reportsToMemberId: me?.memberId })
    setSent(r.length); setEmails(''); reload()
  }, 'Invitations sent.')

  return (
    <Page eyebrow="Welcome" title={`Hi ${firstName(me?.name)}, your workspace is ready.`} subtitle={isAdmin(me) ? 'Two quick steps and your team can start.' : 'One quick step and you can start.'}>
      <div className="row">
        {isAdmin(me) && <section className="panel" style={{ flex: '1 1 420px' }}>
          <span className="pill dark" style={{ alignSelf: 'flex-start' }}>Step 1</span>
          <h2>Invite your team</h2>
          <p className="muted" style={{ margin: 0 }}>They'll get an email with a link. No passwords to set up. You can set managers and teams later in Settings.</p>
          <Field label="Email addresses" hint="Separate with commas or new lines. Up to 50 at a time.">{id =>
            <textarea id={id} className="textarea" value={emails} onChange={e => setEmails(e.target.value)} placeholder={'priya@company.in, karan@company.in'} />}</Field>
          <div className="spread">
            <span className="small muted">{sent ? `${sent} invited so far` : list.length ? `${list.length} to invite` : ''}</span>
            <button className="btn" disabled={busy || list.length === 0} onClick={invite}>Send invites</button>
          </div>
        </section>}
        <section className="panel" style={{ flex: '1 1 420px' }}>
          {isAdmin(me) && <span className="pill dark" style={{ alignSelf: 'flex-start' }}>Step 2</span>}
          <h2>Start a project</h2>
          <p className="muted" style={{ margin: 0 }}>Create your first real project, or open a sample to see how tasks, the board and hours fit together.</p>
          <div className="chips" style={{ marginTop: 'auto' }}>
            {isLead(me) && <Link to="/projects/new" className="btn"><Icon name="plus" />Create a project</Link>}
            {isLead(me) && <button className="btn ghost" disabled={busy} onClick={() => run(async () => { const r = await post<{ id: string }>('/sample-project'); nav(`/board?project=${r.id}`) })}>Open a sample</button>}
            {!isLead(me) && <Link to="/my-work" className="btn">See my work</Link>}
          </div>
          <Link to="/" className="small">Skip for now</Link>
        </section>
      </div>
    </Page>
  )
}
