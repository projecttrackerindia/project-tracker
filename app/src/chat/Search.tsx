import { useCallback, useEffect, useRef, useState } from 'react'
import { ApiError, post } from '../api'
import { Select } from '../controls'
import { fmtDate, useAuth, useDirectory } from '../lib'
import { useMemberOptions } from '../popups'
import type { Conversation } from '../types'
import { Avatar, Icon } from '../ui'
import { dayOf, when } from './text'

/* Search inside messages. The server opens the person's own chats a stretch at a time, so results can go on: "Look further back". */

export interface Hit { id: string; conversationId: string; parentMessageId: string | null; authorMemberId: string; createdAt: string; snippet: string; files: string[] }
/** `chat`: only in that one. */
export interface Find { q: string; chat: string | null; from: string; files: boolean }
export const NO_FIND: Find = { q: '', chat: null, from: '', files: false }
interface Page { items: Hit[]; next: string | null; back: string | null }
export interface Results { page: Page | null; busy: boolean; error: string; more: () => void; ready: boolean }

export function useMessageSearch(find: Find): Results {
  const q = find.q.trim(), ready = q.length >= 2 || (!q && find.files)
  const [page, setPage] = useState<Page | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const turn = useRef(0) // only the latest question counts
  const ask = useCallback(async (next: string | null) => {
    const mine = ++turn.current
    setBusy(true); setError('')
    try {
      // A POST: what someone looks for stays out of addresses and logs.
      const r = await post<Page>('/messages/search', { q, chat: find.chat, from: find.from || null, files: find.files, next })
      if (turn.current === mine) setPage(old => (next && old ? { ...r, items: [...old.items, ...r.items] } : r))
    } catch (e) { if (turn.current === mine) setError(e instanceof ApiError ? (e.status === 429 ? 'That was a lot of searches. Wait a moment and try again.' : e.message) : 'Network problem. Check your connection.') }
    finally { if (turn.current === mine) setBusy(false) }
  }, [q, find.chat, find.from, find.files])
  useEffect(() => {
    turn.current++; setError('')
    if (!ready) { setPage(null); setBusy(false); return }
    setBusy(true) // while the last letters are typed too, so nothing says "not found" too early
    const t = setTimeout(() => { void ask(null) }, 450)
    return () => clearTimeout(t)
  }, [ask, ready])
  return { page, busy, error, ready, more: () => { if (page?.next && !busy) void ask(page.next) } }
}

/** The words that were looked for, marked. */
function Marked({ text, words }: { text: string; words: string[] }) {
  if (!words.length) return text
  const at = new RegExp(`(${words.map(w => w.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('|')})`, 'giu')
  return text.split(at).map((x, i) => (i % 2 ? <mark key={i}>{x}</mark> : x))
}

export function FindFilters({ find, onChange, active }: { find: Find; onChange: (f: Find) => void; /** the open chat */ active: string | null }) {
  const people = useMemberOptions('Anyone')
  const here = find.chat ?? active
  return <div className="find-filters">
    {here && <button type="button" className={'chip small' + (find.chat ? ' on' : '')} aria-pressed={!!find.chat} onClick={() => onChange({ ...find, chat: find.chat ? null : here })}>This chat</button>}
    <button type="button" className={'chip small' + (find.files ? ' on' : '')} aria-pressed={find.files} onClick={() => onChange({ ...find, files: !find.files })}>Has a file</button>
    <Select small label="From" value={find.from} onChange={from => onChange({ ...find, from })} options={people} /></div>
}

export function Hits({ results, find, convos, title, current, onOpen }: { results: Results; find: Find; convos: Conversation[]; title: (c: Conversation) => string; /** the message that is open */ current: string | null; onOpen: (h: Hit) => void }) {
  const { byId } = useDirectory()
  const { me } = useAuth()
  const { page, busy, error, more } = results
  const words = find.q.trim().split(/\s+/).filter(Boolean), items = page?.items ?? []
  return <section aria-label="In messages" aria-busy={busy}><div className="chat-part"><span>In messages</span></div>
    {error ? <p className="small muted chat-hint" role="alert">{error}</p>
      : !page ? [0, 1, 2].map(i => <div key={i} className="convo-wait"><i className="sk round" /><span><i className="sk line" /><i className="sk line thin" /></span></div>)
        : <div className={busy ? 'hits busy' : 'hits'}>{items.map(h => {
          const c = convos.find(x => x.id === h.conversationId), a = byId(h.authorMemberId)
          return <button key={h.id} type="button" className={'convo hit' + (h.id === current ? ' on' : '')} aria-current={h.id === current || undefined} onClick={() => onOpen(h)}>
            <Avatar name={a?.name} color={a?.avatarColor} size={36} />
            <span className="convo-text"><span><b>{h.authorMemberId === me?.memberId ? 'You' : a?.name ?? 'Someone'}</b><time>{when(h.createdAt)}</time></span>
              {h.snippet && <span className="hit-text"><Marked text={h.snippet} words={words} /></span>}
              {h.files.length > 0 && <span className="hit-text"><Icon name="folder" size={13} /> <Marked text={h.files.join(', ')} words={words} /></span>}
              {!find.chat && c && <small>{h.parentMessageId ? 'Thread in ' : 'In '}{title(c)}</small>}</span></button> })}
          {!items.length && !busy && <p className="small muted chat-hint">{page.next ? 'Nothing found so far.' : 'No message matches.'}</p>}
          {page.next && page.back && <p className="small muted chat-hint">Looked back to {fmtDate(dayOf(page.back))}. <button type="button" className="link-btn" disabled={busy} onClick={more}>{busy ? 'Looking…' : 'Look further back'}</button></p>}</div>}
  </section>
}
