import { useEffect, useRef, useState, useLayoutEffect } from 'react'
import { useSearchParams } from 'react-router-dom'
import { HubConnectionBuilder, LogLevel, type HubConnection } from '@microsoft/signalr'
import { del, get, getToken, post } from '../api'
import { Page } from '../Shell'
import { ago, firstName, useAction, useAuth, useData, useDirectory } from '../lib'
import type { Conversation, Message } from '../types'
import { Avatar, Empty, Icon, Loading, Modal } from '../ui'

function useChatHub(onMessage: (m: Message) => void, onDeleted: (id: string) => void) {
  const [hub, setHub] = useState<HubConnection | null>(null)
  const handlers = useRef({ onMessage, onDeleted })
  useLayoutEffect(() => { handlers.current = { onMessage, onDeleted } })
  useEffect(() => {
    const c = new HubConnectionBuilder().withUrl('/hubs/chat', { accessTokenFactory: () => getToken() ?? '' })
      .withAutomaticReconnect().configureLogging(LogLevel.Warning).build()
    c.on('message', (m: Message) => handlers.current.onMessage(m))
    c.on('deleted', (x: { id: string }) => handlers.current.onDeleted(x.id))
    // Start on the next tick, so a mount that is immediately undone (React strict mode, fast navigation) never opens a socket.
    let stopped = false
    const t = setTimeout(() => { if (!stopped) c.start().then(() => setHub(c)).catch(() => setHub(null)) }, 0)
    return () => { stopped = true; clearTimeout(t); c.stop() }
  }, [])
  return hub
}

function MessageItem({ m, onThread, onDelete, mine }: { m: Message; onThread?: () => void; onDelete?: () => void; mine: boolean }) {
  const { byId } = useDirectory()
  const a = byId(m.authorMemberId)
  return (
    <div className="msg">
      <Avatar name={a?.name} color={a?.avatarColor} size={36} />
      <div style={{ flex: 1, minWidth: 0 }}>
        <div><b>{a?.name ?? 'Someone'}</b> <span className="small muted">{ago(m.createdAt)}</span></div>
        {m.deleted ? <div className="muted small">Message deleted</div> : <div className="msg-body">{m.body}</div>}
        {m.sharedTask && <a href={`/tasks/${m.sharedTask.id}`} className="card" style={{ display: 'inline-flex', gap: 8, marginTop: 6, border: '1px solid var(--line)' }}><span className="small muted">{m.sharedTask.key}</span>{m.sharedTask.title}</a>}
        <div style={{ display: 'flex', gap: 14, marginTop: 4 }}>
          {onThread && !m.deleted && <button className="link-btn small" onClick={onThread}>{m.replyCount ? `${m.replyCount} repl${m.replyCount === 1 ? 'y' : 'ies'}` : 'Reply in thread'}</button>}
          {mine && onDelete && !m.deleted && <button className="link-btn small muted" onClick={onDelete}>Delete</button>}
        </div>
      </div>
    </div>
  )
}

function Composer({ onSend, placeholder }: { onSend: (text: string) => Promise<unknown>; placeholder: string }) {
  const [text, setText] = useState('')
  const [busy, setBusy] = useState(false)
  const send = async () => { if (!text.trim() || busy) return; setBusy(true); try { await onSend(text.trim()); setText('') } finally { setBusy(false) } }
  return (
    <form className="composer" onSubmit={e => { e.preventDefault(); send() }}>
      <textarea value={text} onChange={e => setText(e.target.value)} placeholder={placeholder} aria-label={placeholder} rows={1} maxLength={5000}
        onKeyDown={e => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); send() } }} />
      <button className="btn small" disabled={!text.trim() || busy} aria-label="Send"><Icon name="send" size={16} /></button>
    </form>
  )
}

export default function Messages() {
  const { me } = useAuth()
  const { members, byId } = useDirectory()
  const [params, setParams] = useSearchParams()
  const { data: convos, setData: setConvos, loading } = useData<Conversation[]>('/conversations')
  const activeId = params.get('c') ?? convos?.[0]?.id ?? null
  const active = convos?.find(c => c.id === activeId)
  const [msgs, setMsgs] = useState<Message[] | null>(null)
  const [threadOf, setThreadOf] = useState<Message | null>(null)
  const [replies, setReplies] = useState<Message[]>([])
  const [newOpen, setNewOpen] = useState(false)
  const { run } = useAction()
  const bottom = useRef<HTMLDivElement>(null)

  const hub = useChatHub(
    m => {
      if (m.conversationId === activeId) {
        if (m.parentMessageId) {
          // Our own replies were already counted when we sent them.
          if (m.authorMemberId !== me?.memberId) setMsgs(list => list?.map(x => (x.id === m.parentMessageId ? { ...x, replyCount: x.replyCount + 1 } : x)) ?? null)
          if (threadOf?.id === m.parentMessageId) setReplies(r => (r.some(x => x.id === m.id) ? r : [...r, m]))
        } else setMsgs(list => (list && !list.some(x => x.id === m.id) ? [...list, m] : list))
      }
      setConvos(list => list?.map(c => (c.id === m.conversationId ? { ...c, preview: m.body.slice(0, 80), lastAt: m.createdAt, unread: c.id === activeId || m.authorMemberId === me?.memberId ? 0 : c.unread + 1 } : c))
        .sort((a, b) => b.lastAt.localeCompare(a.lastAt)) ?? null)
    },
    id => { setMsgs(l => l?.map(x => (x.id === id ? { ...x, deleted: true, body: '' } : x)) ?? null); setReplies(l => l.map(x => (x.id === id ? { ...x, deleted: true, body: '' } : x))) },
  )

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
  useEffect(() => { bottom.current?.scrollIntoView({ block: 'end' }) }, [msgs?.length])

  const openThread = async (m: Message) => {
    setThreadOf(m); setReplies([])
    const r = await get<{ parent: Message; replies: Message[] }>(`/messages/${m.id}/thread`); setReplies(r.replies)
  }
  const send = (body: string, parentMessageId?: string) => run(async () => {
    const m = await post<Message>(`/conversations/${activeId}/messages`, { body, parentMessageId })
    if (parentMessageId) { setReplies(r => (r.some(x => x.id === m.id) ? r : [...r, m])); setMsgs(l => l?.map(x => (x.id === parentMessageId ? { ...x, replyCount: x.replyCount + 1 } : x)) ?? null) }
    else setMsgs(l => (l && !l.some(x => x.id === m.id) ? [...l, m] : l))
    setConvos(list => list?.map(c => (c.id === m.conversationId ? { ...c, preview: m.body.slice(0, 80), lastAt: m.createdAt } : c))
      .sort((a, b) => b.lastAt.localeCompare(a.lastAt)) ?? null)
  })
  const title = (c: Conversation) => (c.kind === 'Direct' ? byId(c.otherMemberId)?.name ?? c.title : c.title)

  return (
    <Page compact eyebrow="Messages" title={active ? title(active) : 'Messages'} subtitle="Project chats and direct messages. Everything is encrypted when stored."
      actions={<button className="btn light" onClick={() => setNewOpen(true)}><Icon name="plus" />New message</button>}>
      {loading ? <Loading /> : !convos?.length ? (
        <Empty title="No conversations yet" action={<button className="btn" onClick={() => setNewOpen(true)}>Message someone</button>}>Every project gets its own chat. You can also message anyone in your team directly.</Empty>
      ) : (
        <div className={'chat' + (threadOf ? '' : ' no-thread')}>
          <nav className="panel" style={{ padding: 12, gap: 4 }} aria-label="Conversations">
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
          </nav>

          <section className="panel white" style={{ padding: 16 }} aria-label="Messages">
            <div style={{ flex: 1, overflowY: 'auto', maxHeight: '62vh', display: 'flex', flexDirection: 'column', gap: 2 }}>
              {!msgs ? <Loading rows={2} /> : msgs.length === 0 ? <p className="muted">Say hello 👋</p> :
                msgs.map(m => <MessageItem key={m.id} m={m} mine={m.authorMemberId === me?.memberId} onThread={() => openThread(m)}
                  onDelete={() => { if (confirm('Delete this message for everyone?')) run(() => del(`/messages/${m.id}`)) }} />)}
              <div ref={bottom} />
            </div>
            {activeId && <Composer onSend={b => send(b)} placeholder={`Message ${active ? title(active) : ''}`} />}
            <span className="small muted">Mention someone with @ and their first name, e.g. @{firstName(members.find(m => m.id !== me?.memberId)?.name) || 'Priya'}. Enter sends, Shift+Enter adds a line.</span>
          </section>

          {threadOf && (
            <section className="panel thread-pane" aria-label="Thread">
              <div className="spread"><h2 style={{ fontSize: 20 }}>Thread</h2><button className="icon-btn" style={{ background: '#fff', color: 'var(--ink)' }} onClick={() => setThreadOf(null)} aria-label="Close thread"><Icon name="x" /></button></div>
              <MessageItem m={threadOf} mine={false} />
              <div style={{ borderTop: '1px solid var(--line)', paddingTop: 8, overflowY: 'auto', maxHeight: '48vh' }}>
                {replies.map(r => <MessageItem key={r.id} m={r} mine={r.authorMemberId === me?.memberId} onDelete={() => run(() => del(`/messages/${r.id}`))} />)}
              </div>
              <Composer onSend={b => send(b, threadOf.id)} placeholder="Reply in thread" />
            </section>
          )}
        </div>
      )}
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
