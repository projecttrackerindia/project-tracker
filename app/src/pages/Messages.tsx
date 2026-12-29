import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type KeyboardEvent } from 'react'
import { Navigate, useLocation, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { ApiError, del, get, patch, post, put } from '../api'
import { Composer, type Outgoing, type Unsent } from '../chat/Composer'
import { useChatHub, useKeyboardRoom, useMedia } from '../chat/live'
import { MessageItem, type MessageActions, type Progress } from '../chat/MessageItem'
import { answered, callReady, loadMeet, openCallTab, sendTab, takePress } from '../chat/calls'
import { draft, draftsOf, setDraft, threadKey, useDrafts } from '../chat/drafts'
import { ForwardDialog } from '../chat/Forward'
import { Details, NewMessage } from '../chat/People'
import { PinBar } from '../chat/Pins'
import { quoteOf } from '../chat/Quote'
import { type Find, FindFilters, type Hit, Hits, NO_FIND, type Results, useMessageSearch } from '../chat/Search'
import { CallDialog, GroupIcon, VideoIcon } from '../chat/parts'
import { asMessage, discard, onSent, type Pending, retry, send as sendOut, useOutbox } from '../chat/outbox'
import { type ChatState, deliveredTo, type Mark, merge, MessageInfo, seenBy, statusOf, talkingIn } from '../chat/receipts'
import { Scroller } from '../chat/Scroller'
import { send as sendFiles } from '../files/store'
import { dayName, dayOf, follows, when } from '../chat/text'
import { useConfirm } from '../controls'
import { can, firstName, kept, useAction, useAuth, useData, useDirectory, useToast } from '../lib'
import { ShowMore } from '../lists'
import { Page } from '../Shell'
import { suggest } from '../notify'
import { AwayLine, Face, PresenceLine } from '../presence'
import { BlockedLine, isBlocked, loadBlocked, ReportDialog, useBlocked } from '../safety'
import type { Conversation, FileNews, Member, Message, Quote, Reaction } from '../types'
import { Avatar, Empty, ErrorState, Icon, Loading } from '../ui'

const PAGE = 50
/** `newer`: a stretch from the past is open, with later messages below it. `view` goes up when what is shown is replaced as a whole. */
interface Chat { items: Message[]; more: boolean; newer?: boolean; view?: number }
const AROUND = 60
const summary = (m: Message) => (m.body || (m.callUrl ? 'started a call' : m.sticker ? 'sent a sticker' : m.attachments.length ? 'sent a file' : '')).slice(0, 80)
/** Puts a fresh page of the newest messages together with what was already loaded. */
function join(old: Chat | undefined, page: Message[]): Chat {
  if (!old?.items.length || !page.length) return { items: page, more: page.length >= PAGE }
  const ids = new Set(page.map(m => m.id)), start = page[0].createdAt, end = page[page.length - 1].createdAt
  // Away for so long that messages in between are missing: start again from the newest.
  const touching = page.length < PAGE || old.items.some(m => ids.has(m.id))
  const before = touching ? old.items.filter(m => !ids.has(m.id) && m.createdAt < start) : []
  return { ...old, items: [...before, ...page, ...old.items.filter(m => !ids.has(m.id) && m.createdAt > end)], more: before.length ? old.more : page.length >= PAGE }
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
  // ?m=<message>: one that was looked for, in the chat or in its open thread. Every visit to such an address goes there again.
  const wanted = params.get('m'), at = threadId ? null : wanted
  if (me) draftsOf(me.memberId)
  const active = convos?.find(c => c.id === activeId)
  const [chats, setChats] = useState<Record<string, Chat>>(() => kept.get('chats') ?? {}) // coming back shows the chat at once
  useEffect(() => kept.set('chats', chats), [chats])
  const [threads, setThreads] = useState<Record<string, Message[]>>({})
  const [readers, setReaders] = useState<Record<string, Mark[]>>({}) // how far people are in a thread
  const [parent, setParent] = useState<Message | null>(null) // only for a thread older than what is loaded
  const [failed, setFailed] = useState<string | null>(null)
  const [tries, setTries] = useState(0)
  const [marker, setMarker] = useState<string | null>(null)
  const [typing, setTyping] = useState<Record<string, Record<string, number>>>({}) // by chat, who and until when
  const [state, setState] = useState<{ chat: string; at: ChatState } | null>(null) // of the open chat
  const [info, setInfo] = useState<Message | null>(null)
  const [passing, setPassing] = useState<Message | null>(null)
  const [pinTick, setPinTick] = useState(0)
  const [quotes, setQuotes] = useState<Record<string, Quote | undefined>>({})
  const [find, setFind] = useState<Find>(NO_FIND)
  const [findNow, setFindNow] = useState(false) // the search box should get the cursor, once
  const results = useMessageSearch(find)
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
  const now = useRef({ convos, activeId, at }) // the latest, for things that happen later
  useLayoutEffect(() => { now.current = { convos, activeId, at } })
  const held = useRef(chats)
  useLayoutEffect(() => { held.current = chats })
  const skipped = useRef(false) // something arrived while a stretch from the past was open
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
    end &&= !chats[activeId ?? '']?.newer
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
    } else if (held.current[m.conversationId]?.newer) skipped.current = true
    else setChats(all => { const c = all[m.conversationId]; return c && !c.items.some(x => x.id === m.id) ? { ...all, [m.conversationId]: { ...c, items: [...c.items, m] } } : all })
    if (here && !mine && away) setMarker(old => old ?? m.id)
    const watching = here && !away && read.current.end && !read.current.held // it will be read in a moment
    setConvos(list => list?.map(c => (c.id !== m.conversationId ? c : { ...c, unread: mine || watching ? c.unread : c.unread + 1, mentioned: c.mentioned || (!mine && !watching && (!!m.mentionsAll || !!m.mentionIds?.includes(me?.memberId ?? ''))),
      ...(m.parentMessageId ? {} : { preview: isBlocked(m.authorMemberId) ? 'From someone you blocked' : `${firstName(byId(m.authorMemberId)?.name) || 'Someone'}: ${summary(m)}`, lastAt: m.createdAt }) })).sort((a, b) => b.lastAt.localeCompare(a.lastAt)) ?? null)
    if (!mine && !here) dispatchEvent(new Event('pt:unread'))
  }

  const pinnedNow = (chat: string, id: string, pinned: boolean) => {
    everywhere(id, x => ({ ...x, pinned })); setPinTick(t => t + 1); reload()
    if (pinned) setConvos(l => l?.map(c => (c.id === chat && !c.pins ? { ...c, pins: 1 } : c)) ?? null) // the strip is there at once; the number follows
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
    onDeleted: id => { everywhere(id, x => ({ ...x, deleted: true, body: '', sticker: null, callUrl: null, attachments: [], reactions: [], quote: null, forwarded: false, pinned: false })); reload() },
    onChanged: m => everywhere(m.id, x => ({ ...x, body: m.body, editedAt: m.editedAt, mentionIds: m.mentionIds, mentionsAll: m.mentionsAll, sharedTask: m.sharedTask, attachments: m.attachments })),
    onReactions: (id, reactions) => everywhere(id, x => ({ ...x, reactions })),
    onTyping: (chat, who) => { const until = Date.now() + 4000; setTyping(t => ({ ...t, [chat]: { ...t[chat], [who]: until } })); setTimeout(() => setTyping(t => (t[chat]?.[who] === until ? { ...t, [chat]: Object.fromEntries(Object.entries(t[chat]).filter(([w]) => w !== who)) } : t)), 4000) },
    onChats: () => { reload(); dispatchEvent(new Event('pt:unread')) },
    onPins: (chat, id, pinned) => pinnedNow(chat, id, pinned),
    onReceipts: (chat, people, thread) => thread ? setReaders(r => (r[thread] ? { ...r, [thread]: merge(r[thread], people) } : r)) : setState(s => (s?.chat === chat ? { chat, at: { ...s.at, people: merge(s.at.people, people) } } : s)),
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
  const openChat = useCallback((id: string) => { if (id !== now.current.activeId || now.current.at) setParams({ c: id }, { state: { list: true } }) }, [setParams])
  const toList = () => { if ((loc.state as { list?: boolean } | null)?.list) nav(-1); else setParams({}, { replace: true }) }
  const openThread = (m: Message) => setParams({ c: activeId!, t: m.id }, { state: { ...(loc.state as object | null), thread: true } })
  const closeThread = () => { if ((loc.state as { thread?: boolean } | null)?.thread) nav(-1); else setParams({ c: activeId! }, { replace: true }) }

  useEffect(() => {
    if (!activeId || !fresh) return
    let live = true
    const unread = now.current.convos?.find(c => c.id === activeId)?.unread ?? 0
    // Enough to reach the first unread one, unless there are hundreds: then the way there loads the rest.
    const take = Math.min(200, Math.max(PAGE, unread + 15)), was = held.current[activeId], aim = now.current.at
    // Going to a message further back brings its own stretch (below); one that is open stays while it is looked at.
    const past = !!aim && (!was?.items.some(m => m.id === aim) || !!was.newer)
    setFailed(null)
    // Asked together, and before anything here counts as read: this says exactly where "New" goes.
    Promise.all([past ? null : get<Message[]>(`/conversations/${activeId}/messages?take=${take}`), get<ChatState>(`/conversations/${activeId}/receipts`)]).then(([page, at]) => {
      if (!live) return
      if (page) setChats(all => ({ ...all, [activeId]: all[activeId]?.newer ? { ...join(undefined, page), view: (all[activeId].view ?? 0) + 1 } : join(all[activeId], page) }))
      setState({ chat: activeId, at })
      if (at.firstUnread) setMarker(at.firstUnread.id)
      const r0 = read.current
      if (r0.chat !== activeId) Object.assign(r0, { chat: activeId, held: false })
      r0.at = Date.parse(at.lastReadAt)
      count(activeId, at.unread)
    }).catch(e => { if (live) setFailed(e instanceof ApiError ? e.message : 'Network problem. Check your connection.') })
    return () => { live = false }
  }, [activeId, fresh, version, tries, count])
  // A message that isn't among those that are loaded: a stretch of the chat around it takes their place.
  useEffect(() => {
    if (!activeId || !fresh || !at || held.current[activeId]?.items.some(m => m.id === at)) return
    let live = true
    get<Message[]>(`/conversations/${activeId}/messages?around=${at}&take=${AROUND}`).then(page => {
      if (!live) return
      const i = page.findIndex(m => m.id === at)
      setChats(all => ({ ...all, [activeId]: { items: page, more: i >= AROUND / 2, newer: page.length - i - 1 >= AROUND / 2, view: (all[activeId]?.view ?? 0) + 1 } }))
    }).catch(() => { if (live) { toast("That message isn't here any more.", true); setParams({ c: activeId }, { replace: true }); setTries(t => t + 1) } })
    return () => { live = false }
  }, [activeId, fresh, at, loc.key, setParams, toast])
  /** Back to the end of the chat, from a stretch in the past. */
  const latest = async () => {
    const id = activeId
    if (!id) return
    setParams({ c: id, ...(threadId ? { t: threadId } : {}) }, { replace: true, state: loc.state })
    if (!held.current[id]?.newer) return
    try { const page = await get<Message[]>(`/conversations/${id}/messages?take=${PAGE}`); skipped.current = false; setChats(all => ({ ...all, [id]: { ...join(undefined, page), view: (all[id]?.view ?? 0) + 1 } })) }
    catch { toast('Network problem. Check your connection.', true) }
  }
  const newerOnes = useRef(false)
  const loadNewer = () => {
    const id = activeId, c = id ? held.current[id] : undefined
    if (!id || !c?.newer || newerOnes.current) return
    newerOnes.current = true; skipped.current = false
    get<Message[]>(`/conversations/${id}/messages?after=${encodeURIComponent(c.items[c.items.length - 1].createdAt)}&take=${PAGE}`).then(page => {
      // Something came in at the same moment: once more, so nothing is missing where the two meet.
      setChats(all => { const x = all[id], had = new Set(x.items.map(m => m.id)); return x.newer ? { ...all, [id]: { ...x, items: [...x.items, ...page.filter(m => !had.has(m.id))], newer: page.length >= PAGE || skipped.current } } : all })
    }).catch(() => {}).finally(() => { newerOnes.current = false })
  }
  /** Shows a message where it stands: one that was found, pinned or quoted. */
  const show = (m: { id: string; parentMessageId: string | null }, chat = activeId!) => setParams({ c: chat, ...(m.parentMessageId ? { t: m.parentMessageId } : {}), m: m.id }, { state: { ...(chat === activeId ? loc.state as object | null : null), ...(phone && chat !== activeId ? { list: true } : {}) } })
  useEffect(() => () => { setMarker(null); setDetails(false); setInfo(null); setState(null); Object.assign(read.current, { chat: null, held: false, end: false }) }, [activeId])

  const older = useRef<Promise<boolean> | null>(null)
  /** False when there is nothing older. */
  const loadOlder = (take = PAGE) => {
    const id = activeId, c = id ? held.current[id] : undefined
    if (!id || !c?.more || !c.items.length) return Promise.resolve(false)
    older.current ??= get<Message[]>(`/conversations/${id}/messages?before=${encodeURIComponent(c.items[0].createdAt)}&take=${take}`)
      .then(page => {
        setChats(all => { const x = all[id]; const had = new Set(x.items.map(m => m.id)); return (held.current = { ...all, [id]: { ...x, items: [...page.filter(m => !had.has(m.id)), ...x.items], more: page.length >= take } }) })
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
    get<{ parent: Message; replies: Message[]; people: Mark[] }>(`/messages/${threadId}/thread`).then(r => {
      if (!live) return
      setThreads(t => ({ ...t, [threadId]: r.replies })); setReaders(x => ({ ...x, [threadId]: r.people })); setParent(r.parent)
    }).catch(() => { if (live) { toast("That thread isn't here any more.", true); setParams(p => { p.delete('t'); return p }, { replace: true }) } })
    return () => { live = false }
  }, [threadId, version, setParams, toast])

  /* ---------- Actions ---------- */
  const EVERYBODY = 20
  const send = async (out: Outgoing, parentMessageId?: string) => {
    const to = activeId!, many = (active?.memberIds.length ?? 0) - 1
    if (out.mentionAll && many > EVERYBODY && !await confirm({ title: `Tell all ${many} people?`, body: '@everyone sends an alert to everyone in this chat.', confirm: 'Send' })) return false
    // With files it goes out by itself once they are up, whatever page is open by then. Without, it shows at once, on its way, with "Try again" if it fails.
    if (out.files.length) sendFiles({ chat: to, thread: parentMessageId }, active ? title(active) : 'chat', out.body, out.files, { mentionIds: out.mentionIds, mentionAll: out.mentionAll, quoteOf: out.quote?.id })
    else sendOut({ author: me!.memberId, chat: to, parentId: parentMessageId, body: out.body, sticker: out.sticker, attachments: [], mentionIds: out.mentionIds, mentionAll: out.mentionAll, quote: out.quote })
    if (!parentMessageId && (at || held.current[to]?.newer)) void latest()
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
  const answer = (key: string, q?: Quote) => { setQuotes(all => ({ ...all, [key]: q })); const d = draft(key); setDraft(key, { text: d?.text ?? '', ids: d?.ids, quote: q }) }
  const pin = (m: Message, on = !m.pinned) => run(async () => { await (on ? put(`/messages/${m.id}/pin`, {}) : del(`/messages/${m.id}/pin`)); pinnedNow(m.conversationId, m.id, on) }, on ? 'Pinned for everyone in this chat.' : 'Unpinned.')
  const [reporting, setReporting] = useState<{ m?: Message; memberId: string } | null>(null)
  const blocked = useBlocked()
  useEffect(() => { void loadBlocked() }, [])
  const actions: MessageActions = {
    report: m => setReporting({ m, memberId: m.authorMemberId }),
    pin: m => { void pin(m) }, forward: setPassing, show: m => show(m),
    react: (m, emoji) => { run(async () => { const reactions = await post<Reaction[]>(`/messages/${m.id}/reactions`, { emoji }); everywhere(m.id, x => ({ ...x, reactions })) }) },
    edit: (m, body) => run(async () => { const n = await patch<Message>(`/messages/${m.id}`, { body }); everywhere(m.id, x => ({ ...x, body: n.body, editedAt: n.editedAt })); return true }),
    remove: async m => {
      if (!await confirm({ title: 'Delete this message?', body: 'It goes away for everyone, and its files are erased too.', confirm: 'Delete', danger: true })) return
      run(async () => { await del(`/messages/${m.id}`); everywhere(m.id, x => ({ ...x, deleted: true, body: '', sticker: null, callUrl: null, attachments: [], reactions: [] })) })
    },
  }
  const goGroup = async (id: string) => { setConvos(await get<Conversation[]>('/conversations')); setNewOpen(false); openChat(id) }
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
  const outgoing = chat && !chat.newer ? going(chat.items) : [], shown = chat ? [...chat.items, ...outgoing.map(asMessage)] : []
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
  /** The same for a thread, where "seen" means that the thread was open. */
  const threadProgress = (replies: Message[], top: Message | null) => (r: Message, i: number): Progress | undefined => {
    if (r.authorMemberId !== me?.memberId || r.deleted) return
    const p = waiting.find(x => x.clientId === r.id)
    if (p) return fate(p)
    const people = threadId ? readers[threadId] : undefined
    if (!people) return { status: 'sent', show: false }
    const all = merge(people, marks.map(x => ({ ...x, seenAt: null }))), next = replies[i + 1], last = r === replies.findLast(x => x.authorMemberId === me?.memberId && !x.deleted)
    const saw = active?.kind !== 'Direct' && last ? seenBy(r, all) : null
    return { status: statusOf(r, talkingIn(all, top, replies)), show: !next || !follows(next, r), line: saw?.length ? { people: saw, text: `Seen by ${saw.length}` } : undefined }
  }
  const others = members.filter(m => m.id !== me?.memberId && m.status === 'Active')
  const threadTop = threadId ? chat?.items.find(m => m.id === threadId) ?? (parent?.id === threadId ? parent : null) : null
  const none = convos?.length === 0
  const inChat = useMemo(() => (active?.memberIds ?? []).map(byId).filter((m): m is Member => !!m && m.status !== 'Removed').sort((a, b) => a.name.localeCompare(b.name)), [active?.memberIds, byId])
  const everyone = active && active.kind !== 'Direct' && inChat.length > 2 ? `Tells all ${inChat.length - 1} people in this chat` : undefined
  const box = (key: string) => ({ people: inChat, everyone, quote: key in quotes ? quotes[key] : draft(key)?.quote, onQuote: (q?: Quote) => answer(key, q),
    keep: { get: (): Unsent => ({ text: draft(key)?.text ?? '', ids: draft(key)?.ids, files: unsent.current.get(key)?.files ?? [] }), set: (x: Unsent) => { unsent.current.set(key, x); setDraft(key, { text: x.text, ids: x.ids, quote: draft(key)?.quote }) } } })
  const goal = at ? chat?.items.find(m => m.id === at) : undefined
  // The search box stands in the list, which a phone shows instead of the chat.
  const searchHere = () => { setFind({ ...NO_FIND, chat: activeId }); if (phone) toList(); setFindNow(true) }
  return (
    <Page chatting={phone && !!activeId} title="Messages" actions={<button className="btn light" onClick={() => setNewOpen(true)}><Icon name="plus" />New message</button>}>
      {!convos && error ? <div className="msgr-none"><ErrorState error={error} retry={reload} /></div> : none ? <div className="msgr-none">
        <Empty title="No conversations yet" action={<button className="btn" onClick={() => setNewOpen(true)}>Message someone</button>}>Every project gets its own chat. You can also message anyone in your team directly.</Empty></div> : (
        <div className={'msgr' + (threadId ? ' with-thread' : '') + (phone && !activeId ? ' list-only' : ' fit')}>
          {(!phone || !activeId) && <ChatList find={find} setFind={setFind} findNow={findNow} onFindNow={() => setFindNow(false)} results={results} hit={wanted} onHit={h => show(h, h.conversationId)} typing={id => { const t = typers(id); return t.length ? typingWords(t) : '' }} convos={convos} activeId={activeId} title={title} people={others} onOpen={openChat} onDirect={direct} onNew={() => setNewOpen(true)} />}

          {(!phone || activeId) && <section ref={pane} className="chat-pane" aria-label="Messages">
            {convos && fresh && activeId && !active ? <Empty title="This chat isn't here" action={<button className="btn" onClick={() => setParams({}, { replace: true })}>See your chats</button>}>It may have been removed, or you are no longer part of it.</Empty> : <>
              <header className="pane-head">
                {phone && <button type="button" className="round-btn" aria-label="All chats" onClick={toList}><Icon name="left" size={20} /></button>}
                {active ? <>
                  <button type="button" className="pane-who" onClick={() => setDetails(true)} aria-label={`${title(active)}, chat details`} title={title(active)}>
                    <ChatFace c={active} name={title(active)} size={40} />
                    <span><h2>{title(active)}</h2><small className={typers(activeId).length ? 'is-typing' : ''} aria-live="polite">{typers(activeId).length ? typingWords(typers(activeId)) : active.kind === 'Direct' ? <PresenceLine id={active.otherMemberId}>{byId(active.otherMemberId)?.title || 'Direct message'}</PresenceLine> : `${active.memberIds.length} member${active.memberIds.length === 1 ? '' : 's'}`}</small></span></button>
                  {active.kind !== 'Direct' && <button type="button" className="pane-members" onClick={() => setDetails(true)} title="Members" aria-label="Members"><span className="avatars">{active.memberIds.slice(0, 4).map(id => <Avatar key={id} name={byId(id)?.name} color={byId(id)?.avatarColor} size={30} />)}</span>{active.memberIds.length > 4 && <span>+{active.memberIds.length - 4}</span>}</button>}
                  <button type="button" className="round-btn" aria-label="Search in this chat" title="Search in this chat" onClick={searchHere}><Icon name="search" size={18} /></button>
                  {can(me, 'calls.start') && <button type="button" className="btn small ghost pane-call" disabled={starting} onClick={() => { if (callReady()) void begin(active.id, openCallTab()); else setCalling({}) }} aria-label={`Call ${title(active)}`} title="Call"><VideoIcon /><span>Call</span></button>}
                </> : <span className="pane-who" aria-hidden="true"><i className="sk round" /><span><i className="sk line" /></span></span>}
              </header>
              {active && active.pins > 0 && <PinBar key={active.id} chat={active.id} count={active.pins} tick={pinTick} onShow={m => show(m)} onUnpin={m => { void pin(m, false) }} />}
              {!chat || (at && !goal && state?.chat !== activeId) ? failed ? <div className="msgs-wrap note"><p>{failed}</p><button className="btn small" onClick={() => setTries(t => t + 1)}>Try again</button></div> : <Waiting />
                : shown.length === 0 ? <div className="msgs-wrap note"><span className="hello" aria-hidden="true">👋</span><p>Say hello</p><span className="small muted">This is the start of the chat.</span></div>
                  : <Scroller key={'log' + activeId + (chat.view ?? 0)} target={goal && { id: keyOf(goal), key: loc.key }} below={chat.newer} onBottom={loadNewer} onLatest={() => { void latest() }} label="Chat history" first={keyOf(shown[0])} last={keyOf(shown[shown.length - 1])} mine={shown[shown.length - 1].authorMemberId === me?.memberId} onTop={() => { void loadOlder() }}
                    onLook={looked} ready={state?.chat === activeId} jump={marker && !chat.newer && state?.chat === activeId ? { id: marker, load: loadUnread } : null}>
                    {chat.more ? <div className="chat-start" aria-hidden="true"><i className="sk line" /></div> : null}
                    {shown.map((m, i) => { const p = shown[i - 1], day = dayOf(m.createdAt), newDay = !p || dayOf(p.createdAt) !== day; return <div key={keyOf(m)} data-mid={keyOf(m)}>
                      {newDay && <div className="day-sep"><span>{dayName(day)}</span></div>}
                      {marker === m.id && <div className="new-sep" data-new><span>New</span></div>}
                      <MessageItem m={m} on={{ ...actions, reply: x => answer(activeId!, quoteOf(x)), thread: openThread, info: setInfo, unread: x => { void markUnread(x.id) } }} sent={progress(m, i)} joined={!newDay && marker !== m.id && follows(m, p)} projectId={active?.projectId} last={i === shown.length - 1} /></div> })}
                  </Scroller>}
              {active?.kind === 'Direct' && !blocked.has(active.otherMemberId ?? '') && <AwayLine id={active.otherMemberId} />}
              {active?.kind === 'Direct' && active.otherMemberId && blocked.has(active.otherMemberId) ? <BlockedLine id={active.otherMemberId} name={title(active)} /> : activeId && <Composer key={'box' + activeId} place={`chat:${activeId}`} focus onSend={b => send(b)} onTyping={() => { hub?.invoke('Typing', activeId).catch(() => {}) }} dropRef={pane} placeholder={`Message ${active ? title(active) : ''}`}
                {...box(activeId)} />}
              <p className="pane-hint">Enter sends, Shift+Enter adds a line. Type @ to mention someone. Drop files anywhere here.</p>
            </>}
          </section>}

          {threadId && activeId && <ThreadPane key={threadId} place={`chat:${activeId}:${threadId}`} top={threadTop} replies={threads[threadId]} waiting={going(threads[threadId] ?? [], threadId)} actions={{ ...actions, info: setInfo, reply: x => answer(threadKey(threadId), quoteOf(x)) }} box={box(threadKey(threadId))} progress={threadProgress} target={wanted ? { id: wanted, key: loc.key } : undefined} projectId={active?.projectId} chat={active ? title(active) : ''} onClose={closeThread} onSend={b => send(b, threadId)} me={me?.memberId} />}
        </div>
      )}
      {calling && active && <CallDialog title={title(active)} conversationId={active.id} manual={calling.manual} note={calling.note} onStart={() => { void begin(active.id, openCallTab()); if (params.get('call')) setParams({ c: active.id }, { replace: true }) }} onSent={m => { arrive(m); endAsk() }} onClose={endAsk} />}
      {info && <MessageInfo m={info} marks={info.parentMessageId ? readers[info.parentMessageId] ?? NOBODY : marks} direct={active?.kind === 'Direct'} onClose={() => setInfo(null)} />}
      {details && active && <Details onUnread={chat?.items.some(m => m.authorMemberId !== me?.memberId && !m.deleted) ? () => { void markUnread() } : undefined} c={active} name={title(active)} onClose={() => setDetails(false)} onDirect={direct} onReport={memberId => { setDetails(false); setReporting({ memberId }) }}
        onChange={p => { if (p) setConvos(l => l?.map(c => (c.id === active.id ? { ...c, ...p } : c)) ?? null); else reload() }} onLeft={() => { setDetails(false); setConvos(l => l?.filter(c => c.id !== active.id) ?? null); setParams({}, { replace: true }) }} />}
      {reporting && <ReportDialog m={reporting.m} memberId={reporting.memberId} onClose={() => setReporting(null)} />}
      {passing && convos && <ForwardDialog m={passing} convos={convos} people={others} title={title} face={c => <ChatFace c={c} name={title(c)} size={38} />} onClose={() => setPassing(null)}
        onSent={made => { setPassing(null); made.forEach(arrive); if (made.some(x => !convos.some(c => c.id === x.conversationId))) reload(); toast(made.length > 1 ? `Forwarded to ${made.length} chats.` : 'Forwarded.', false, made.length === 1 ? { label: 'Open', onClick: () => openChat(made[0].conversationId) } : undefined) }} />}
      {newOpen && <NewMessage people={others} onClose={() => setNewOpen(false)} onPick={direct} onGroup={id => { void goGroup(id) }} />}
    </Page>
  )
}

/* ---------------- The list ---------------- */
function ChatFace({ c, name, size }: { c: Conversation; name: string; size: number }) {
  const { byId } = useDirectory()
  if (c.kind === 'Direct') return <Face id={c.otherMemberId} name={name} color={byId(c.otherMemberId)?.avatarColor} size={size} />
  return <span className="chat-face" aria-hidden="true" style={{ width: size, height: size, background: c.color ? `color-mix(in srgb, ${c.color} 45%, #fff)` : c.projectId ? 'var(--lavender-soft)' : 'var(--sand-2)' }}>{c.projectId ? '#' : <GroupIcon s={Math.round(size * .52)} />}</span>
}

function ChatList({ find: want, setFind, findNow, onFindNow, results, hit, onHit, typing, convos, activeId, title, people, onOpen, onDirect, onNew }: { find: Find; setFind: (f: Find) => void; findNow: boolean; onFindNow: () => void; results: Results; /** the message that is open */ hit: string | null; onHit: (h: Hit) => void; typing: (id: string) => string; convos: Conversation[] | null; activeId: string | null; title: (c: Conversation) => string; people: Member[]; onOpen: (id: string) => void; onDirect: (memberId: string) => void; onNew: () => void }) {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const { q } = want, setQ = (q: string) => setFind(q ? { ...want, q } : NO_FIND)
  const drafts = useDrafts()
  const input = useRef<HTMLInputElement>(null)
  useEffect(() => { if (findNow) { input.current?.focus(); onFindNow() } }, [findNow, onFindNow])
  const [shut, setShut] = useState<string[]>(() => { try { return JSON.parse(localStorage.getItem('pt:chats-shut') ?? '[]') } catch { return [] } })
  const box = useRef<HTMLElement>(null)
  const toggle = (k: string) => setShut(s => { const n = s.includes(k) ? s.filter(x => x !== k) : [...s, k]; try { localStorage.setItem('pt:chats-shut', JSON.stringify(n)) } catch { /* for this visit only */ } return n })
  const find = want.chat ? '' : q.trim().toLowerCase(), scoped = !!want.chat || want.files, muted = (c: Conversation) => c.alerts === 'Off' || !!c.mutedUntil
  const shown = (convos ?? []).filter(c => !find || title(c).toLowerCase().includes(find))
  const known = new Set((convos ?? []).filter(c => c.kind === 'Direct').map(c => c.otherMemberId))
  const strangers = find ? people.filter(m => !known.has(m.id) && m.name.toLowerCase().includes(find)) : []
  const [sizes, setSizes] = useState<Record<string, number>>({})
  const parts = ([['projects', 'Projects', shown.filter(c => c.kind === 'Project' && c.projectId)], ['groups', 'Groups', shown.filter(c => c.kind === 'Project' && !c.projectId)], ['direct', 'Direct', shown.filter(c => c.kind === 'Direct')]] as const)
    .filter(([k, , l]) => l.length > 0 || (k === 'direct' && !find))
  // In a direct chat the name is already above, so only "You" needs saying.
  const preview = (c: Conversation) => {
    if (c.id !== activeId && drafts[c.id]?.text.trim()) return <><b className="draft-word">Draft:</b> {drafts[c.id].text}</>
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
      <label className="chat-find"><Icon name="search" size={17} /><input ref={input} value={q} placeholder={want.chat ? 'Search in this chat' : 'Search chats and messages'} aria-label={want.chat ? 'Search in this chat' : 'Search chats and people'} onChange={e => (want.chat ? setFind({ ...want, q: e.target.value }) : setQ(e.target.value))}
        onKeyDown={e => { if (e.key === 'Escape') setQ(''); if (e.key === 'Enter' && scoped) { const h = results.page?.items[0]; if (h) onHit(h) } else if (e.key === 'Enter') { if (shown[0]) { onOpen(shown[0].id); setQ('') } else if (strangers[0]) { onDirect(strangers[0].id); setQ('') } } }} />
        {(q || scoped) && <button type="button" aria-label="Clear search" onClick={() => setQ('')}><Icon name="x" size={15} /></button>}</label>
      {(scoped || find.length >= 2) && <FindFilters find={want} onChange={setFind} active={activeId} />}
      <div className="chat-scroll">
        {!convos ? <div aria-busy="true" aria-label="Loading">{[0, 1, 2, 3, 4].map(i => <div key={i} className="convo-wait"><i className="sk round" /><span><i className="sk line" /><i className="sk line thin" /></span></div>)}</div> : <>
          {!scoped && parts.map(([k, name, list]) => { const closed = !find && shut.includes(k), unread = list.reduce((n, c) => n + (muted(c) && !c.mentioned ? 0 : c.unread), 0); return <section key={k} aria-label={name}>
            <div className="chat-part"><button type="button" aria-expanded={!closed} onClick={() => toggle(k)}><Icon name="down" size={14} />{name}{list.length > 0 && <span>{list.length}</span>}{closed && unread > 0 && <b className="count">{unread}</b>}</button>
              {k === 'direct' && <button type="button" className="chat-add" aria-label="Message someone" title="Message someone" onClick={onNew}><Icon name="plus" size={16} /></button>}</div>
            {!closed && list.filter((c, i) => i < (sizes[k] ?? 40) || c.id === activeId).map(c => (
              <button key={c.id} type="button" className={'convo' + (c.id === activeId ? ' on' : '') + (c.unread ? ' unread' : '')} onClick={() => { onOpen(c.id); setQ('') }} aria-current={c.id === activeId || undefined} title={title(c)}>
                <ChatFace c={c} name={title(c)} size={42} />
                <span className="convo-text"><span><b>{title(c)}</b>{muted(c) && <span className="convo-mute" role="img" aria-label="Muted" title="Muted"><Icon name="mute" size={14} /></span>}{c.preview && <time>{when(c.lastAt)}</time>}</span>
                  <span><small className={typing(c.id) ? 'is-typing' : ''}>{typing(c.id) || preview(c)}</small>{c.unread > 0 && c.mentioned && <span className="count at-you" role="img" aria-label="You are mentioned" title="You are mentioned">@</span>}{c.unread > 0 && <span className={'count' + (muted(c) ? ' soft' : '')} aria-label={`${c.unread} unread`}>{c.unread > 99 ? '99+' : c.unread}</span>}</span></span>
              </button>))}
            {!closed && <ShowMore what={`${name.toLowerCase()} chats`} left={list.length - (sizes[k] ?? 40)} step={40} onMore={() => setSizes(o => ({ ...o, [k]: (o[k] ?? 40) + 40 }))} />}
            {!closed && k === 'direct' && !list.length && <p className="small muted chat-hint">Message anyone in your team, one to one.</p>}
          </section> })}
          {!scoped && strangers.length > 0 && <section aria-label="People"><div className="chat-part"><span>People</span></div>
            {strangers.map(m => <button key={m.id} type="button" className="convo" onClick={() => { onDirect(m.id); setQ('') }}><Face id={m.id} name={m.name} color={m.avatarColor} size={42} /><span className="convo-text"><span><b>{m.name}</b></span><span><small>{m.title || m.role}</small></span></span></button>)}</section>}
          {results.ready && <Hits results={results} find={want} convos={convos} title={title} current={hit} onOpen={onHit} />}
          {want.chat && !results.ready && <p className="small muted chat-hint">Type a word, or part of one.</p>}
          {find && find.length < 2 && !shown.length && !strangers.length && <p className="small muted chat-hint">No chat or person matches “{q.trim()}”.</p>}
        </>}
      </div>
    </nav>
  )
}

/* ---------------- Panes and popups ---------------- */
const Waiting = () => <div className="msgs-wrap waiting" aria-busy="true" aria-label="Loading">{[52, 34, 66, 40].map((w, i) => <div key={i} className="convo-wait"><i className="sk round" /><span><i className="sk line thin" /><i className="sk line" style={{ width: `${w}%` }} /></span></div>)}</div>

function ThreadPane({ place, waiting, top, replies: arrived, actions, projectId, chat, me, onClose, onSend, box, progress, target }: { place: string; box: Pick<Parameters<typeof Composer>[0], 'people' | 'everyone' | 'quote' | 'onQuote' | 'keep'>; progress: (replies: Message[], top: Message | null) => (r: Message, i: number) => Progress | undefined; target?: { id: string; key: string }; waiting: Pending[]; top: Message | null; replies?: Message[]; actions: MessageActions; projectId?: string | null; chat: string; me?: string; onClose: () => void; onSend: (m: Outgoing) => Promise<boolean> }) {
  const pane = useRef<HTMLElement>(null)
  const replies = arrived && [...arrived, ...waiting.map(asMessage)]
  const sent = progress(replies ?? [], top)
  // Seen: a reply of someone else that was on the screen of a window in use. Told once.
  const told = useRef('')
  const looked = (id: string) => {
    if (!looking() || !top || !arrived) return
    let i = arrived.findIndex(r => keyOf(r) === id)
    while (i >= 0 && arrived[i].authorMemberId === me) i--
    const r = arrived[i]
    if (!r || (told.current && told.current >= r.createdAt)) return
    const before = told.current; told.current = r.createdAt
    post(`/messages/${top.id}/thread/seen`, { messageId: r.id }).catch(() => { told.current = before })
  }
  const goal = target && arrived?.find(r => r.id === target.id)
  return (
    <section ref={pane} className="chat-pane thread-side" aria-label="Thread" onKeyDown={e => { if (e.key === 'Escape' && !e.defaultPrevented && pane.current?.contains(e.target as Node)) onClose() }}>
      <header className="pane-head"><div className="pane-who"><span><h2>Thread</h2><small>{chat}</small></span></div>
        <button type="button" className="round-btn" onClick={onClose} aria-label="Close thread"><Icon name="x" /></button></header>
      {!top || !replies ? <Waiting /> : <Scroller label="Replies" onLook={looked} ready={arrived?.length} target={goal && { id: keyOf(goal), key: target!.key }} first={replies[0] && keyOf(replies[0])} last={replies.length ? keyOf(replies[replies.length - 1]) : undefined} mine={replies[replies.length - 1]?.authorMemberId === me}>
        <MessageItem m={top} on={actions} projectId={projectId} last={!replies.length} />
        <div className="day-sep left"><span>{arrived!.length ? `${arrived!.length} repl${arrived!.length === 1 ? 'y' : 'ies'}` : 'No replies yet'}</span></div>
        {replies.map((r, i) => <div key={keyOf(r)} data-mid={keyOf(r)}><MessageItem m={r} on={actions} sent={sent(r, i)} joined={follows(r, replies[i - 1])} projectId={projectId} last={i === replies.length - 1} /></div>)}
      </Scroller>}
      <Composer place={place} focus onSend={onSend} dropRef={pane} placeholder="Reply in thread" {...box} />
    </section>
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
    if (!code || !state) { nav(back, { replace: true }); return }
    run(() => post('/meet/connect', { code, state }), 'Google connected. One press starts a call now.').finally(() => nav(back, { replace: true }))
  }, [params, nav, run])
  return <Page back={{ to: '/messages', label: 'Messages' }} title="Connecting Google…"><Loading rows={1} /></Page>
}

/** Older notifications linked to /messages/<id>. */
export function OldChatLink() { const { id } = useParams(); return <Navigate to={`/messages?c=${id}`} replace /> }
