import { useCallback, useEffect, useLayoutEffect, useRef, useState, type RefObject } from 'react'
import { Link, Navigate, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { HubConnectionBuilder, LogLevel, type HubConnection } from '@microsoft/signalr'
import { api, del, get, getToken, patch, post } from '../api'
import { CallCard, CallDialog, EmojiStickerPanel, FileCard, LockDialog, MessageText, QUICK, VideoIcon } from '../chat/parts'
import { detect, extOf, findSecret, lock, MAX_FILE, size } from '../chat/secure'
import { Sticker } from '../chat/Stickers'
import { Page } from '../Shell'
import { ago, firstName, todayIso, useAction, useAuth, useData, useDirectory, useFestival, useToast } from '../lib'
import type { Attachment, Conversation, Message, Reaction } from '../types'
import { Avatar, Empty, Icon, Loading, Modal } from '../ui'

interface HubEvents { onMessage: (m: Message) => void; onDeleted: (id: string) => void; onChanged: (m: Message) => void; onReactions: (id: string, r: Reaction[]) => void; onTyping: (conversationId: string, memberId: string) => void }
function useChatHub(events: HubEvents) {
  const [hub, setHub] = useState<HubConnection | null>(null)
  const handlers = useRef(events)
  useLayoutEffect(() => { handlers.current = events })
  useEffect(() => {
    const c = new HubConnectionBuilder().withUrl('/hubs/chat', { accessTokenFactory: () => getToken() ?? '' })
      .withAutomaticReconnect().configureLogging(LogLevel.Warning).build()
    c.on('message', (m: Message) => handlers.current.onMessage(m))
    c.on('changed', (m: Message) => handlers.current.onChanged(m))
    c.on('reactions', (x: { id: string; reactions: Reaction[] }) => handlers.current.onReactions(x.id, x.reactions))
    c.on('typing', (x: { conversationId: string; memberId: string }) => handlers.current.onTyping(x.conversationId, x.memberId))
    c.on('deleted', (x: { id: string }) => handlers.current.onDeleted(x.id))
    // Start on the next tick, so a mount that is immediately undone (React strict mode, fast navigation) never opens a socket.
    let stopped = false
    const t = setTimeout(() => { if (!stopped) c.start().then(() => setHub(c)).catch(() => setHub(null)) }, 0)
    return () => { stopped = true; clearTimeout(t); c.stop() }
  }, [])
  return hub
}

function MessageItem({ m, onThread, onDelete, onReact, onEdit, mine }: { m: Message; onThread?: () => void; onDelete?: () => void; onReact?: (emoji: string) => void; onEdit?: (body: string) => Promise<unknown>; mine: boolean }) {
  const { byId } = useDirectory()
  const { me } = useAuth()
  const [picking, setPicking] = useState(false)
  const [editing, setEditing] = useState<string | null>(null)
  const a = byId(m.authorMemberId)
  const editable = mine && onEdit && !m.deleted && !m.sticker && !m.callUrl && !!m.body
  return (
    <div className="msg">
      <Avatar name={a?.name} color={a?.avatarColor} size={36} />
      <div style={{ flex: 1, minWidth: 0 }}>
        <div><b>{a?.name ?? 'Someone'}</b> <span className="small muted">{ago(m.createdAt)}{m.editedAt && !m.deleted && ' · edited'}</span></div>
        {m.deleted ? <div className="muted small">Message deleted</div> : editing !== null ? (
          <form className="stack" style={{ gap: 8 }} onSubmit={async e => { e.preventDefault(); if (editing.trim() && await onEdit!(editing.trim())) setEditing(null) }}>
            <textarea className="textarea" autoFocus value={editing} maxLength={MAX_TEXT} onChange={e => setEditing(e.target.value)} aria-label="Edit message" onKeyDown={e => { if (e.key === 'Escape') setEditing(null) }} />
            <span style={{ display: 'flex', gap: 8 }}><button className="btn small">Save</button><button type="button" className="btn small ghost" onClick={() => setEditing(null)}>Cancel</button></span></form>
        ) : <>
          {m.body && <MessageText body={m.body} />}
          {m.sticker && <Sticker name={m.sticker} />}
          {m.callUrl && <CallCard m={m} mine={mine} name={firstName(a?.name) || 'Someone'} />}
          {m.attachments.length > 0 && <div className="files">{m.attachments.map(f => <FileCard key={f.id} a={f} />)}</div>}
        </>}
        {m.sharedTask && <Link to={`/tasks/${m.sharedTask.id}`} className="card" style={{ display: 'inline-flex', gap: 8, marginTop: 6, border: '1px solid var(--line)' }}><span className="small muted">{m.sharedTask.key}</span>{m.sharedTask.title}</Link>}
        {!m.deleted && m.reactions.length > 0 && <div className="reactions">{m.reactions.map(r => {
          const who = r.memberIds.map(id => id === me?.memberId ? 'You' : firstName(byId(id)?.name) || 'Someone').join(', ')
          return <button key={r.emoji} type="button" className={r.memberIds.includes(me?.memberId ?? '') ? 'on' : ''} title={who} aria-label={`${r.emoji} ${r.memberIds.length}, ${who}`} disabled={!onReact} onClick={() => onReact?.(r.emoji)}>{r.emoji} {r.memberIds.length}</button>
        })}</div>}
        {!m.deleted && editing === null && <div className="msg-actions">
          {onReact && (picking ? <span className="quick">{QUICK.map(e => <button key={e} type="button" aria-label={`React ${e}`} onClick={() => { onReact(e); setPicking(false) }}>{e}</button>)}<button type="button" aria-label="Close reactions" onClick={() => setPicking(false)}><Icon name="x" size={14} /></button></span>
            : <button type="button" className="link-btn small" onClick={() => setPicking(true)}>React</button>)}
          {onThread && <button className="link-btn small" onClick={onThread}>{m.replyCount ? `${m.replyCount} repl${m.replyCount === 1 ? 'y' : 'ies'}` : 'Reply in thread'}</button>}
          {editable && <button className="link-btn small muted" onClick={() => setEditing(m.body)}>Edit</button>}
          {mine && onDelete && <button className="link-btn small muted" onClick={onDelete}>Delete</button>}
        </div>}
      </div>
    </div>
  )
}

const MAX_TEXT = 4000
interface Draft { key: number; file: File; password: string; days: number }
interface Outgoing { body: string; sticker?: string; files: Draft[] }
let draftKey = 0

function Composer({ onSend, onTyping, placeholder, dropRef }: { onSend: (m: Outgoing) => Promise<boolean>; onTyping?: () => void; placeholder: string; dropRef?: RefObject<HTMLElement | null> }) {
  const [text, setText] = useState('')
  const [files, setFiles] = useState<Draft[]>([])
  const [busy, setBusy] = useState(false)
  const [panel, setPanel] = useState(false)
  const [locking, setLocking] = useState<Draft | null>(null)
  const [dismissed, setDismissed] = useState('')
  const box = useRef<HTMLTextAreaElement>(null)
  const pick = useRef<HTMLInputElement>(null)
  const typed = useRef(0)
  const toast = useToast()
  const festival = useFestival()

  const add = useCallback((list: File[]) => {
    const ok = list.filter(f => f.size > 0 && f.size <= MAX_FILE)
    if (ok.length < list.length) toast('Files can be up to 25 MB, and not empty.', true)
    setFiles(old => { const all = [...old, ...ok.map(file => ({ key: ++draftKey, file, password: '', days: 0 }))]; if (all.length > 10) toast('Send up to 10 files at a time.', true); return all.slice(0, 10) })
  }, [toast])
  const asFile = (content: string, ext: string, protect = false) => {
    const d: Draft = { key: ++draftKey, file: new File([content], ext === 'json' ? 'data.json' : `snippet.${ext}`, { type: ext === 'json' ? 'application/json' : 'text/plain' }), password: '', days: protect ? 1 : 0 }
    setFiles(f => [...f, d].slice(0, 10)); setText('')
    if (protect) setLocking(d)
  }
  // Files dropped anywhere on the conversation.
  useEffect(() => {
    const el = dropRef?.current
    if (!el) return
    const over = (e: DragEvent) => { if (e.dataTransfer?.types.includes('Files')) { e.preventDefault(); el.classList.add('dropping') } }
    const out = (e: DragEvent) => { if (!el.contains(e.relatedTarget as Node)) el.classList.remove('dropping') }
    const drop = (e: DragEvent) => { el.classList.remove('dropping'); if (e.dataTransfer?.files.length) { e.preventDefault(); add([...e.dataTransfer.files]) } }
    el.addEventListener('dragover', over); el.addEventListener('dragleave', out); el.addEventListener('drop', drop)
    return () => { el.removeEventListener('dragover', over); el.removeEventListener('dragleave', out); el.removeEventListener('drop', drop) }
  }, [dropRef, add])

  const send = async (sticker?: string) => {
    if (busy || (!sticker && !text.trim() && !files.length)) return
    setBusy(true)
    try { if (await onSend(sticker ? { body: '', sticker, files: [] } : { body: text.trim(), files })) { if (sticker) setPanel(false); else { setText(''); setFiles([]); setDismissed('') } } } finally { setBusy(false) }
  }
  const insert = (e: string) => {
    const at = box.current?.selectionStart ?? text.length
    setText(t => (t.slice(0, at) + e + t.slice(at)).slice(0, MAX_TEXT))
    requestAnimationFrame(() => box.current?.setSelectionRange(at + e.length, at + e.length))
  }
  const secret = findSecret(text), found = detect(text)
  const hint = dismissed === text ? null : secret ? 'secret' : found ? 'code' : null
  const close = useCallback(() => setPanel(false), [])
  return (
    <div className="composer-wrap">
      {panel && <EmojiStickerPanel today={todayIso()} festival={festival?.key} onEmoji={insert} onSticker={send} onClose={close} />}
      {hint === 'secret' && <div className="hint-bar warn" role="status"><Icon name="lock" size={16} /><span>This looks like it contains {secret}. Everyone in this chat could copy it.</span>
        <button type="button" className="btn small" onClick={() => asFile(found?.content ?? text, found?.ext ?? 'txt', true)}>Lock with a password</button><button type="button" className="link-btn small" onClick={() => setDismissed(text)}>Send anyway</button></div>}
      {hint === 'code' && found && <div className="hint-bar" role="status"><Icon name="list" size={16} /><span>This looks like {found.label}.</span>
        <button type="button" className="btn small" onClick={() => asFile(found.content, found.ext)}>Send as .{found.ext} file</button><button type="button" className="link-btn small" onClick={() => setDismissed(text)}>Keep as text</button></div>}
      {files.length > 0 && <div className="drafts">{files.map(d => <div key={d.key} className="draft">
        <span className={'file-kind' + (d.password ? ' locked' : '')}>{d.password ? <Icon name="lock" size={16} /> : extOf(d.file.name) || 'file'}</span>
        <span className="draft-name"><b>{d.file.name}</b><span className="small muted">{size(d.file.size)}{d.password && ' · locked'}{d.days > 0 && ` · erased after ${d.days} day${d.days > 1 ? 's' : ''}`}</span></span>
        <button type="button" className="btn small ghost" onClick={() => setLocking(d)}>{d.password ? 'Change' : 'Protect'}</button>
        <button type="button" className="icon-btn plain" aria-label={`Remove ${d.file.name}`} onClick={() => setFiles(f => f.filter(x => x.key !== d.key))}><Icon name="x" size={16} /></button></div>)}</div>}
      <form className="composer" onSubmit={e => { e.preventDefault(); send() }}>
        <input ref={pick} type="file" multiple hidden onChange={e => { add([...(e.target.files ?? [])]); e.target.value = '' }} aria-label="Choose files" />
        <button type="button" className="icon-btn plain" aria-label="Attach files" title="Attach files" onClick={() => pick.current?.click()}><Icon name="plus" /></button>
        <textarea ref={box} value={text} placeholder={placeholder} aria-label={placeholder} rows={1}
          onChange={e => { setText(e.target.value.slice(0, MAX_TEXT)); if (Date.now() - typed.current > 2500) { typed.current = Date.now(); onTyping?.() } }}
          onPaste={e => {
            const f = [...e.clipboardData.files]; if (f.length) { e.preventDefault(); add(f); return }
            const t = e.clipboardData.getData('text')
            if (t.length + text.length > MAX_TEXT) { e.preventDefault(); const k = detect(t); if (findSecret(t)) asFile(k?.content ?? t, k?.ext ?? 'txt', true); else asFile(k?.content ?? t, k?.ext ?? 'txt'); toast('That was long, so it became a file.') }
          }}
          onKeyDown={e => { if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); if (hint !== 'secret') send() } }} />
        <button type="button" data-panel-button className="icon-btn plain" aria-label="Emoji and stickers" title="Emoji and stickers" aria-expanded={panel} onClick={() => setPanel(p => !p)}><svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" aria-hidden="true"><circle cx="12" cy="12" r="9" /><path d="M8.5 14q3.5 4 7 0M9 9.5h.01M15 9.5h.01" /></svg></button>
        <button className="btn small" disabled={(!text.trim() && !files.length) || busy || hint === 'secret'} aria-label="Send">{busy ? '…' : <Icon name="send" size={16} />}</button>
      </form>
      {locking && <LockDialog name={locking.file.name} password={locking.password} days={locking.days} onClose={() => setLocking(null)}
        onSave={(password, days) => { setFiles(f => f.map(x => x.key === locking.key ? { ...x, password, days } : x)); setLocking(null) }} />}
    </div>
  )
}

const NARROW = '(max-width: 1100px)'
function useNarrow() {
  const [narrow, setNarrow] = useState(() => matchMedia(NARROW).matches)
  useEffect(() => {
    const q = matchMedia(NARROW); const on = () => setNarrow(q.matches)
    q.addEventListener('change', on)
    return () => q.removeEventListener('change', on)
  }, [])
  return narrow
}

const summary = (m: Message) => (m.body || (m.callUrl ? 'Started a call' : m.sticker ? 'Sent a sticker' : m.attachments.length ? 'Sent a file' : '')).slice(0, 80)

export default function Messages() {
  const { me } = useAuth()
  const { members, byId } = useDirectory()
  const [params, setParams] = useSearchParams()
  const { data: convos, setData: setConvos, loading } = useData<Conversation[]>('/conversations')
  // Wide screens show the list and a chat side by side. Narrow ones show one at a time, so nothing is opened (or marked read) unasked.
  const narrow = useNarrow()
  const activeId = params.get('c') ?? (narrow ? null : convos?.[0]?.id) ?? null
  const active = convos?.find(c => c.id === activeId)
  const [msgs, setMsgs] = useState<Message[] | null>(null)
  const [threadOf, setThreadOf] = useState<Message | null>(null)
  const [replies, setReplies] = useState<Message[]>([])
  const [newOpen, setNewOpen] = useState(false)
  const { run } = useAction()
  const bottom = useRef<HTMLDivElement>(null)

  const [typing, setTyping] = useState<{ id: string; name: string } | null>(null)
  const typingOff = useRef<ReturnType<typeof setTimeout>>(undefined)
  const [calling, setCalling] = useState(params.get('call') === '1')
  const pane = useRef<HTMLElement>(null)
  const everywhere = (id: string, change: (m: Message) => Message) => {
    setMsgs(l => l?.map(x => x.id === id ? change(x) : x) ?? null); setReplies(l => l.map(x => x.id === id ? change(x) : x)); setThreadOf(t => t?.id === id ? change(t) : t)
  }

  const hub = useChatHub({
    onMessage: m => {
      if (m.conversationId === activeId) setTyping(null)
      if (m.conversationId === activeId) {
        if (m.parentMessageId) {
          // Our own replies were already counted when we sent them.
          if (m.authorMemberId !== me?.memberId) setMsgs(list => list?.map(x => (x.id === m.parentMessageId ? { ...x, replyCount: x.replyCount + 1 } : x)) ?? null)
          if (threadOf?.id === m.parentMessageId) setReplies(r => (r.some(x => x.id === m.id) ? r : [...r, m]))
        } else setMsgs(list => (list && !list.some(x => x.id === m.id) ? [...list, m] : list))
      }
      setConvos(list => list?.map(c => (c.id === m.conversationId ? { ...c, preview: summary(m), lastAt: m.createdAt, unread: c.id === activeId || m.authorMemberId === me?.memberId ? 0 : c.unread + 1 } : c))
        .sort((a, b) => b.lastAt.localeCompare(a.lastAt)) ?? null)
    },
    onDeleted: id => everywhere(id, x => ({ ...x, deleted: true, body: '', sticker: null, callUrl: null, attachments: [], reactions: [] })),
    onChanged: m => everywhere(m.id, x => ({ ...x, body: m.body, editedAt: m.editedAt })),
    onReactions: (id, reactions) => everywhere(id, x => ({ ...x, reactions })),
    onTyping: (cid, who) => { if (cid !== activeId) return; setTyping({ id: who, name: firstName(byId(who)?.name) || 'Someone' }); clearTimeout(typingOff.current); typingOff.current = setTimeout(() => setTyping(null), 4000) },
  })

  useEffect(() => {
    if (!activeId) return
    setMsgs(null); setThreadOf(null)
    get<Message[]>(`/conversations/${activeId}/messages`).then(m => { setMsgs(m); dispatchEvent(new Event('pt:unread')) }).catch(() => setMsgs([]))
    setConvos(list => list?.map(c => (c.id === activeId ? { ...c, unread: 0 } : c)) ?? null)
  }, [activeId, setConvos])
  useEffect(() => {
    if (!hub || !activeId) return
    hub.invoke('Join', activeId).catch(() => {})
    return () => { hub.invoke('Leave', activeId).catch(() => {}) }
  }, [hub, activeId])
  // Scroll only the message list, never the page: otherwise the header jumps away on phones.
  useEffect(() => { const box = bottom.current?.parentElement; if (box) box.scrollTop = box.scrollHeight }, [msgs?.length])

  const openThread = async (m: Message) => {
    setThreadOf(m); setReplies([])
    const r = await get<{ parent: Message; replies: Message[] }>(`/messages/${m.id}/thread`); setReplies(r.replies)
  }
  const show = (m: Message) => {
    if (m.parentMessageId) { setReplies(r => (r.some(x => x.id === m.id) ? r : [...r, m])); setMsgs(l => l?.map(x => (x.id === m.parentMessageId ? { ...x, replyCount: x.replyCount + 1 } : x)) ?? null) }
    else setMsgs(l => (l && !l.some(x => x.id === m.id) ? [...l, m] : l))
    setConvos(list => list?.map(c => (c.id === m.conversationId ? { ...c, preview: summary(m), lastAt: m.createdAt } : c)).sort((a, b) => b.lastAt.localeCompare(a.lastAt)) ?? null)
  }
  const send = async (out: Outgoing, parentMessageId?: string) => !!await run(async () => {
    const uploaded: Attachment[] = []
    try {
      for (const d of out.files) {
        const plain = await d.file.arrayBuffer()
        const q = new URLSearchParams({ name: d.file.name, type: d.file.type || 'application/octet-stream', locked: String(!!d.password), ...(d.days ? { expiresInDays: String(d.days) } : {}) })
        uploaded.push(await api<Attachment>(`/conversations/${activeId}/attachments?${q}`, { method: 'POST', headers: { 'Content-Type': 'application/octet-stream' }, body: new Blob([d.password ? await lock(plain, d.password) : plain]) }))
      }
      show(await post<Message>(`/conversations/${activeId}/messages`, { body: out.body, sticker: out.sticker, attachmentIds: uploaded.map(a => a.id), parentMessageId }))
    } catch (e) { uploaded.forEach(a => del(`/attachments/${a.id}`).catch(() => {})); throw e }
    return true
  })
  const react = (m: Message) => (emoji: string) => { run(async () => { const reactions = await post<Reaction[]>(`/messages/${m.id}/reactions`, { emoji }); everywhere(m.id, x => ({ ...x, reactions })) }) }
  const edit = (m: Message) => (body: string) => run(async () => { const n = await patch<Message>(`/messages/${m.id}`, { body }); everywhere(m.id, x => ({ ...x, body: n.body, editedAt: n.editedAt })); return true })
  const erase = (m: Message) => () => { if (confirm('Delete this message for everyone? Its files are erased too.')) run(() => del(`/messages/${m.id}`)) }
  // "Call the team" and "Open chat" on a project come here as ?p=<project>.
  const projectId = params.get('p')
  useEffect(() => {
    if (!projectId || !convos) return
    const c = convos.find(x => x.projectId === projectId)
    setParams(c ? { c: c.id } : {}, { replace: true })
  }, [projectId, convos, setParams])
  const title = (c: Conversation) => (c.kind === 'Direct' ? byId(c.otherMemberId)?.name ?? c.title : c.title)

  return (
    <Page compact chatting={narrow && !!activeId} eyebrow="Messages" title={active ? title(active) : 'Messages'} subtitle={narrow && activeId ? undefined : 'Project chats and direct messages. Everything is encrypted when stored.'}
      actions={<>
        {narrow && activeId && <button className="btn on-dark-ghost chat-back" onClick={() => setParams({}, { replace: true })}><Icon name="back" size={16} />All chats</button>}
        {active && <button className="btn on-dark-ghost" onClick={() => setCalling(true)} aria-label={`Call ${title(active)}`}><VideoIcon /><span className="call-word">Call</span></button>}
        {!(narrow && activeId) && <button className="btn light" onClick={() => setNewOpen(true)}><Icon name="plus" />New message</button>}
      </>}>
      {loading ? <Loading /> : !convos?.length ? (
        <Empty title="No conversations yet" action={<button className="btn" onClick={() => setNewOpen(true)}>Message someone</button>}>Every project gets its own chat. You can also message anyone in your team directly.</Empty>
      ) : (
        <div className={'chat' + (threadOf ? '' : ' no-thread')}>
          {(!narrow || !activeId) && <nav className="panel" style={{ padding: 12, gap: 4 }} aria-label="Conversations">
            {convos.map(c => (
              <button key={c.id} className={'convo' + (c.id === activeId ? ' on' : '')} onClick={() => setParams({ c: c.id }, { replace: true })} aria-current={c.id === activeId}>
                {c.kind === 'Direct' ? <Avatar name={title(c)} color={byId(c.otherMemberId)?.avatarColor} size={38} />
                  : <span className="avatar" style={{ width: 38, height: 38, borderRadius: 12, background: c.color ?? 'var(--lavender)' }}>#</span>}
                <span style={{ flex: 1, minWidth: 0 }}>
                  <span style={{ display: 'flex', justifyContent: 'space-between', gap: 6 }}><b style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>{title(c)}</b><span className="small muted" style={{ whiteSpace: "nowrap" }}>{ago(c.lastAt)}</span></span>
                  <span className="small muted" style={{ display: 'block', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>{c.preview || 'No messages yet'}</span>
                </span>
                {c.unread > 0 && <span className="pill coral" style={{ padding: '2px 8px' }}>{c.unread}</span>}
              </button>
            ))}
          </nav>}

          {(!narrow || activeId) && <section ref={pane} className="panel white chat-pane" style={{ padding: 16 }} aria-label="Messages">
            <div className="msg-list">
              {!msgs ? <Loading rows={2} /> : msgs.length === 0 ? <p className="muted">Say hello 👋</p> :
                msgs.map(m => <MessageItem key={m.id} m={m} mine={m.authorMemberId === me?.memberId} onThread={() => openThread(m)} onReact={react(m)} onEdit={edit(m)} onDelete={erase(m)} />)}
              <div ref={bottom} />
            </div>
            <div className="typing small muted" aria-live="polite">{typing && `${typing.name} is typing…`}</div>
            {activeId && <Composer key={activeId} onSend={b => send(b)} onTyping={() => { hub?.invoke('Typing', activeId).catch(() => {}) }} dropRef={pane} placeholder={`Message ${active ? title(active) : ''}`} />}
            <span className="small muted hide-phone">Mention someone with @ and their first name, e.g. @{firstName(members.find(m => m.id !== me?.memberId)?.name) || 'Priya'}. Enter sends, Shift+Enter adds a line. Drop files anywhere here.</span>
          </section>}

          {threadOf && (
            <section className="panel thread-pane" aria-label="Thread">
              <div className="spread"><h2 style={{ fontSize: 20 }}>Thread</h2><button className="icon-btn" style={{ background: '#fff', color: 'var(--ink)' }} onClick={() => setThreadOf(null)} aria-label="Close thread"><Icon name="x" /></button></div>
              <MessageItem m={threadOf} mine={false} />
              <div style={{ borderTop: '1px solid var(--line)', paddingTop: 8, overflowY: 'auto', maxHeight: '48vh' }}>
                {replies.map(r => <MessageItem key={r.id} m={r} mine={r.authorMemberId === me?.memberId} onReact={react(r)} onEdit={edit(r)} onDelete={erase(r)} />)}
              </div>
              <Composer onSend={b => send(b, threadOf.id)} placeholder="Reply in thread" />
            </section>
          )}
        </div>
      )}
      {calling && active && <CallDialog title={title(active)} conversationId={active.id} onStarted={show} onClose={() => { setCalling(false); if (params.get('call')) setParams({ c: active.id }, { replace: true }) }} />}
      {newOpen && <Modal title="New message" onClose={() => setNewOpen(false)}>
        <div className="stack" style={{ gap: 6, maxHeight: 420, overflow: 'auto' }}>
          {members.filter(m => m.id !== me?.memberId && m.status === 'Active').map(m => (
            <button key={m.id} className="convo" onClick={() => run(async () => {
              const c = await post<{ id: string }>('/conversations/direct', { memberId: m.id })
              setConvos(await get<Conversation[]>('/conversations')); setParams({ c: c.id }); setNewOpen(false)
            })}><Avatar name={m.name} color={m.avatarColor} /><span><b>{m.name}</b><div className="small muted">{m.title || m.role}</div></span></button>
          ))}
          {members.filter(m => m.id !== me?.memberId && m.status === 'Active').length === 0 && <p className="muted">No one else has joined yet.</p>}
        </div>
      </Modal>}
    </Page>
  )
}

/** Google sends people back here after they allow Meet links. */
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
    run(() => post('/meet/connect', { code, state }), 'Google connected. Calls are one tap now.').finally(() => nav(back, { replace: true }))
  }, [params, nav, run])
  return <Page compact eyebrow="Messages" title="Connecting Google…"><Loading rows={1} /></Page>
}

/** Older notifications linked to /messages/<id>. */
export function OldChatLink() { const { id } = useParams(); return <Navigate to={`/messages?c=${id}`} replace /> }
