import { useAuth, useDirectory } from '../lib'
import type { Message, Quote } from '../types'

/** What a message says in one line, whatever it is made of. */
export const oneLine = (m: Message) => m.body.replace(/\s+/g, ' ').trim() || (m.sticker ? 'Sticker' : m.callUrl ? 'Call' : m.attachments.map(a => a.name).join(', ') || 'File')
export const quoteOf = (m: Message): Quote => ({ id: m.id, authorMemberId: m.authorMemberId, text: oneLine(m).slice(0, 200), deleted: false, parentMessageId: m.parentMessageId })

/** The message being answered, small. With `onOpen` a press shows it in its place. */
export function QuoteBox({ q, onOpen }: { q: Quote; onOpen?: () => void }) {
  const { byId } = useDirectory()
  const { me } = useAuth()
  const who = q.authorMemberId === me?.memberId ? 'You' : byId(q.authorMemberId)?.name ?? 'Someone'
  const inner = <><b>{who}</b><span>{q.deleted ? 'Message deleted' : q.text}</span></>
  return onOpen ? <button type="button" className="quote-box" aria-label={`Answer to ${who}: ${q.text}. Show it`} onClick={onOpen}>{inner}</button> : <div className="quote-box">{inner}</div>
}
