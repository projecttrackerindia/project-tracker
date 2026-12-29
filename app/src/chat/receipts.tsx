import { useEffect, useState } from 'react'
import type { HubConnection } from '@microsoft/signalr'
import { get, put } from '../api'
import { todayIso, useAction, useData, useDirectory } from '../lib'
import type { Message } from '../types'
import { Avatar, Icon, Loading, Modal, SwitchRow } from '../ui'
import { clock, dayOf, when } from './text'

/* Sent, delivered, seen. */

export interface Mark { id: string; deliveredAt: string | null; seenAt: string | null }
export interface ChatState { lastReadAt: string; unread: number; firstUnread: { id: string; createdAt: string } | null; people: Mark[] }
export type Status = 'sending' | 'failed' | 'sent' | 'delivered' | 'seen'

const ms = (t: string | null) => (t ? Date.parse(t) : 0)
const later = (a: string | null, b: string | null) => (ms(a) >= ms(b) ? a : b)
/** Marks only move forward, in whatever order the news arrives. */
export const merge = (old: Mark[], news: Mark[]) => old.map(p => { const n = news.find(x => x.id === p.id); return n ? { ...p, deliveredAt: later(n.deliveredAt, p.deliveredAt), seenAt: later(n.seenAt, p.seenAt) } : p })
export const seenBy = (m: Message, people: Mark[]) => people.filter(p => ms(p.seenAt) >= ms(m.createdAt)).sort((a, b) => ms(b.seenAt) - ms(a.seenAt)).map(p => p.id)
const reached = (m: Message, p: Mark) => Math.max(ms(p.deliveredAt), ms(p.seenAt)) >= ms(m.createdAt)
/** In a group it counts once everyone has it, or has seen it. */
export const statusOf = (m: Message, people: Mark[]): Status => (!people.length ? 'sent' : people.every(p => ms(p.seenAt) >= ms(m.createdAt)) ? 'seen' : people.every(p => reached(m, p)) ? 'delivered' : 'sent')
/** In a thread it is about the people talking there, not everyone who could look. Alone in it: everyone in the chat. */
export const talkingIn = (people: Mark[], top: Message | null, replies: Message[]) => { const who = new Set([top?.authorMemberId, ...replies.map(r => r.authorMemberId)]), some = people.filter(p => who.has(p.id)); return some.length ? some : people }
export const deliveredTo = (m: Message, people: Mark[]) => people.filter(p => reached(m, p)).length

export const WORDS: Record<Status, string> = { sending: 'Sending', failed: 'Not sent', sent: 'Sent', delivered: 'Delivered', seen: 'Seen' }
/** A clock, one tick, two ticks, two coloured ticks. The shape changes as well as the colour, and the word is there for everyone else. */
export function Ticks({ status }: { status: Status }) {
  return <span className="ticks" data-status={status} role="img" aria-label={WORDS[status]} title={WORDS[status]}>
    <svg width="18" height="14" viewBox="0 0 18 14" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      {status === 'sending' ? <><circle cx="9" cy="7" r="5" /><path d="M9 4.4V7l1.7 1.2" /></> : status === 'failed' ? <><circle cx="9" cy="7" r="5.4" /><path d="M9 4.3v3.2M9 9.7v.1" /></>
        : status === 'sent' ? <path d="m4.5 7.6 3 3 6-6.8" /> : <><path d="m1.5 7.6 3 3 6-6.8" /><path d="m8.2 10.2.4.4 6.4-6.8" /></>}</svg></span>
}

/** On every page: says that new messages reached this person, a few at a time. */
export function Reached({ hub }: { hub: HubConnection | null }) {
  useEffect(() => {
    if (!hub) return
    const chats = new Set<string>()
    let t: ReturnType<typeof setTimeout> | undefined
    const on = (x: { conversationId: string }) => {
      chats.add(x.conversationId)
      t ??= setTimeout(() => { t = undefined; const ids = [...chats].slice(0, 200); chats.clear(); hub.invoke('Delivered', ids).catch(() => {}); dispatchEvent(new Event('pt:unread')) }, 250)
    }
    hub.on('inbox', on)
    return () => { hub.off('inbox', on); clearTimeout(t) }
  }, [hub])
  return null
}

/* ---------------- Message info ---------------- */
interface Line { id: string; at: string; exact: boolean }
interface Info { seen: Line[]; delivered: Line[]; waiting: string[]; sharing: boolean }
const moment = (t: string) => (dayOf(t) === todayIso() ? clock(t) : `${when(t)}, ${clock(t)}`)

/** Who has seen a message of yours, who only got it, and when. Follows along while it is open. */
export function MessageInfo({ m, marks, direct, onClose }: { m: Message; marks: Mark[]; direct: boolean; onClose: () => void }) {
  const { byId } = useDirectory()
  const [info, setInfo] = useState<Info | null>(null)
  const [bad, setBad] = useState(false)
  useEffect(() => { let live = true; get<Info>(`/messages/${m.id}/receipts`).then(r => { if (live) setInfo(r) }).catch(() => { if (live) setBad(true) }); return () => { live = false } }, [m.id, marks])
  const person = (id: string, small: string) => { const p = byId(id); return <li key={id} className="person-line"><Avatar name={p?.name} color={p?.avatarColor} size={36} /><span><b>{p?.name ?? 'Someone'}</b><small>{small}</small></span></li> }
  const at = (l: Line) => (l.exact ? moment(l.at) : `Before ${moment(l.at)}`)
  const part = (status: Status, title: string, list: Line[], more: string[] = []) => list.length + more.length > 0 && <section aria-label={title}><h3 className="info-h"><Ticks status={status} />{title}{!direct && <span className="muted">{list.length + more.length}</span>}</h3>
    <ul className="info-list">{list.map(l => person(l.id, at(l)))}{more.map(id => person(id, "Hasn't opened the app since"))}</ul></section>
  return <Modal title="Message info" size="small" onClose={onClose}>
    <blockquote className="info-quote">{m.body || (m.sticker ? 'Sticker' : m.callUrl ? 'Call' : m.attachments.map(a => a.name).join(', '))}<small>Sent {moment(m.createdAt)}</small></blockquote>
    {bad && !info ? <p className="muted">That message isn't here any more.</p> : !info ? <Loading rows={2} /> : <>
      {part('seen', direct ? 'Seen' : 'Seen by', info.seen)}
      {part('delivered', direct ? 'Delivered' : 'Delivered to', info.delivered)}
      {part('sent', direct ? 'Sent' : 'Not delivered yet', [], info.waiting)}
      {!info.sharing && <p className="small muted details-note"><Icon name="lock" size={15} />You keep it to yourself when you've read a message, so you can't see it about others. Change it under Settings, Notifications.</p>}</>}
  </Modal>
}

/** Settings: one switch for both directions. */
export function ReceiptsSwitch() {
  const { data, setData } = useData<{ on: boolean }>('/me/receipts')
  const { run } = useAction()
  const flip = (on: boolean) => { setData({ on }); void run(async () => { try { setData(await put('/me/receipts', { on })) } catch (e) { setData({ on: !on }); throw e } }) }
  return <SwitchRow title="Let others see when I've read messages" desc="Off: they only see that a message was delivered, and you don't see when they've read yours." checked={data?.on ?? true} onChange={flip} />
}
