import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import { Link, Navigate, useLocation, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { ApiError, del, get, patch, post } from '../api'
import { Composer, type Outgoing, type Unsent } from '../chat/Composer'
import { useChatHub, useKeyboardRoom, useMedia } from '../chat/live'
import { MessageItem, type MessageActions } from '../chat/MessageItem'
import { answered, callReady, loadMeet, openCallTab, sendTab, takePress, type MeetState } from '../chat/calls'
import { CallDialog, GroupIcon, VideoIcon } from '../chat/parts'
import { Scroller } from '../chat/Scroller'
import { send as sendFiles } from '../files/store'
import { dayName, dayOf, follows, when } from '../chat/text'
import { matches, useConfirm } from '../controls'
import { firstName, kept, useAction, useAuth, useData, useDirectory, useToast } from '../lib'
import { ShowMore } from '../lists'
import { Page } from '../Shell'
import type { Conversation, FileNews, Member, Message, Reaction } from '../types'
import { Avatar, Empty, ErrorState, Icon, Loading, Modal } from '../ui'

const PAGE = 50
interface Chat { items: Message[]; more: boolean }
const summary = (m: Message) => (m.body || (m.callUrl ? 'started a call' : m.sticker ? 'sent a sticker' : m.attachments.length ? 'sent a file' : '')).slice(0, 80)
/** Puts a fresh page of the newest messages together with what was already loaded. */
function join(old: Chat | undefined, page: Message[]): Chat {
  if (!old?.items.length || !page.length) return { items: page, more: page.length === PAGE }
  const ids = new Set(page.map(m => m.id)), start = page[0].createdAt, end = page[page.length - 1].createdAt
  // Away for so long that messages in between are missing: start again from the newest.
  const touching = page.length < PAGE || old.items.some(m => ids.has(m.id))
  const before = touching ? old.items.filter(m => !ids.has(m.id) && m.createdAt < start) : []
  return { items: [...before, ...page, ...old.items.filter(m => !ids.has(m.id) && m.createdAt > end)], more: before.length ? old.more : page.length === PAGE }
}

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
  const [typing, setTyping] = useState<{ chat: string; name: string } | null>(null)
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
  const typingOff = useRef<ReturnType<typeof setTimeout>>(undefined), readSoon = useRef<ReturnType<typeof setTimeout>>(undefined)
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
  const calm = useCallback((id: string) => setConvos(l => l?.map(c => (c.id === id && c.unread ? { ...c, unread: 0 } : c)) ?? null), [setConvos])
  /** Asking for messages is what marks a chat as read; asking for ones before 2000 fetches none. */
  const markRead = useCallback((id: string) => {
    clearTimeout(readSoon.current)
    readSoon.current = setTimeout(() => { get(`/conversations/${id}/messages?before=2000-01-01T00:00:00Z`).then(() => dispatchEvent(new Event('pt:unread'))).catch(() => {}) }, 600)
  }, [])

  /** One new message, from the live connection or from sending it here. Whichever comes first counts, once. */
  const arrive = (m: Message) => {
    if (seen.current.has(m.id)) return
    seen.current.add(m.id)
    const here = m.conversationId === activeId, mine = m.authorMemberId === me?.memberId, away = document.hidden
    if (here && !mine) setTyping(null)
    if (m.parentMessageId) {
      const p = m.parentMessageId
      everywhere(p, x => ({ ...x, replyCount: x.replyCount + 1, lastReplyAt: m.createdAt, repliers: x.repliers.includes(m.authorMemberId) ? x.repliers : [...x.repliers, m.authorMemberId] }))
      setThreads(t => (t[p] && !t[p].some(x => x.id === m.id) ? { ...t, [p]: [...t[p], m] } : t))
    } else setChats(all => { const c = all[m.conversationId]; return c && !c.items.some(x => x.id === m.id) ? { ...all, [m.conversationId]: { ...c, items: [...c.items, m] } } : all })
    if (here && !mine) { if (away) setMarker(old => old ?? m.id); else markRead(m.conversationId) }
    setConvos(list => list?.map(c => (c.id !== m.conversationId ? c : { ...c, unread: mine || (here && !away) ? 0 : c.unread + 1,
      ...(m.parentMessageId ? {} : { preview: `${firstName(byId(m.authorMemberId)?.name) || 'Someone'}: ${summary(m)}`, lastAt: m.createdAt }) })).sort((a, b) => b.lastAt.localeCompare(a.lastAt)) ?? null)
    if (!mine && !here) dispatchEvent(new Event('pt:unread'))
  }

  /** One press: the meeting is made, this person's new tab goes to it, and everyone else gets Join. */
  const begin = async (id: string, tab: Window | null) => {
    setStarting(true); setCalling(null)
    try {
      const m = await post<Message>(`/conversations/${id}/call`, {})
      if (!sendTab(tab, m.callUrl!)) toast('Your call is ready.', false, { label: 'Join', onClick: () => { window.open(m.callUrl!, '_blank', 'noopener') } })
      answered(m.id); arrive(m)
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
    onTyping: (chat, who) => { if (chat !== activeId) return; setTyping({ chat, name: firstName(byId(who)?.name) || 'Someone' }); clearTimeout(typingOff.current); typingOff.current = setTimeout(() => setTyping(null), 4000) },
  })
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
    const look = () => { if (document.hidden) return; reload(); const id = now.current.activeId; if (id) { markRead(id); calm(id) } }
    const every = setInterval(() => { if (!document.hidden) reload() }, 60_000)
    document.addEventListener('visibilitychange', look)
    return () => { clearInterval(every); document.removeEventListener('visibilitychange', look); clearTimeout(readSoon.current); clearTimeout(typingOff.current) }
  }, [reload, markRead, calm])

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
    setFailed(null)
    get<Message[]>(`/conversations/${activeId}/messages`).then(page => {
      if (!live) return
      setChats(all => ({ ...all, [activeId]: join(all[activeId], page) }))
      // Counts back over other people's messages. Your own message means you had read up to there.
      let left = unread, first: string | null = null
      for (let i = page.length - 1; i >= 0 && left > 0 && page[i].authorMemberId !== me?.memberId; i--) if (!page[i].deleted) { first = page[i].id; left-- }
      if (first) setMarker(first)
      calm(activeId); dispatchEvent(new Event('pt:unread'))
    }).catch(e => { if (live) setFailed(e instanceof ApiError ? e.message : 'Network problem. Check your connection.') })
    return () => { live = false }
  }, [activeId, fresh, version, tries, me?.memberId, calm])
  useEffect(() => () => { setMarker(null); setTyping(null); setDetails(false) }, [activeId])

  const older = useRef(false)
  const loadOlder = () => {
    const c = activeId ? chats[activeId] : undefined
    if (!activeId || !c?.more || older.current) return
    older.current = true
    get<Message[]>(`/conversations/${activeId}/messages?before=${encodeURIComponent(c.items[0].createdAt)}`)
      .then(page => setChats(all => { const x = all[activeId]; const had = new Set(x.items.map(m => m.id)); return { ...all, [activeId]: { items: [...page.filter(m => !had.has(m.id)), ...x.items], more: page.length === PAGE } } }))
      .catch(() => {}).finally(() => { older.current = false })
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
    if (out.files.length) { sendFiles({ chat: to, thread: parentMessageId }, active ? title(active) : 'chat', out.body, out.files); setMarker(null); return true }
    return !!await run(async () => { arrive(await post<Message>(`/conversations/${to}/messages`, { body: out.body, sticker: out.sticker, attachmentIds: [], parentMessageId })); setMarker(null); return true })
  }
  const news = useRef({ sent: arrive, file: (_: FileNews) => {} })
  useLayoutEffect(() => { news.current = { sent: arrive, file: n => { if (n.messageId) everywhere(n.messageId, x => ({ ...x, attachments: x.attachments.map(f => (f.id === n.file.id ? n.file : f)) })) } } })
  useEffect(() => {
    const sent = (e: Event) => news.current.sent((e as CustomEvent<Message>).detail), file = (e: Event) => news.current.file((e as CustomEvent<FileNews>).detail)
    addEventListener('pt:sent', sent); addEventListener('pt:file', file)
    return () => { removeEventListener('pt:sent', sent); removeEventListener('pt:file', file) }
  }, [])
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
  const others = members.filter(m => m.id !== me?.memberId && m.status === 'Active')
  const threadTop = threadId ? chat?.items.find(m => m.id === threadId) ?? (parent?.id === threadId ? parent : null) : null
  const none = convos?.length === 0
  return (
    <Page chatting={phone && !!activeId} title="Messages" actions={<button className="btn light" onClick={() => setNewOpen(true)}><Icon name="plus" />New message</button>}>
      {!convos && error ? <div className="msgr-none"><ErrorState error={error} retry={reload} /></div> : none ? <div className="msgr-none">
        <Empty title="No conversations yet" action={<button className="btn" onClick={() => setNewOpen(true)}>Message someone</button>}>Every project gets its own chat. You can also message anyone in your team directly.</Empty></div> : (
        <div className={'msgr' + (threadId ? ' with-thread' : '') + (phone && !activeId ? ' list-only' : ' fit')}>
          {(!phone || !activeId) && <ChatList convos={convos} activeId={activeId} title={title} people={others} onOpen={openChat} onDirect={direct} onNew={() => setNewOpen(true)} />}

          {(!phone || activeId) && <section ref={pane} className="chat-pane" aria-label="Messages">
            {convos && fresh && activeId && !active ? <Empty title="This chat isn't here" action={<button className="btn" onClick={() => setParams({}, { replace: true })}>See your chats</button>}>It may have been removed, or you are no longer part of it.</Empty> : <>
              <header className="pane-head">
                {phone && <button type="button" className="round-btn" aria-label="All chats" onClick={toList}><Icon name="left" size={20} /></button>}
                {active ? <>
                  <button type="button" className="pane-who" onClick={() => setDetails(true)} aria-label={`${title(active)}, chat details`} title={title(active)}>
                    <ChatFace c={active} name={title(active)} size={40} />
                    <span><h2>{title(active)}</h2><small className={typing?.chat === activeId ? 'is-typing' : ''} aria-live="polite">{typing?.chat === activeId ? `${typing.name} is typing…` : active.kind === 'Direct' ? byId(active.otherMemberId)?.title || 'Direct message' : `${active.memberIds.length} member${active.memberIds.length === 1 ? '' : 's'}`}</small></span></button>
                  {active.kind !== 'Direct' && <button type="button" className="pane-members" onClick={() => setDetails(true)} title="Members" aria-label="Members"><span className="avatars">{active.memberIds.slice(0, 4).map(id => <Avatar key={id} name={byId(id)?.name} color={byId(id)?.avatarColor} size={30} />)}</span>{active.memberIds.length > 4 && <span>+{active.memberIds.length - 4}</span>}</button>}
                  <button type="button" className="btn small ghost pane-call" disabled={starting} onClick={() => { if (callReady()) void begin(active.id, openCallTab()); else setCalling({}) }} aria-label={`Call ${title(active)}`} title="Call"><VideoIcon /><span>Call</span></button>
                </> : <span className="pane-who" aria-hidden="true"><i className="sk round" /><span><i className="sk line" /></span></span>}
              </header>
              {!chat ? failed ? <div className="msgs-wrap note"><p>{failed}</p><button className="btn small" onClick={() => setTries(t => t + 1)}>Try again</button></div> : <Waiting />
                : chat.items.length === 0 ? <div className="msgs-wrap note"><span className="hello" aria-hidden="true">👋</span><p>Say hello</p><span className="small muted">This is the start of the chat.</span></div>
                  : <Scroller key={'log' + activeId} label="Chat history" first={chat.items[0].id} last={chat.items[chat.items.length - 1].id} mine={chat.items[chat.items.length - 1].authorMemberId === me?.memberId} onTop={loadOlder}>
                    {chat.more ? <div className="chat-start" aria-hidden="true"><i className="sk line" /></div> : null}
                    {chat.items.map((m, i) => { const p = chat.items[i - 1], day = dayOf(m.createdAt), newDay = !p || dayOf(p.createdAt) !== day; return <div key={m.id}>
                      {newDay && <div className="day-sep"><span>{dayName(day)}</span></div>}
                      {marker === m.id && <div className="new-sep"><span>New</span></div>}
                      <MessageItem m={m} on={{ ...actions, thread: openThread }} joined={!newDay && marker !== m.id && follows(m, p)} projectId={active?.projectId} last={i === chat.items.length - 1} /></div> })}
                  </Scroller>}
              {activeId && <Composer key={'box' + activeId} place={`chat:${activeId}`} focus onSend={b => send(b)} onTyping={() => { hub?.invoke('Typing', activeId).catch(() => {}) }} dropRef={pane} placeholder={`Message ${active ? title(active) : ''}`}
                keep={{ get: () => unsent.current.get(activeId), set: x => { unsent.current.set(activeId, x) } }} />}
              <p className="pane-hint">Enter sends, Shift+Enter adds a line. Mention someone with @ and their first name. Drop files anywhere here.</p>
            </>}
          </section>}

          {threadId && activeId && <ThreadPane key={threadId} top={threadTop} replies={threads[threadId]} place={`chat:${activeId}:${threadId}`} actions={actions} projectId={active?.projectId} chat={active ? title(active) : ''} onClose={closeThread} onSend={b => send(b, threadId)} me={me?.memberId} />}
        </div>
      )}
      {calling && active && <CallDialog title={title(active)} conversationId={active.id} manual={calling.manual} note={calling.note} onStart={() => { void begin(active.id, openCallTab()); if (params.get('call')) setParams({ c: active.id }, { replace: true }) }} onSent={m => { arrive(m); endAsk() }} onClose={endAsk} />}
      {details && active && <Details c={active} name={title(active)} onClose={() => setDetails(false)} onDirect={direct} />}
      {newOpen && <NewMessage people={others} onClose={() => setNewOpen(false)} onPick={direct} />}
    </Page>
  )
}

/* ---------------- The list ---------------- */
function ChatFace({ c, name, size }: { c: Conversation; name: string; size: number }) {
  const { byId } = useDirectory()
  if (c.kind === 'Direct') return <Avatar name={name} color={byId(c.otherMemberId)?.avatarColor} size={size} />
  return <span className="chat-face" aria-hidden="true" style={{ width: size, height: size, background: c.color ?? (c.projectId ? 'var(--lavender)' : '#e6e6e0') }}>{c.projectId ? '#' : <GroupIcon s={Math.round(size * .52)} />}</span>
}

function ChatList({ convos, activeId, title, people, onOpen, onDirect, onNew }: { convos: Conversation[] | null; activeId: string | null; title: (c: Conversation) => string; people: Member[]; onOpen: (id: string) => void; onDirect: (memberId: string) => void; onNew: () => void }) {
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
                  <span><small>{preview(c)}</small>{c.unread > 0 && <span className="count" aria-label={`${c.unread} unread`}>{c.unread > 99 ? '99+' : c.unread}</span>}</span></span>
              </button>))}
            {!closed && <ShowMore what={`${name.toLowerCase()} chats`} left={list.length - (sizes[k] ?? 40)} step={40} onMore={() => setSizes(o => ({ ...o, [k]: (o[k] ?? 40) + 40 }))} />}
            {!closed && k === 'direct' && !list.length && <p className="small muted chat-hint">Message anyone in your team, one to one.</p>}
          </section> })}
          {strangers.length > 0 && <section aria-label="People"><div className="chat-part"><span>People</span></div>
            {strangers.map(m => <button key={m.id} type="button" className="convo" onClick={() => { onDirect(m.id); setQ('') }}><Avatar name={m.name} color={m.avatarColor} size={42} /><span className="convo-text"><span><b>{m.name}</b></span><span><small>{m.title || m.role}</small></span></span></button>)}</section>}
          {find && !shown.length && !strangers.length && <p className="small muted chat-hint">No chat or person matches “{q.trim()}”.</p>}
        </>}
      </div>
    </nav>
  )
}

/* ---------------- Panes and popups ---------------- */
const Waiting = () => <div className="msgs-wrap waiting" aria-busy="true" aria-label="Loading">{[52, 34, 66, 40].map((w, i) => <div key={i} className="convo-wait"><i className="sk round" /><span><i className="sk line thin" /><i className="sk line" style={{ width: `${w}%` }} /></span></div>)}</div>

function ThreadPane({ place, top, replies, actions, projectId, chat, me, onClose, onSend }: { place: string; top: Message | null; replies?: Message[]; actions: MessageActions; projectId?: string | null; chat: string; me?: string; onClose: () => void; onSend: (m: Outgoing) => Promise<boolean> }) {
  const pane = useRef<HTMLElement>(null)
  return (
    <section ref={pane} className="chat-pane thread-side" aria-label="Thread" onKeyDown={e => { if (e.key === 'Escape' && !e.defaultPrevented && pane.current?.contains(e.target as Node)) onClose() }}>
      <header className="pane-head"><div className="pane-who"><span><h2>Thread</h2><small>{chat}</small></span></div>
        <button type="button" className="round-btn" onClick={onClose} aria-label="Close thread"><Icon name="x" /></button></header>
      {!top || !replies ? <Waiting /> : <Scroller label="Replies" first={replies[0]?.id} last={replies[replies.length - 1]?.id} mine={replies[replies.length - 1]?.authorMemberId === me}>
        <MessageItem m={top} on={actions} projectId={projectId} last={!replies.length} />
        <div className="day-sep left"><span>{replies.length ? `${replies.length} repl${replies.length === 1 ? 'y' : 'ies'}` : 'No replies yet'}</span></div>
        {replies.map((r, i) => <MessageItem key={r.id} m={r} on={actions} joined={follows(r, replies[i - 1])} projectId={projectId} last={i === replies.length - 1} />)}
      </Scroller>}
      <Composer place={place} focus onSend={onSend} dropRef={pane} placeholder="Reply in thread" />
    </section>
  )
}

function Details({ c, name, onClose, onDirect }: { c: Conversation; name: string; onClose: () => void; onDirect: (memberId: string) => void }) {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const people = c.memberIds.map(byId).filter((m): m is Member => !!m).sort((a, b) => a.name.localeCompare(b.name))
  const other = byId(c.otherMemberId)
  const { data: meet, reload } = useData<MeetState>('/meet')
  const { run, busy } = useAction()
  const row = (m: Member, action?: ReactNode) => <div key={m.id} className="person-line"><Avatar name={m.name} color={m.avatarColor} size={38} /><span><b>{m.name}{m.id === me?.memberId && ' (you)'}</b><small>{m.status === 'Removed' ? 'Left the team' : m.title || m.role}</small></span>{action}</div>
  return (
    <Modal title={name} size="small" onClose={onClose}>
      <Link className="btn ghost" to={`/files?chat=${c.id}`}><Icon name="clip" />Files in this chat</Link>
      {c.kind === 'Direct' ? <>{other && row(other)}{other && <Link className="btn ghost" to={`/tasks?assignee=${other.id}`}>See their tasks</Link>}</> : <>
        {c.projectId && <Link className="btn ghost" to={`/tasks?project=${c.projectId}`}><Icon name="folder" />Open the project</Link>}
        <div><h3 className="details-h">{people.length} member{people.length === 1 ? '' : 's'}</h3>
          {people.map(m => row(m, m.id !== me?.memberId && m.status === 'Active' && <button type="button" className="round-btn" aria-label={`Message ${m.name}`} title={`Message ${m.name}`} onClick={() => onDirect(m.id)}><Icon name="chat" size={17} /></button>))}</div></>}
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
          {shown.map((m, i) => <button key={m.id} type="button" className={'person-line' + (i === at ? ' at' : '')} onMouseMove={() => setAt(i)} onClick={() => onPick(m.id)}><Avatar name={m.name} color={m.avatarColor} size={38} /><span><b>{m.name}</b><small>{m.title || m.role}</small></span></button>)}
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
