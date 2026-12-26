import { useEffect, useRef, useState } from 'react'
import { Navigate, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { ApiError, get, post } from '../api'
import { useConfirm } from '../controls'
import { afterSignIn, useAction, useAuth, useData, useToast } from '../lib'
import type { Invitation, NextStep, Session } from '../types'
import { Field, Icon, Loading, Logo, Section } from '../ui'

/* "Acme invited you." Nobody is put into a company they don't know: joining is always a press of a button. */

const ROLE: Record<Invitation['role'], string> = { Guest: 'as a guest', Member: 'as a member', Lead: 'as a lead', Admin: 'as an admin', Owner: 'as an owner' }
const says = (i: Invitation) => `${i.invitedBy ?? 'Someone there'} asked you to join ${ROLE[i.role]}.`

/** One invitation at a time, the newest or the linked one first. Used after signing in and, with a ticket, before someone is in any workspace. */
export function InvitationCard({ invitation: i, more, busy, name, setName, onJoin, onLater, onDecline }: {
  invitation: Invitation; more: number; busy: boolean; name?: string; setName?: (v: string) => void; onJoin: () => void; onLater: () => void; onDecline: () => void
}) {
  return <form className="invite-card" onSubmit={e => { e.preventDefault(); onJoin() }}>
    <span className="invite-mark"><Icon name="org" size={24} /></span>
    <div><h1>{i.workspace} invited you</h1><p className="muted">{says(i)} You will see their projects and they will see your name and email address.</p></div>
    {setName && <Field label="Your name" hint="How your team will see you.">{id => <input id={id} className="input" value={name} onChange={e => setName(e.target.value)} autoComplete="name" maxLength={120} required autoFocus />}</Field>}
    <div className="invite-acts"><button className="btn" disabled={busy || !!setName && !name?.trim()}>Join</button><button type="button" className="btn ghost" disabled={busy} onClick={onLater}>Not now</button></div>
    <p className="small muted">{more > 0 && `${more} more ${more === 1 ? 'invitation' : 'invitations'} after this. `}Don't know them? <button type="button" className="link-btn" disabled={busy} onClick={onDecline}>Say no to this invitation</button></p>
  </form>
}

/** Before being signed in: the ticket stands in for the session. */
export function AnswerInvitation({ next, first, onIn, onLeave }: { next: NextStep; first: string | null; onIn: (s: Session) => void; onLeave: (why?: string) => void }) {
  const [left, setLeft] = useState(() => [...next.invitations].sort((a, b) => Number(b.id === first) - Number(a.id === first)))
  const [name, setName] = useState('')
  const { run, busy } = useAction()
  const confirm = useConfirm()
  const toast = useToast()
  const [i] = left
  const skip = () => { if (left.length > 1) setLeft(left.slice(1)); else onLeave() }
  // The ticket is good for half an hour. After that the person starts again.
  const act = (f: () => Promise<void>) => run(async () => { try { await f() } catch (e) { if (e instanceof ApiError && e.code === 'START_AGAIN') onLeave(e.message); else throw e } })
  const join = () => act(async () => onIn(await post<Session>('/auth/join', { ticket: next.ticket, id: i.id, name: name.trim() || undefined })))
  const decline = async () => {
    if (!await confirm({ title: `Say no to ${i.workspace}?`, body: 'We tell the person who invited you. They can invite you again.', confirm: 'Say no' })) return
    act(async () => { await post('/auth/decline', { ticket: next.ticket, id: i.id }); toast('Done. Nobody added you anywhere.'); skip() })
  }
  return <InvitationCard key={i.id} invitation={i} more={left.length - 1} busy={busy} onJoin={join} onLater={skip} onDecline={decline} {...(next.name ? {} : { name, setName })} />
}

/** What someone who is signed in does with an invitation. */
function useAnswers(reload: () => void) {
  const { switchTo } = useAuth()
  const { run, busy } = useAction()
  const confirm = useConfirm()
  const join = (i: Invitation) => run(async () => { const { workspaceId } = await post<{ workspaceId: string }>(`/me/invitations/${i.id}/join`); await switchTo(workspaceId, '/welcome') })
  const decline = async (i: Invitation) => {
    if (await confirm({ title: `Say no to ${i.workspace}?`, body: 'We tell the person who invited you. They can invite you again.', confirm: 'Say no' })) return run(async () => { await post(`/me/invitations/${i.id}/decline`); reload() }, 'Done. You were not added.')
  }
  return { join, decline, busy }
}

/** The page after signing in, and the one the link in an invitation opens. */
export default function Invitations() {
  const { id } = useParams()
  const [params] = useSearchParams()
  const { me, ready, workspaces, signOut } = useAuth()
  const nav = useNavigate()
  const [list, setList] = useState<Invitation[] | null>(null)
  const load = () => { get<Invitation[]>('/me/invitations').then(setList, () => setList([])) }
  const user = me?.userId
  useEffect(() => { if (user) load() }, [user])
  useEffect(() => { document.title = 'Invitation · Project Tracker' }, [])
  const { join, decline, busy } = useAnswers(load)
  const gone = useRef(false)
  const leave = () => { if (gone.current) return; gone.current = true; const to = afterSignIn.then; afterSignIn.then = '/'; nav(to, { replace: true }) }
  const [passed, setPassed] = useState<string[]>([])
  const left = (list ?? []).filter(i => !passed.includes(i.id)).sort((a, b) => Number(b.id === id) - Number(a.id === id))
  const over = !!me && !!list && left.length === 0 && (!id || passed.length > 0)
  useEffect(() => { if (over) leave() })
  if (!ready) return null
  if (!me) { const email = params.get('email'); return <Navigate replace to={`/sign-in?${new URLSearchParams({ ...(email ? { email } : {}), ...(id ? { invite: id } : {}) })}`} /> }
  const i = left[0]
  return <main id="main" className="s-notice"><div>
    <Logo size={48} />
    {!list ? <Loading rows={2} /> : id && !passed.length && i?.id !== id ? <>
      <h1>This invitation isn't open for you</h1>
      <p>You are signed in as <strong>{me.email}</strong> in {me.workspaceName}. The invitation may be for another address, or it was answered or taken back.</p>
      <div className="notice-acts"><button className="btn" onClick={() => nav('/', { replace: true })}>Go to {workspaces.length > 1 ? 'my work' : me.workspaceName}</button><button className="btn ghost" onClick={() => signOut()}>Use another address</button></div>
    </> : i && <InvitationCard key={i.id} invitation={i} more={left.length - 1} busy={busy} onJoin={() => join(i)} onLater={() => setPassed(p => [...p, i.id])} onDecline={() => decline(i)} />}
  </div></main>
}

/** In Settings, for the ones that were put off. */
export function InvitationsSection() {
  const { data, reload } = useData<Invitation[]>('/me/invitations')
  const { join, decline, busy } = useAnswers(reload)
  if (!data?.length) return null
  return <Section title="Invitations" white><ul className="s-lines">{data.map(i => <li key={i.id}><span className="line-mark sand"><Icon name="org" size={16} /></span>
    <span className="line-text"><b>{i.workspace}</b><small>{says(i)}</small></span>
    <button className="btn small ghost" disabled={busy} aria-label={`Say no to ${i.workspace}`} onClick={() => decline(i)}>Say no</button><button className="btn small" disabled={busy} aria-label={`Join ${i.workspace}`} onClick={() => join(i)}>Join</button></li>)}</ul></Section>
}
