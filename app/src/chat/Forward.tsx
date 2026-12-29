import { useState, type ReactNode } from 'react'
import { post } from '../api'
import { matches } from '../controls'
import { useAction } from '../lib'
import { Face } from '../presence'
import type { Conversation, Member, Message } from '../types'
import { Icon, Modal } from '../ui'
import { newId } from './outbox'
import { QuoteBox, quoteOf } from './Quote'

const MOST = 5
/** A copy of a message for other chats, or for people you haven't written to yet. It doesn't say where it came from. */
export function ForwardDialog({ m, convos, people, title, face, onSent, onClose }: { m: Message; convos: Conversation[]; people: Member[]; title: (c: Conversation) => string; face: (c: Conversation) => ReactNode; onSent: (made: Message[]) => void; onClose: () => void }) {
  const [q, setQ] = useState('')
  const [to, setTo] = useState<string[]>([])
  const { run, busy } = useAction()
  const rows = [...convos.map(c => ({ key: c.id, name: title(c), hint: c.kind === 'Direct' ? 'Direct message' : c.projectId ? 'Project chat' : `${c.memberIds.length} people`, face: face(c) })),
    ...people.filter(p => !convos.some(c => c.otherMemberId === p.id)).map(p => ({ key: 'p:' + p.id, name: p.name, hint: p.title || p.role, face: <Face id={p.id} name={p.name} color={p.avatarColor} size={38} /> }))]
  const found = matches(rows, q, r => r.name), shown = [...rows.filter(r => to.includes(r.key) && !found.includes(r)), ...found].slice(0, 60)
  const flip = (k: string) => setTo(t => (t.includes(k) ? t.filter(x => x !== k) : [...t, k].slice(0, MOST)))
  const send = () => run(async () => {
    const made: Message[] = []
    for (const k of to) {
      const chat = k.startsWith('p:') ? (await post<{ id: string }>('/conversations/direct', { memberId: k.slice(2) })).id : k
      made.push(await post<Message>(`/conversations/${chat}/messages`, { forwardOf: m.id, clientId: newId() }))
      setTo(t => t.filter(x => x !== k)) // what is sent isn't sent again if a later one fails
    }
    onSent(made)
  })
  return <Modal title="Forward" size="small" onClose={onClose} footer={<button className="btn" disabled={!to.length || busy} onClick={send}>{busy ? 'Sending…' : to.length > 1 ? `Forward to ${to.length} chats` : 'Forward'}</button>}>
    <QuoteBox q={quoteOf(m)} />
    <label className="chat-find"><Icon name="search" size={17} /><input autoFocus value={q} placeholder="Search chats and people" aria-label="Forward to" onChange={e => setQ(e.target.value)} onKeyDown={e => { if (e.key === 'Enter' && found[0]) { e.preventDefault(); flip(found[0].key); setQ('') } }} /></label>
    <div className="people-list">
      {shown.map(r => { const on = to.includes(r.key); return <button key={r.key} type="button" role="checkbox" aria-checked={on} aria-label={r.name} className={'person-line' + (on ? ' at' : '')} disabled={!on && to.length >= MOST} onClick={() => flip(r.key)}>{r.face}<span><b>{r.name}</b><small>{r.hint}</small></span><span className={'pick-dot' + (on ? ' on' : '')} aria-hidden="true">{on && <Icon name="check" size={14} stroke={3} />}</span></button> })}
      {!shown.length && <p className="muted small">Nothing matches “{q.trim()}”.</p>}</div>
    <p className="small muted s-flat">Up to {MOST} at a time. Files are copied too.</p>
  </Modal>
}
