import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import { Link, Navigate, useLocation, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { ApiError, del, get, patch, post } from '../api'
import { Composer, type Outgoing, type Unsent } from '../chat/Composer'
import { useChatHub, useKeyboardRoom, useMedia } from '../chat/live'
import { MessageItem, type MessageActions, type Progress } from '../chat/MessageItem'
import { answered, callReady, loadMeet, openCallTab, sendTab, takePress, type MeetState } from '../chat/calls'
import { CallDialog, GroupIcon, VideoIcon } from '../chat/parts'
import { asMessage, discard, onSent, type Pending, retry, send as sendOut, useOutbox } from '../chat/outbox'
import { type ChatState, deliveredTo, type Mark, merge, MessageInfo, seenBy, statusOf } from '../chat/receipts'
import { Scroller } from '../chat/Scroller'
import { send as sendFiles } from '../files/store'
import { dayName, dayOf, follows, when } from '../chat/text'
import { matches, useConfirm } from '../controls'
import { can, firstName, kept, useAction, useAuth, useData, useDirectory, useToast } from '../lib'
import { ShowMore } from '../lists'
import { Page } from '../Shell'
import { suggest } from '../notify'
import { AwayLine, Face, PresenceLine } from '../presence'
import type { Conversation, FileNews, Member, Message, Reaction } from '../types'
import { Avatar, Empty, ErrorState, Icon, Loading, Modal } from '../ui'

const PAGE = 50
interface Chat { items: Message[]; more: boolean }
const summary = (m: Message) => (m.body || (m.callUrl ? 'started a call' : m.sticker ? 'sent a sticker' : m.attachments.length ? 'sent a file' : '')).slice(0, 80)
/** Puts a fresh page of the newest messages together with what was already loaded. */
function join(old: Chat | undefined, page: Message[]): Chat {
  if (!old?.items.length || !page.length) return { items: page, more: page.length >= PAGE }
  const ids = new Set(page.map(m => m.id)), start = page[0].createdAt, end = page[page.length - 1].createdAt
  // Away for so long that messages in between are missing: start again from the newest.
  const touching = page.length < PAGE || old.items.some(m => ids.has(m.id))
  const before = touching ? old.items.filter(m => !ids.has(m.id) && m.createdAt < start) : []
  return { items: [...before, ...page, ...old.items.filter(m => !ids.has(m.id) && m.createdAt > end)], more: before.length ? old.more : page.length >= PAGE }
}
/** Someone is really looking at this page: it is on top and in use, not only open somewhere. */
const looking = () => !document.hidden && document.hasFocus()
/** The same message before and after the server has it, so it isn't drawn anew. */
const keyOf = (m: Message) => m.clientId ?? m.id
const typingWords = (names: string[]) => (names.length > 2 ? `${names.length} people are typing…` : names.length === 2 ? `${names[0]} and ${names[1]} are typing…` : `${names[0]} is typing…`)

const NOBODY: Mark[] = []
/** A message on its way, or one that wasn't sent. */
const fate = (p: Pending): Progress => (p.state === 'failed' ? { status: 'failed', show: true, why: p.why, retry: () => retry(p.clientId), drop: () => discard(p.clientId) } : { status: 'sending', show: true })

export default function Messages() {
  const { me } = useAuth()
  const { members, byId } = useDirectory()
  const [params, setParams] = useSearchParams()
  const loc = useLocation(), nav = useNavigate()
  const { data: convos, setData: setConvos, loading, error, reload } = useData<Conversation[]>('/conversations')
  // The list may first show what it held last time; unread counts are only trusted once it is fresh.
  const [fresh, setFresh] = useState(false)
  useEffect(() => { if (!loading) setFresh(true) }, [loading])

  // Wide screens show the list beside a chat. Phones show one at a time, so nothing is opened (or marked read) unasked.
  const phone = useMedia('(max-width: 760px)')
  // A chat read earlier opens in the first frame; the address follows.
  const known = kept.get<Record<string, Chat>>('chats'), first = !phone && !params.get('p') && convos?.length && known?.[convos[0].id] ? convos[0].id : null
  const activeId = params.get('c') ?? first, threadId = params.get('t')
  const active = convos?.find(c => c.id === activeId)
  const [chats, setChats] = useState<Record<string, Chat>>(() => kept.get('chats') ?? {}) // coming back shows the chat at once
  useEffect(() => kept.set('chats', chats), [chats])
  const [threads, setThreads] = useState<Record<string, Message[]>>({})
  const [parent, setParent] = useState<Message | null>(null) // only for a thread older than what is loaded
  const [failed, setFailed] = useState<string | null>(null)
  const [tries, setTries] = useState(0)
  const [marker, setMarker] = useState<string | null>(null)
  const [typing, setTyping] = useState<Record<string, Record<string, number>>>({}) // by chat, who and until when
  const [state, setState] = useState<{ chat: string; at: ChatState } | null>(null) // of the open chat
  const [info, setInfo] = useState<Message | null>(null)
  const outbox = useOutbox()
  const [newOpen, setNewOpen] = useState(false)
  const [details, setDetails] = useState(false)
  const [calling, setCalling] = useState<{ manual?: boolean; note?: string } | null>(() => (params.get('call') && params.get('c') ? {} : null))
  const [starting, setStarting] = useState(false)
  const came = useRef<string | null>(null) // the project link already dealt with
  const { run } = useAction()
  const confirm = useConfirm()
  const toast = useToast()
  const pane = useRef<HTMLElement>(null)
  const unsent = useRef(new Map<string, Unsent>())
  const seen = useRef(new Set<string>())
  const now = useRef({ convos, activeId }) // the latest, for things that happen later
  useLayoutEffect(() => { now.current = { convos, activeId } })
  useKeyboardRoom(phone && !!activeId)

  const title = useCallback((c: Conversation) => (c.kind === 'Direct' ? byId(c.otherMemberId)?.name || c.title || 'Someone' : c.title || 'Group chat'), [byId])
  const everywhere = (id: string, change: (m: Message) => Message) => {
    const each = (l: Message[]) => (l.some(x => x.id === id) ? l.map(x => (x.id === id ? change(x) : x)) : l)
    setChats(all => Object.fromEntries(Object.entries(all).map(([k, c]) => [k, { ...c, items: each(c.items) }])))
    setThreads(all => Object.fromEntries(Object.entries(all).map(([k, l]) => [k, each(l)])))
    setParent(p => (p?.id === id ? change(p) : p))
  }
  const count = useCallback((id: string, unread: number) => setConvos(l => (l?.some(c => c.id === id && c.unread !== unread) ? l.map(c => (c.id === id ? { ...c, unread } : c)) : l)), [setConvos])
  const quiet = useCallback((chat: string, who: string) => setTyping(t => { if (!t[chat]?.[who]) return t; const rest = { ...t[chat] }; delete rest[who]; return { ...t, [chat]: rest } }), [])

  /** What has been read is told once, for messages that were on the screen of a window in use. `held`: marked unread, so it stays so until the chat is opened again. */
  const read = useRef<{ chat: string | null; at: number; held: boolean; end: boolean; busy: boolean; next: (() => void) | null }>({ chat: null, at: 0, held: false, end: false, busy: false, next: null })
  const looked = (id: string, end: boolean) => {
    const r0 = read.current
    r0.end = end
    if (!activeId || r0.chat !== activeId || r0.held || !looking()) return
    const items = chats[activeId]?.items ?? [], i = items.findIndex(m => keyOf(m) === id)
    let k = i; while (k >= 0 && items[k].authorMemberId === me?.memberId) k--
    const at = k >= 0 ? Date.parse(items[k].createdAt) : 0
    // Replies in threads count as unread too, and are read with the end of the chat.
    if (i < 0 || (at <= r0.at && !(end && convos?.find(c => c.id === activeId)?.unread))) return
    const chat = activeId, messageId = items[i].id, go = () => {
      r0.busy = true
      post<{ unread: number }>(`/conversations/${chat}/read`, { messageId }).then(r => { count(chat, r.unread); dispatchEvent(new Event('pt:unread')) }, () => { if (r0.chat === chat) r0.at = 0 })
        .finally(() => { r0.busy = false; const n = r0.next; r0.next = null; n?.() })
    }
    r0.at = Math.max(at, r0.at)
    if (r0.busy) r0.next = go; else go()
  }

  /** One new message, from the live connection or from sending it here. Whichever comes first counts, once. */
  const arrive = (m: Message) => {
    if (seen.current.has(m.id)) return
    seen.current.add(m.id)
    const here = m.conversationId === activeId, mine = m.authorMemberId === me?.memberId, away = !looking()
    if (!mine) quiet(m.conversationId, m.authorMemberId)
    if (m.parentMessageId) {
      const p = m.parentMessageId
      everywhere(p, x => ({ ...x, replyCount: x.replyCount + 1, lastReplyAt: m.createdAt, repliers: x.repliers.includes(m.authorMemberId) ? x.repliers : [...x.repliers, m.authorMemberId] }))
      setThreads(t => (t[p] && !t[p].some(x => x.id === m.id) ? { ...t, [p]: [...t[p], m] } : t))
    } else setChats(all => { const c = all[m.conversationId]; return c && !c.items.some(x => x.id === m.id) ? { ...all, [m.conversationId]: { ...c, items: [...c.items, m] } } : all })
    if (here && !mine && away) setMarker(old => old ?? m.id)
    const watching = here && !away && read.current.end && !read.current.held // it will be read in a moment
    setConvos(list => list?.map(c => (c.id !== m.conversationId ? c : { ...c, unread: mine || watching ? c.unread : c.unread + 1,
      ...(m.parentMessageId ? {} : { preview: `${firstName(byId(m.authorMemberId)?.name) || 'Someone'}: ${summary(m)}`, lastAt: m.createdAt }) })).sort((a, b) => b.lastAt.localeCompare(a.lastAt)) ?? null)
    if (!mine && !here) dispatchEvent(new Event('pt:unread'))
  }

  /** One press: the meeting is made, this person's new tab goes to it, and everyone else gets Join. */
  const begin = async (id: string, tab: Window | null) => {
    setStarting(true); setCalling(null)
    try {
      const m = await post<Message>(`/conversations/${id}/call`, {})
      if (!sendTab(tab, m.callUrl!)) toast('Your call is ready.', false, { label: 'Join', onClick: () => { window.open(m.callUrl!, '_blank', 'noopener') } })
      answered(m.id); arrive(m); post('/presence/call', { on: true }).catch(() => {})
    } catch (e) {
      tab?.close()
      if (e instanceof ApiError && e.code === 'MEET_CONNECT') setCalling({ manual: true, note: e.message.startsWith('Google') ? e.message : undefined })
      else toast(e instanceof ApiError ? e.message : 'Network problem. Check your connection.', true)
    } finally { setStarting(false) }
  }
  const beginNow = useRef(begin)
  useLayoutEffect(() => { beginNow.current = begin })
  useEffect(() => { loadMeet().catch(() => {}) }, [])

  const { hub, version } = useChatHub({
    onMessage: arrive,
    onDeleted: id => { everywhere(id, x => ({ ...x, deleted: true, body: '', sticker: null, callUrl: null, attachments: [], reactions: [] })); reload() },
    onChanged: m => everywhere(m.id, x => ({ ...x, body: m.body, editedAt: m.editedAt, attachments: m.attachments })),
    onReactions: (id, reactions) => everywhere(id, x => ({ ...x, reactions })),
    onTyping: (chat, who) => { const until = Date.now() + 4000; setTyping(t => ({ ...t, [chat]: { ...t[chat], [who]: until } })); setTimeout(() => setTyping(t => (t[chat]?.[who] === until ? { ...t, [chat]: Object.fromEntries(Object.entries(t[chat]).filter(([w]) => w !== who)) } : t)), 4000) },
    onReceipts: (chat, people) => setState(s => (s?.chat === chat ? { chat, at: { ...s.at, people: merge(s.at.people, people) } } : s)),
  })
  // What was sent from here comes back through the outbox, also when it took a few tries.
  const arrived = useRef(arrive)
  useLayoutEffect(() => { arrived.current = arrive })
  useEffect(() => onSent(m => { arrived.current(m); suggest() }), [])
  // Listen to every chat, so the list stays right too. The open one is joined last: typing goes to that one.
  const ids = useMemo(() => (convos ?? []).map(c => c.id).sort().join(), [convos])
  useEffect(() => {
    if (!hub || !ids) return
    let live = true
    void (async () => {
      for (const id of ids.split(',')) { if (!live) return; if (id !== now.current.activeId) await hub.invoke('Join', id).catch(() => {}) }
      if (live && now.current.activeId) await hub.invoke('Join', now.current.activeId).catch(() => {})
    })()
    return () => { live = false }
  }, [hub, version, ids])
  useEffect(() => { if (hub && activeId) hub.invoke('Join', activeId).catch(() => {}) }, [hub, version, activeId])
  // New chats, and anything missed while this tab was in the background.
  useEffect(() => {
    const look = () => { if (!document.hidden) reload() }
    const every = setInterval(() => { if (!document.hidden) reload() }, 60_000)
    document.addEventListener('visibilitychange', look)
    return () => { clearInterval(every); document.removeEventListener('visibilitychange', look) }
  }, [reload])

  /* ---------- Which chat is open lives in the address: ?c=<chat>&t=<thread> ---------- */
  const projectId = params.get('p')
  useEffect(() => {
    if (!convos) return
    // "Call team" and "Open chat" on a project come here as ?p=<project>.
    if (projectId) {
      const c = convos.find(x => x.projectId === projectId)
      if (!c && !fresh) return
      if (came.current === projectId) return
      came.current = projectId
      if (!c) toast("You're not in a chat for that project.")
      else if (params.get('call')) { const press = takePress(); if (press) void beginNow.current(c.id, press.tab); else setCalling({}) }
      setParams(c ? { c: c.id } : {}, { replace: true })
    } else if (!params.get('c') && !phone && convos.length && (fresh || first)) setParams({ c: convos[0].id }, { replace: true })
  }, [projectId, convos, fresh, first, phone, params, setParams, toast])
  const openChat = useCallback((id: string) => { if (id !== now.current.activeId) setParams({ c: id }, { state: { list: true } }) }, [setParams])
  const toList = () => { if ((loc.state as { list?: boolean } | null)?.list) nav(-1); else setParams({}, { replace: true }) }
  const openThread = (m: Message) => setParams({ c: activeId!, t: m.id }, { state: { ...(loc.state as object | null), thread: true } })
  const closeThread = () => { if ((loc.state as { thread?: boolean } | null)?.thread) nav(-1); else setParams({ c: activeId! }, { replace: true }) }

  useEffect(() => {
    if (!activeId || !fresh) return
    let live = true
    const unread = now.current.convos?.find(c => c.id === activeId)?.unread ?? 0
    // Enough to reach the first unread one, unless there are hundreds: then the way there loads the rest.
    const take = Math.min(200, Math.max(PAGE, unread + 15))
    setFailed(null)
    // Asked together, and before anything here counts as read: this says exactly where "New" goes.
    Promise.all([get<Message[]>(`/conversations/${activeId}/messages?take=${take}`), get<ChatState>(`/conversations/${activeId}/receipts`)]).then(([page, at]) => {
      if (!live) return
      setChats(all => ({ ...all, [activeId]: join(all[activeId], page) }))
      setState({ chat: activeId, at })
      if (at.firstUnread) setMarker(at.firstUnread.id)
      const r0 = read.current
      if (r0.chat !== activeId) Object.assign(r0, { chat: activeId, held: false })
      r0.at = Date.parse(at.lastReadAt)
      count(activeId, at.unread)
    }).catch(e => { if (live) setFailed(e instanceof ApiError ? e.message : 'Network problem. Check your connection.') })
    return () => { live = false }
  }, [activeId, fresh, version, tries, count])
  useEffect(() => () => { setMarker(null); setDetails(false); setInfo(null); setState(null); Object.assign(read.current, { chat: null, held: false, end: false }) }, [activeId])

  const older = useRef<Promise<boolean> | null>(null)
  const held = useRef(chats)
  useLayoutEffect(() => { held.current = chats })
  /** False when there is nothing older. */
  const loadOlder = (take = PAGE) => {
    const id = activeId, c = id ? held.current[id] : undefined
    if (!id || !c?.more || !c.items.length) return Promise.resolve(false)
    older.current ??= get<Message[]>(`/conversations/${id}/messages?before=${encodeURIComponent(c.items[0].createdAt)}&take=${take}`)
      .then(page => {
        setChats(all => { const x = all[id]; const had = new Set(x.items.map(m => m.id)); return (held.current = { ...all, [id]: { items: [...page.filter(m => !had.has(m.id)), ...x.items], more: page.length >= take } }) })
        return page.length > 0
      }).catch(() => false).finally(() => { older.current = null })
    return older.current
  }
  /** Brings in what is needed to show the first unread message. */
  const loadUnread = async () => {
    const id = activeId!, has = () => held.current[id]?.items.some(m => m.id === marker)
    for (let n = 0; n < 25 && !has(); n++) { if (!await loadOlder(200)) break; await new Promise(r => setTimeout(r, 0)) }
  }
  useEffect(() => {
    if (!threadId) return
    let live = true
    get<{ parent: Message; replies: Message[] }>(`/messages/${threadId}/thread`).then(r => {
      if (!live) return
      setThreads(t => ({ ...t, [threadId]: r.replies })); setParent(r.parent)
    }).catch(() => { if (live) { toast("That thread isn't here any more.", true); setParams(p => { p.delete('t'); return p }, { replace: true }) } })
    return () => { live = false }
  }, [threadId, version, setParams, toast])

  /* ---------- Actions ---------- */
  const send = async (out: Outgoing, parentMessageId?: string) => {
    const to = activeId!
    // With files it goes out by itself once they are up, whatever page is open by then.
    if (out.files.length) { sendFiles({ chat: to, thread: parentMessageId }, active ? title(active) : 'chat', out.body, out.files); setMarker(null); read.current.held = false; return true }
    // It shows in the chat at once, on its way, and stays there with "Try again" if it fails.
    sendOut({ author: me!.memberId, chat: to, parentId: parentMessageId, body: out.body, sticker: out.sticker, attachments: [] })
    setMarker(null); read.current.held = false
    return true
  }
  const news = useRef({ sent: arrive as (m: Message) => void, file: (_: FileNews) => {} })
  useLayoutEffect(() => { news.current = { sent: m => { arrive(m); suggest() }, file: n => { if (n.messageId) everywhere(n.messageId, x => ({ ...x, attachments: x.attachments.map(f => (f.id === n.file.id ? n.file : f)) })) } } })
  useEffect(() => {
    const sent = (e: Event) => news.current.sent((e as CustomEvent<Message>).detail), file = (e: Event) => news.current.file((e as CustomEvent<FileNews>).detail)
    addEventListener('pt:sent', sent); addEventListener('pt:file', file)
    return () => { removeEventListener('pt:sent', sent); removeEventListener('pt:file', file) }
  }, [])
  const markUnread = (messageId?: string) => run(async () => {
    const chat = activeId!, r = await post<{ unread: number }>(`/conversations/${chat}/unread`, { messageId })
    read.current.held = true; read.current.at = 0
    if (messageId) setMarker(messageId)
    count(chat, r.unread); setDetails(false); dispatchEvent(new Event('pt:unread'))
    if (phone) toList()
  }, 'Marked as unread.')
  const actions: MessageActions = {
    react: (m, emoji) => { run(async () => { const reactions = await post<Reaction[]>(`/messages/${m.id}/reactions`, { emoji }); everywhere(m.id, x => ({ ...x, reactions })) }) },
    edit: (m, body) => run(async () => { const n = await patch<Message>(`/messages/${m.id}`, { body }); everywhere(m.id, x => ({ ...x, body: n.body, editedAt: n.editedAt })); return true }),
    remove: async m => {
      if (!await confirm({ title: 'Delete this message?', body: 'It goes away for everyone, and its files are erased too.', confirm: 'Delete', danger: true })) return
      run(async () => { await del(`/messages/${m.id}`); everywhere(m.id, x => ({ ...x, deleted: true, body: '', sticker: null, callUrl: null, attachments: [], reactions: [] })) })
    },
  }
  const direct = (memberId: string) => run(async () => {
    const had = convos?.find(c => c.kind === 'Direct' && c.otherMemberId === memberId)
    const id = had?.id ?? (await post<{ id: string }>('/conversations/direct', { memberId })).id
    if (!had) setConvos(await get<Conversation[]>('/conversations'))
    setNewOpen(false); setDetails(false); openChat(id)
  })

  const endAsk = () => { setCalling(null); if (params.get('call') && activeId) setParams({ c: activeId }, { replace: true }) }
  const chat = activeId ? chats[activeId] : undefined
  const marks = state?.chat === activeId ? state!.at.people : NOBODY
  // Messages on their way stand after the ones that are here.
  const waiting = useMemo(() => outbox.filter(p => p.chat === activeId && p.author === me?.memberId), [outbox, activeId, me?.memberId])
  const going = (list: Message[], parentId?: string) => { const here = new Set(list.map(m => m.clientId)); return waiting.filter(p => p.parentId === parentId && !here.has(p.clientId)) }
  const outgoing = chat ? going(chat.items) : [], shown = chat ? [...chat.items, ...outgoing.map(asMessage)] : []
  const typers = (id: string | null) => Object.keys((id && typing[id]) || {}).filter(w => w !== me?.memberId).map(w => firstName(byId(w)?.name) || 'Someone')
  const newest = shown.findLast(m => m.authorMemberId === me?.memberId && !m.deleted)
  const progress = (m: Message, i: number): Progress | undefined => {
    if (m.authorMemberId !== me?.memberId || m.deleted) return
    const p = outgoing.find(x => x.clientId === m.id)
    if (p) return fate(p)
    if (state?.chat !== activeId) return { status: 'sent', show: false }
    const next = shown[i + 1], status = statusOf(m, marks)
    // At the end of a run. A group also says how many have seen the newest one.
    const saw = active?.kind !== 'Direct' && m === newest && marks.length ? seenBy(m, marks) : null, got = saw ? deliveredTo(m, marks) : 0
    return { status, show: !next || marker === next.id || !follows(next, m), line: saw ? { people: saw, text: saw.length ? (saw.length === marks.length && saw.length > 1 ? 'Seen by everyone' : `Seen by ${saw.length}`) : got === marks.length ? 'Delivered' : got ? `Delivered to ${got}` : 'Sent' } : undefined }
  }
  const others = members.filter(m => m.id !== me?.memberId && m.status === 'Active')
  const threadTop = threadId ? chat?.items.find(m => m.id === threadId) ?? (parent?.id === threadId ? parent : null) : null
  const none = convos?.length === 0
  return (
    <Page chatting={phone && !!activeId} title="Messages" actions={<button className="btn light" onClick={() => setNewOpen(true)}><Icon name="plus" />New message</button>}>
      {!convos && error ? <div className="msgr-none"><ErrorState error={error} retry={reload} /></div> : none ? <div className="msgr-none">
        <Empty title="No conversations yet" action={<button className="btn" onClick={() => setNewOpen(true)}>Message someone</button>}>Every project gets its own chat. You can also message anyone in your team directly.</Empty></div> : (
        <div className={'msgr' + (threadId ? ' with-thread' : '') + (phone && !activeId ? ' list-only' : ' fit')}>
          {(!phone || !activeId) && <ChatList typing={id => { const t = typers(id); return t.length ? typingWords(t) : '' }} convos={convos} activeId={activeId} title={title} people={others} onOpen={openChat} onDirect={direct} onNew={() => setNewOpen(true)} />}

          {(!phone || activeId) && <section ref={pane} className="chat-pane" aria-label="Messages">
            {convos && fresh && activeId && !active ? <Empty title="This chat isn't here" action={<button className="btn" onClick={() => setParams({}, { replace: true })}>See your chats</button>}>It may have been removed, or you are no longer part of it.</Empty> : <>
              <header className="pane-head">
                {phone && <button type="button" className="round-btn" aria-label="All chats" onClick={toList}><Icon name="left" size={20} /></button>}
                {active ? <>
                  <button type="button" className="pane-who" onClick={() => setDetails(true)} aria-label={`${title(active)}, chat details`} title={title(active)}>
                    <ChatFace c={active} name={title(active)} size={40} />
                    <span><h2>{title(active)}</h2><small className={typers(activeId).length ? 'is-typing' : ''} aria-live="polite">{typers(activeId).length ? typingWords(typers(activeId)) : active.kind === 'Direct' ? <PresenceLine id={active.otherMemberId}>{byId(active.otherMemberId)?.title || 'Direct message'}</PresenceLine> : `${active.memberIds.length} member${active.memberIds.length === 1 ? '' : 's'}`}</small></span></button>
                  {active.kind !== 'Direct' && <button type="button" className="pane-members" onClick={() => setDetails(true)} title="Members" aria-label="Members"><span className="avatars">{active.memberIds.slice(0, 4).map(id => <Avatar key={id} name={byId(id)?.name} color={byId(id)?.avatarColor} size={30} />)}</span>{active.memberIds.length > 4 && <span>+{active.memberIds.length - 4}</span>}</button>}
                  {can(me, 'calls.start') && <button type="button" className="btn small ghost pane-call" disabled={starting} onClick={() => { if (callReady()) void begin(active.id, openCallTab()); else setCalling({}) }} aria-label={`Call ${title(active)}`} title="Call"><VideoIcon /><span>Call</span></button>}
                </> : <span className="pane-who" aria-hidden="true"><i className="sk round" /><span><i className="sk line" /></span></span>}
              </header>
              {!chat ? failed ? <div className="msgs-wrap note"><p>{failed}</p><button className="btn small" onClick={() => setTries(t => t + 1)}>Try again</button></div> : <Waiting />
                : shown.length === 0 ? <div className="msgs-wrap note"><span className="hello" aria-hidden="true">👋</span><p>Say hello</p><span className="small muted">This is the start of the chat.</span></div>
                  : <Scroller key={'log' + activeId} label="Chat history" first={keyOf(shown[0])} last={keyOf(shown[shown.length - 1])} mine={shown[shown.length - 1].authorMemberId === me?.memberId} onTop={() => { void loadOlder() }}
                    onLook={looked} ready={state?.chat === activeId} jump={marker && state?.chat === activeId ? { id: marker, load: loadUnread } : null}>
                    {chat.more ? <div className="chat-start" aria-hidden="true"><i className="sk line" /></div> : null}
                    {shown.map((m, i) => { const p = shown[i - 1], day = dayOf(m.createdAt), newDay = !p || dayOf(p.createdAt) !== day; return <div key={keyOf(m)} data-mid={keyOf(m)}>
                      {newDay && <div className="day-sep"><span>{dayName(day)}</span></div>}
                      {marker === m.id && <div className="new-sep" data-new><span>New</span></div>}
                      <MessageItem m={m} on={{ ...actions, thread: openThread, info: setInfo, unread: x => { void markUnread(x.id) } }} sent={progress(m, i)} joined={!newDay && marker !== m.id && follows(m, p)} projectId={active?.projectId} last={i === shown.length - 1} /></div> })}
                  </Scroller>}
              {active?.kind === 'Direct' && <AwayLine id={active.otherMemberId} />}
              {activeId && <Composer key={'box' + activeId} place={`chat:${activeId}`} focus onSend={b => send(b)} onTyping={() => { hub?.invoke('Typing', activeId).catch(() => {}) }} dropRef={pane} placeholder={`Message ${active ? title(active) : ''}`}
                keep={{ get: () => unsent.current.get(activeId), set: x => { unsent.current.set(activeId, x) } }} />}
              <p className="pane-hint">Enter sends, Shift+Enter adds a line. Mention someone with @ and their first name. Drop files anywhere here.</p>
            </>}
          </section>}

          {threadId && activeId && <ThreadPane key={threadId} top={threadTop} replies={threads[threadId]} place={`chat:${activeId}:${threadId}`} waiting={going(threads[threadId] ?? [], threadId)} actions={actions} projectId={active?.projectId} chat={active ? title(active) : ''} onClose={closeThread} onSend={b => send(b, threadId)} me={me?.memberId} />}
        </div>
      )}
      {calling && active && <CallDialog title={title(active)} conversationId={active.id} manual={calling.manual} note={calling.note} onStart={() => { void begin(active.id, openCallTab()); if (params.get('call')) setParams({ c: active.id }, { replace: true }) }} onSent={m => { arrive(m); endAsk() }} onClose={endAsk} />}
      {info && <MessageInfo m={info} marks={marks} direct={active?.kind === 'Direct'} onClose={() => setInfo(null)} />}
      {details && active && <Details onUnread={chat?.items.some(m => m.authorMemberId !== me?.memberId && !m.deleted) ? () => { void markUnread() } : undefined} c={active} name={title(active)} onClose={() => setDetails(false)} onDirect={direct} />}
      {newOpen && <NewMessage people={others} onClose={() => setNewOpen(false)} onPick={direct} />}
    </Page>
  )
}

/* ---------------- The list ---------------- */
function ChatFace({ c, name, size }: { c: Conversation; name: string; size: number }) {
  const { byId } = useDirectory()
  if (c.kind === 'Direct') return <Face id={c.otherMemberId} name={name} color={byId(c.otherMemberId)?.avatarColor} size={size} />
  return <span className="chat-face" aria-hidden="true" style={{ width: size, height: size, background: c.color ?? (c.projectId ? 'var(--lavender)' : '#e6e6e0') }}>{c.projectId ? '#' : <GroupIcon s={Math.round(size * .52)} />}</span>
}

function ChatList({ typing, convos, activeId, title, people, onOpen, onDirect, onNew }: { typing: (id: string) => string; convos: Conversation[] | null; activeId: string | null; title: (c: Conversation) => string; people: Member[]; onOpen: (id: string) => void; onDirect: (memberId: string) => void; onNew: () => void }) {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const [q, setQ] = useState('')
  const [shut, setShut] = useState<string[]>(() => { try { return JSON.parse(localStorage.getItem('pt:chats-shut') ?? '[]') } catch { return [] } })
  const box = useRef<HTMLElement>(null)
  const toggle = (k: string) => setShut(s => { const n = s.includes(k) ? s.filter(x => x !== k) : [...s, k]; try { localStorage.setItem('pt:chats-shut', JSON.stringify(n)) } catch { /* for this visit only */ } return n })
  const find = q.trim().toLowerCase()
  const shown = (convos ?? []).filter(c => !find || title(c).toLowerCase().includes(find))
  const known = new Set((convos ?? []).filter(c => c.kind === 'Direct').map(c => c.otherMemberId))
  const strangers = find ? people.filter(m => !known.has(m.id) && m.name.toLowerCase().includes(find)) : []
  const [sizes, setSizes] = useState<Record<string, number>>({})
  const parts = ([['projects', 'Projects', shown.filter(c => c.kind === 'Project' && c.projectId)], ['groups', 'Groups', shown.filter(c => c.kind === 'Project' && !c.projectId)], ['direct', 'Direct', shown.filter(c => c.kind === 'Direct')]] as const)
    .filter(([k, , l]) => l.length > 0 || (k === 'direct' && !find))
  // In a direct chat the name is already above, so only "You" needs saying.
  const preview = (c: Conversation) => {
    if (!c.preview) return 'No messages yet'
    if (c.kind !== 'Direct') return c.preview
    const them = `${firstName(byId(c.otherMemberId)?.name)}: `, you = `${firstName(me?.name)}: `
    return c.preview.startsWith(them) ? c.preview.slice(them.length) : c.preview.startsWith(you) ? 'You: ' + c.preview.slice(you.length) : c.preview
  }
  const key = (e: KeyboardEvent) => {
    if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return
    const all = [...box.current!.querySelectorAll<HTMLElement>('.convo')], i = all.indexOf(document.activeElement as HTMLElement)
    e.preventDefault()
    if (e.key === 'ArrowUp' && i <= 0) box.current!.querySelector('input')?.focus()
    else all[e.key === 'ArrowDown' ? Math.min(i + 1, all.length - 1) : i - 1]?.focus()
  }
  return (
    <nav ref={box} className="chat-list" aria-label="Conversations" onKeyDown={key}>
      <label className="chat-find"><Icon name="search" size={17} /><input value={q} placeholder="Search chats and people" aria-label="Search chats and people" onChange={e => setQ(e.target.value)}
        onKeyDown={e => { if (e.key === 'Escape') setQ(''); if (e.key === 'Enter') { if (shown[0]) { onOpen(shown[0].id); setQ('') } else if (strangers[0]) { onDirect(strangers[0].id); setQ('') } } }} />
        {q && <button type="button" aria-label="Clear search" onClick={() => setQ('')}><Icon name="x" size={15} /></button>}</label>
      <div className="chat-scroll">
        {!convos ? <div aria-busy="true" aria-label="Loading">{[0, 1, 2, 3, 4].map(i => <div key={i} className="convo-wait"><i className="sk round" /><span><i className="sk line" /><i className="sk line thin" /></span></div>)}</div> : <>
          {parts.map(([k, name, list]) => { const closed = !find && shut.includes(k), unread = list.reduce((n, c) => n + c.unread, 0); return <section key={k} aria-label={name}>
            <div className="chat-part"><button type="button" aria-expanded={!closed} onClick={() => toggle(k)}><Icon name="down" size={14} />{name}{list.length > 0 && <span>{list.length}</span>}{closed && unread > 0 && <b className="count">{unread}</b>}</button>
              {k === 'direct' && <button type="button" className="chat-add" aria-label="Message someone" title="Message someone" onClick={onNew}><Icon name="plus" size={16} /></button>}</div>
            {!closed && list.filter((c, i) => i < (sizes[k] ?? 40) || c.id === activeId).map(c => (
              <button key={c.id} type="button" className={'convo' + (c.id === activeId ? ' on' : '') + (c.unread ? ' unread' : '')} onClick={() => { onOpen(c.id); setQ('') }} aria-current={c.id === activeId || undefined} title={title(c)}>
                <ChatFace c={c} name={title(c)} size={42} />
                <span className="convo-text"><span><b>{title(c)}</b>{c.preview && <time>{when(c.lastAt)}</time>}</span>
                  <span><small className={typing(c.id) ? 'is-typing' : ''}>{typing(c.id) || preview(c)}</small>{c.unread > 0 && <span className="count" aria-label={`${c.unread} unread`}>{c.unread > 99 ? '99+' : c.unread}</span>}</span></span>
              </button>))}
            {!closed && <ShowMore what={`${name.toLowerCase()} chats`} left={list.length - (sizes[k] ?? 40)} step={40} onMore={() => setSizes(o => ({ ...o, [k]: (o[k] ?? 40) + 40 }))} />}
            {!closed && k === 'direct' && !list.length && <p className="small muted chat-hint">Message anyone in your team, one to one.</p>}
          </section> })}
          {strangers.length > 0 && <section aria-label="People"><div className="chat-part"><span>People</span></div>
            {strangers.map(m => <button key={m.id} type="button" className="convo" onClick={() => { onDirect(m.id); setQ('') }}><Face id={m.id} name={m.name} color={m.avatarColor} size={42} /><span className="convo-text"><span><b>{m.name}</b></span><span><small>{m.title || m.role}</small></span></span></button>)}</section>}
          {find && !shown.length && !strangers.length && <p className="small muted chat-hint">No chat or person matches “{q.trim()}”.</p>}
        </>}
      </div>
    </nav>
  )
}

/* ---------------- Panes and popups ---------------- */
const Waiting = () => <div className="msgs-wrap waiting" aria-busy="true" aria-label="Loading">{[52, 34, 66, 40].map((w, i) => <div key={i} className="convo-wait"><i className="sk round" /><span><i className="sk line thin" /><i className="sk line" style={{ width: `${w}%` }} /></span></div>)}</div>

function ThreadPane({ place, waiting, top, replies: arrived, actions, projectId, chat, me, onClose, onSend }: { place: string; waiting: Pending[]; top: Message | null; replies?: Message[]; actions: MessageActions; projectId?: string | null; chat: string; me?: string; onClose: () => void; onSend: (m: Outgoing) => Promise<boolean> }) {
  const pane = useRef<HTMLElement>(null)
  const replies = arrived && [...arrived, ...waiting.map(asMessage)]
  const fateOf = (r: Message) => { const p = waiting.find(x => x.clientId === r.id); return p && fate(p) }
  return (
    <section ref={pane} className="chat-pane thread-side" aria-label="Thread" onKeyDown={e => { if (e.key === 'Escape' && !e.defaultPrevented && pane.current?.contains(e.target as Node)) onClose() }}>
      <header className="pane-head"><div className="pane-who"><span><h2>Thread</h2><small>{chat}</small></span></div>
        <button type="button" className="round-btn" onClick={onClose} aria-label="Close thread"><Icon name="x" /></button></header>
      {!top || !replies ? <Waiting /> : <Scroller label="Replies" first={replies[0] && keyOf(replies[0])} last={replies.length ? keyOf(replies[replies.length - 1]) : undefined} mine={replies[replies.length - 1]?.authorMemberId === me}>
        <MessageItem m={top} on={actions} projectId={projectId} last={!replies.length} />
        <div className="day-sep left"><span>{arrived!.length ? `${arrived!.length} repl${arrived!.length === 1 ? 'y' : 'ies'}` : 'No replies yet'}</span></div>
        {replies.map((r, i) => <MessageItem key={keyOf(r)} m={r} on={actions} sent={fateOf(r)} joined={follows(r, replies[i - 1])} projectId={projectId} last={i === replies.length - 1} />)}
      </Scroller>}
      <Composer place={place} focus onSend={onSend} dropRef={pane} placeholder="Reply in thread" />
    </section>
  )
}

function Details({ c, name, onClose, onDirect, onUnread }: { onUnread?: () => void; c: Conversation; name: string; onClose: () => void; onDirect: (memberId: string) => void }) {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const people = c.memberIds.map(byId).filter((m): m is Member => !!m).sort((a, b) => a.name.localeCompare(b.name))
  const other = byId(c.otherMemberId)
  const { data: meet, reload } = useData<MeetState>('/meet')
  const { run, busy } = useAction()
  const row = (m: Member, action?: ReactNode) => <div key={m.id} className="person-line"><Face id={m.id} name={m.name} color={m.avatarColor} size={38} /><span><b>{m.name}{m.id === me?.memberId && ' (you)'}</b><small>{m.status === 'Removed' ? 'Left the team' : m.title || m.role}</small></span>{action}</div>
  return (
    <Modal title={name} size="small" onClose={onClose}>
      <Link className="btn ghost" to={`/files?chat=${c.id}`}><Icon name="clip" />Files in this chat</Link>
      {c.kind === 'Direct' ? <>{other && row(other)}{other && <Link className="btn ghost" to={`/tasks?assignee=${other.id}`}>See their tasks</Link>}</> : <>
        {c.projectId && <Link className="btn ghost" to={`/tasks?project=${c.projectId}`}><Icon name="folder" />Open the project</Link>}
        <div><h3 className="details-h">{people.length} member{people.length === 1 ? '' : 's'}</h3>
          {people.map(m => row(m, m.id !== me?.memberId && m.status === 'Active' && <button type="button" className="round-btn" aria-label={`Message ${m.name}`} title={`Message ${m.name}`} onClick={() => onDirect(m.id)}><Icon name="chat" size={17} /></button>))}</div></>}
      {onUnread && <button type="button" className="btn ghost" onClick={onUnread}><Icon name="chat" />Mark as unread</button>}
      {meet?.connected && <p className="small muted s-flat">Your calls use your own Google account. <button type="button" className="link-btn" disabled={busy} onClick={() => run(async () => { await del('/meet'); await loadMeet(); reload() }, 'Google disconnected.')}>Disconnect</button></p>}
      <p className="small muted details-note"><Icon name="lock" size={15} />Messages and files are encrypted when stored.</p>
    </Modal>
  )
}

function NewMessage({ people, onClose, onPick }: { people: Member[]; onClose: () => void; onPick: (id: string) => void }) {
  const [q, setQ] = useState('')
  const [at, setAt] = useState(0)
  const list = useRef<HTMLDivElement>(null)
  const found = matches(people, q, m => `${m.name} ${m.title}`), shown = found.slice(0, 60)
  useEffect(() => { list.current?.children[at]?.scrollIntoView({ block: 'nearest' }) }, [at])
  return (
    <Modal title="New message" size="small" onClose={onClose}>
      {!people.length ? <p className="muted" style={{ margin: 0 }}>No one else has joined yet. <Link to="/settings/team">Invite your team</Link>.</p> : <>
        <label className="chat-find"><Icon name="search" size={17} /><input autoFocus value={q} placeholder="Search people" aria-label="Search people" onChange={e => { setQ(e.target.value); setAt(0) }} onKeyDown={e => {
          if (e.key === 'ArrowDown') { e.preventDefault(); setAt(i => Math.min(i + 1, shown.length - 1)) }
          if (e.key === 'ArrowUp') { e.preventDefault(); setAt(i => Math.max(i - 1, 0)) }
          if (e.key === 'Enter' && shown[at]) { e.preventDefault(); onPick(shown[at].id) }
        }} /></label>
        <div ref={list} className="people-list">
          {shown.map((m, i) => <button key={m.id} type="button" className={'person-line' + (i === at ? ' at' : '')} onMouseMove={() => setAt(i)} onClick={() => onPick(m.id)}><Face id={m.id} name={m.name} color={m.avatarColor} size={38} /><span><b>{m.name}</b><small>{m.title || m.role}</small></span></button>)}
          {found.length > shown.length && <p className="muted small">{found.length - shown.length} more. Keep typing to narrow them down.</p>}
          {!shown.length && <p className="muted small">No one matches “{q.trim()}”.</p>}
        </div></>}
    </Modal>
  )
}

/** Google sends people back here after they allow Meet links: someone for their own calls, or the product's owner for everybody's. */
export function MeetConnected() {
  const [params] = useSearchParams()
  const nav = useNavigate()
  const { run } = useAction()
  const once = useRef(false)
  useEffect(() => {
    if (once.current) return
    once.current = true
    let back = '/messages'
    try { back = sessionStorage.getItem('pt:after-meet') ?? back; sessionStorage.removeItem('pt:after-meet') } catch { /* fall back to Messages */ }
    if (!back.startsWith('/messages')) back = '/messages'
    const code = params.get('code'), state = params.get('state')
    const host = !!state?.startsWith('host-')
    if (host) back = '/admin/controls'
    if (!code || !state) { nav(back, { replace: true }); return }
    run(() => post(host ? '/platform/meet/connect' : '/meet/connect', { code, state }), 'Google connected. One press starts a call now.').finally(() => nav(back, { replace: true }))
  }, [params, nav, run])
  return <Page back={{ to: '/messages', label: 'Messages' }} title="Connecting Google…"><Loading rows={1} /></Page>
}

/** Older notifications linked to /messages/<id>. */
export function OldChatLink() { const { id } = useParams(); return <Navigate to={`/messages?c=${id}`} replace /> }
