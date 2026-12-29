import { useState } from 'react'
import { post } from './api'
import { askWho, can, useAction, useAuth, useDirectory } from './lib'
import { Icon } from './ui'

/** Under the person a task is given to, when they have never signed in: they won't see it, and here is what helps. */
export function NotJoined({ id }: { id?: string | null }) {
  const { byId } = useDirectory()
  const { me } = useAuth()
  const { run, busy } = useAction()
  const [sent, setSent] = useState<string | null>(null)
  const m = byId(id)
  if (m?.status !== 'Invited') return null
  return <div className="not-joined" role="status"><Icon name="help" size={17} /><span><b>{m.name} hasn't joined yet.</b> The task is kept for them, but they won't hear about it until they join.{!can(me, 'people.invite') && ` ${askWho(me, 'to invite them again')}`}</span>
    {can(me, 'people.invite') && (sent === m.id ? <span className="nj-sent"><Icon name="check" size={15} />Invitation sent</span>
      : <button type="button" className="link-btn" disabled={busy} onClick={() => run(async () => { await post(`/members/${m.id}/invite-again`); setSent(m.id) })}>Send the invitation again</button>)}</div>
}
