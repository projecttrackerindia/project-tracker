import { useSyncExternalStore } from 'react'
import { ApiError, del, post } from '../api'
import { beforeSignOut } from '../lib'
import type { Attachment, Message, Quote } from '../types'

/** A message on its way, or one that didn't make it. It lives outside the page, so leaving Messages doesn't stop or lose it. */
export interface Pending { clientId: string; author: string; chat: string; parentId?: string; body: string; sticker?: string; attachments: Attachment[]; mentionIds?: string[]; mentionAll?: boolean; quote?: Quote; createdAt: string; state: 'sending' | 'failed' | 'sent'; /** the server said no, and why */ why?: string }

// Kept for this tab until it is closed, so a reload doesn't lose words that weren't sent.
const KEY = 'pt:outbox'
let list: Pending[] = (() => { try { return (JSON.parse(sessionStorage.getItem(KEY) ?? '[]') as Pending[]).map(p => ({ ...p, state: 'failed' as const })) } catch { return [] } })()
const listeners = new Set<() => void>()
function set(next: Pending[]) {
  list = next
  try { const left = list.filter(p => p.state !== 'sent'); if (left.length) sessionStorage.setItem(KEY, JSON.stringify(left)); else sessionStorage.removeItem(KEY) } catch { /* private window: kept until a reload */ }
  listeners.forEach(f => f())
}
const change = (id: string, p: Partial<Pending>) => set(list.map(x => (x.clientId === id ? { ...x, ...p } : x)))
const listen = (f: () => void) => { listeners.add(f); return () => { listeners.delete(f) } }
export const useOutbox = () => useSyncExternalStore(listen, () => list)
beforeSignOut.push(async () => set([]))

const told = new Set<(m: Message) => void>()
/** The page adds the finished message itself; the waiting copy steps aside as soon as it is there. */
export const onSent = (f: (m: Message) => void) => { told.add(f); return () => { told.delete(f) } }

const lines = new Map<string, Promise<void>>() // one line a chat, so messages arrive in the order they were written
function deliver(p: Pending) {
  const go = async () => {
    if (!list.some(x => x.clientId === p.clientId)) return
    try {
      // The server knows this id: sending again after a lost answer returns the message that is already there.
      const m = await post<Message>(`/conversations/${p.chat}/messages`, { body: p.body, sticker: p.sticker, attachmentIds: p.attachments.map(a => a.id), parentMessageId: p.parentId, clientId: p.clientId, mentionIds: p.mentionIds, mentionAll: p.mentionAll, quoteOf: p.quote?.id })
      change(p.clientId, { state: 'sent' }); told.forEach(f => f(m))
      setTimeout(() => set(list.filter(x => x.clientId !== p.clientId)), 3000)
    } catch (e) { change(p.clientId, { state: 'failed', why: e instanceof ApiError && e.status >= 400 && e.status < 500 ? e.message : undefined }) }
  }
  const line = (lines.get(p.chat) ?? Promise.resolve()).then(go)
  lines.set(p.chat, line)
}
export const newId = () => crypto.randomUUID?.() ?? '10000000-1000-4000-8000-100000000000'.replace(/[018]/g, c => (+c ^ (crypto.getRandomValues(new Uint8Array(1))[0] & (15 >> (+c / 4)))).toString(16))

export function send(x: Omit<Pending, 'clientId' | 'createdAt' | 'state'>) {
  const p: Pending = { ...x, clientId: newId(), createdAt: new Date().toISOString(), state: 'sending' }
  set([...list, p]); deliver(p)
}
export function retry(id: string) {
  const p = list.find(x => x.clientId === id && x.state === 'failed')
  if (p) { change(id, { state: 'sending', why: undefined }); deliver(p) }
}
export function discard(id: string) {
  list.find(x => x.clientId === id)?.attachments.forEach(a => del(`/attachments/${a.id}`).catch(() => {}))
  set(list.filter(x => x.clientId !== id))
}
// Back on the network: what failed only because of it goes out by itself.
addEventListener('online', () => list.filter(p => p.state === 'failed' && !p.why).forEach(p => retry(p.clientId)))

/** Drawn like any other message. */
export const asMessage = (p: Pending): Message => ({ id: p.clientId, clientId: p.clientId, conversationId: p.chat, authorMemberId: p.author, body: p.body, parentMessageId: p.parentId ?? null, sharedTask: null, createdAt: p.createdAt, deleted: false,
  replyCount: 0, lastReplyAt: null, repliers: [], sticker: p.sticker ?? null, callUrl: null, attachments: p.attachments, reactions: [], editedAt: null, mentionIds: p.mentionIds, mentionsAll: p.mentionAll, quote: p.quote ?? null })
