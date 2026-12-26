import { useRef, useState, type MouseEvent, type PointerEvent } from 'react'
import { Link } from 'react-router-dom'
import { Popover } from '../controls'
import { can, firstName, useAuth, useDirectory, useToast } from '../lib'
import { put } from '../api'
import { useMentionNames } from '../mention'
import { useCreate } from '../popups'
import type { Message } from '../types'
import { Avatar, Icon } from '../ui'
import { FileCard } from '../files/parts'
import { CallCard, EmojiGrid, MessageText, QUICK, SmileIcon } from './parts'
import { QuoteBox } from './Quote'
import { type Status, Ticks, WORDS } from './receipts'
import { Sticker } from './Stickers'
import { clock, full, MAX_TEXT, when } from './text'
import { useBlocked } from '../safety'

export interface MessageActions { thread?: (m: Message) => void; remove?: (m: Message) => void; react?: (m: Message, emoji: string) => void; edit?: (m: Message, body: string) => Promise<unknown>; info?: (m: Message) => void; unread?: (m: Message) => void
  /** Answer with a quote. */ reply?: (m: Message) => void; pin?: (m: Message) => void; /** Tell the admins. */ report?: (m: Message) => void; forward?: (m: Message) => void; /** Show a message quoted by another one. */ show?: (m: { id: string; parentMessageId: string | null }) => void }
/** How far your own message got. `line` stands under your newest one in a group; `retry` and `drop` belong to one that wasn't sent. */
export interface Progress { status: Status; show: boolean; line?: { text: string; people: string[] }; why?: string; retry?: () => void; drop?: () => void }

export function MessageItem({ m, on, joined, projectId, last, sent }: { /** only for your own */ sent?: Progress; m: Message; on: MessageActions; /** shown without name and picture */ joined?: boolean; projectId?: string | null; last?: boolean }) {
  const { byId } = useDirectory()
  const { me } = useAuth()
  const create = useCreate()
  const toast = useToast()
  const [pop, setPop] = useState<'react' | 'more' | 'all' | null>(null)
  const [editing, setEditing] = useState<string | null>(null)
  const row = useRef<HTMLDivElement>(null), anchor = useRef<HTMLElement | null>(null)
  const press = useRef<{ t?: ReturnType<typeof setTimeout>; x: number; y: number; touch: boolean; held: boolean; typing: boolean; pulled?: number }>({ x: 0, y: 0, touch: false, held: false, typing: false })
  const a = byId(m.authorMemberId), mine = m.authorMemberId === me?.memberId, name = a?.name ?? 'Someone'
  const [unfolded, setUnfolded] = useState(false), blocked = useBlocked().has(m.authorMemberId) && !mine, folded = blocked && !unfolded && !m.deleted
  const waiting = sent?.status === 'sending' || sent?.status === 'failed'
  const live = !m.deleted && !folded && editing === null && !waiting
  const names = useMentionNames(m.mentionIds, m.mentionsAll), tome = !mine && (m.mentionsAll || !!m.mentionIds?.includes(me?.memberId ?? ''))
  const editable = mine && !!on.edit && !m.sticker && !m.callUrl && !!m.body
  const open = (what: 'react' | 'more' | 'all', at: HTMLElement) => { anchor.current = at; setPop(p => (p === what ? null : what)) }
  const react = (e: string) => { setPop(null); on.react?.(m, e) }

  // Touch: hold or tap a message for its actions. Links, files and buttons inside it keep working as usual.
  // A popup belongs to its message in React but not on the page, so its taps are not taps on the message.
  const inside = (t: EventTarget) => !row.current?.contains(t as Node) || !!(t as HTMLElement).closest('a, button, textarea, input, pre')
  const down = (e: PointerEvent) => {
    const p = press.current
    p.touch = e.pointerType === 'touch' && !inside(e.target); p.held = false; p.x = e.clientX; p.y = e.clientY; p.typing = document.activeElement?.tagName === 'TEXTAREA'
    clearTimeout(p.t)
    if (p.touch && live) p.t = setTimeout(() => { p.held = true; navigator.vibrate?.(10); open('all', row.current!) }, 420)
  }
  const stop = () => clearTimeout(press.current.t)
  // Pulling a message to the right answers it. The page keeps scrolling up and down as always (touch-action in the styles).
  const pull = (x: number) => { const r = row.current!; r.style.setProperty('--pull', `${x}px`); r.classList.toggle('pulled', x > 0); r.classList.toggle('far', x >= 56) }
  const move = (e: PointerEvent) => {
    const p = press.current, dx = e.clientX - p.x, dy = Math.abs(e.clientY - p.y)
    if (Math.hypot(dx, dy) > 8) stop()
    if (p.touch && live && on.reply && !p.held && dx > 12 && dx > dy * 1.6) { p.pulled = Math.min(72, dx - 12); pull(p.pulled) } else if (p.pulled) { p.pulled = 0; pull(0) }
  }
  const letGo = () => { stop(); const p = press.current, far = (p.pulled ?? 0) >= 56; if (p.pulled) { p.touch = false; p.pulled = 0; pull(0) } if (far) { navigator.vibrate?.(10); on.reply!(m) } }
  const tap = (e: MouseEvent) => { const p = press.current, yes = p.touch && !p.held && !p.typing && live && !inside(e.target); p.touch = false; if (yes) open('all', row.current!) }

  const items = [
    on.reply && { label: 'Reply', icon: 'reply', go: () => on.reply!(m), bar: true },
    on.thread && { label: 'Reply in thread', icon: 'thread', go: () => on.thread!(m), bar: true },
    editable && { label: 'Edit', icon: 'edit', go: () => setEditing(m.body), bar: true },
    on.forward && !m.callUrl && { label: 'Forward', icon: 'forward', go: () => on.forward!(m) },
    on.pin && { label: m.pinned ? 'Unpin' : 'Pin', icon: 'pin', go: () => on.pin!(m) },
    !!m.body && { label: 'Copy text', icon: 'list', go: () => { navigator.clipboard.writeText(m.body).then(() => toast('Copied.'), () => toast("Your browser didn't allow copying.", true)) } },
    !!m.body && can(me, 'tasks.create') && { label: 'Create a task from this message', icon: 'check', go: () => create.task({ title: m.body.split('\n')[0].slice(0, 200), description: m.body.length > 200 || m.body.includes('\n') ? m.body : '', ...(projectId ? { projectId } : {}) }, t => { put(`/messages/${m.id}/task`, { taskId: t.id }).catch(() => {}) /* the task is there either way */ }) },
    mine && on.info && { label: 'Message info', icon: 'help', go: () => on.info!(m) },
    !mine && on.unread && { label: 'Mark as unread', icon: 'chat', go: () => on.unread!(m) },
    !mine && on.report && { label: 'Report', icon: 'shield', go: () => on.report!(m) },
    mine && on.remove && { label: 'Delete', icon: 'trash', go: () => on.remove!(m), bar: true, danger: true },
  ].filter(x => !!x)
  const more = items.filter(x => !x.bar)

  const state = sent && !waiting && <p className="sheet-state"><Ticks status={sent.status} />{sent.line?.text ?? WORDS[sent.status]}</p>
  const list = (xs: typeof items) => <div className="menu" role="menu" aria-label="Message actions">{xs.map(x => <button key={x.label} type="button" role="menuitem" className={x.danger ? 'danger' : ''} onClick={() => { setPop(null); x.go() }}><Icon name={x.icon} size={18} /><span className="option-text">{x.label}</span></button>)}</div>
  return (
    <div ref={row} className={'msg' + (joined ? ' joined' : '') + (sent ? ' own' : '') + (waiting ? ' waiting' : '') + (pop ? ' open' : '') + (tome ? ' tome' : '')} role="article" aria-label={`${name}, ${clock(m.createdAt)}`} tabIndex={last ? 0 : -1}
      onPointerDown={down} onPointerMove={move} onPointerUp={letGo} onPointerCancel={() => { stop(); if (press.current.pulled) { press.current.pulled = 0; pull(0) } press.current.touch = false }} onClick={tap} onTouchEnd={e => { if (press.current.held) e.preventDefault() }}
      onContextMenu={e => { if (press.current.touch && !inside(e.target)) e.preventDefault() }}
      onKeyDown={e => { if (e.key === 'Enter' && e.target === row.current && live) { e.preventDefault(); open('all', row.current!) } }}>
      <div className="msg-side">{joined ? <time className="msg-time" title={full(m.createdAt)}>{clock(m.createdAt)}</time> : <Avatar name={a?.name} color={a?.avatarColor} size={36} />}</div>
      <div className="msg-main">
        {!joined && <div className="msg-by"><b>{name}</b><time title={full(m.createdAt)}>{clock(m.createdAt)}</time></div>}
        {(m.forwarded || m.pinned) && !m.deleted && <div className="msg-note">{m.pinned && <span><Icon name="pin" size={13} />Pinned</span>}{m.forwarded && <span><Icon name="forward" size={13} />Forwarded</span>}</div>}
        {m.quote && !m.deleted && !folded && <QuoteBox q={m.quote} onOpen={on.show && !m.quote.deleted ? () => on.show!(m.quote!) : undefined} />}
        {m.deleted ? <div className="msg-gone">Message deleted</div> : folded ? <div className="msg-folded">From someone you blocked<button type="button" className="link-btn" onClick={() => setUnfolded(true)}>Show</button></div> : editing !== null ? (
          <form className="msg-edit" onSubmit={async e => { e.preventDefault(); const t = editing.trim(); if (t === m.body) setEditing(null); else if (t && await on.edit!(m, t)) setEditing(null) }}>
            <textarea className="textarea" autoFocus value={editing} maxLength={MAX_TEXT} onChange={e => setEditing(e.target.value)} aria-label="Edit message"
              onFocus={e => e.target.setSelectionRange(e.target.value.length, e.target.value.length)}
              onKeyDown={e => { if (e.key === 'Escape') { e.stopPropagation(); setEditing(null) } if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing && !matchMedia('(hover: none)').matches) { e.preventDefault(); e.currentTarget.form!.requestSubmit() } }} />
            <span><button className="btn small" disabled={!editing.trim()}>Save</button><button type="button" className="btn small ghost" onClick={() => setEditing(null)}>Cancel</button></span></form>
        ) : <>
          {m.body && <MessageText body={m.body} names={names} />}
          {m.sticker && <Sticker name={m.sticker} size={132} />}
          {m.callUrl && <CallCard m={m} mine={mine} name={firstName(a?.name) || 'Someone'} />}
          {m.attachments.length > 0 && <div className="files">{m.attachments.map(f => <FileCard key={f.id} a={f} />)}</div>}
          {m.editedAt && <span className="msg-edited" title={full(m.editedAt)}>edited</span>}
        </>}
        {m.sharedTask && !folded && <Link to={`/tasks/${m.sharedTask.id}`} className="msg-task"><Icon name="check" size={16} /><span className="muted">{m.sharedTask.key}</span><span>{m.sharedTask.title}</span></Link>}
        {!m.deleted && m.reactions.length > 0 && <div className="reactions">{m.reactions.map(r => {
          const who = r.memberIds.map(id => id === me?.memberId ? 'You' : firstName(byId(id)?.name) || 'Someone').join(', ')
          return <button key={r.emoji} type="button" className={r.memberIds.includes(me?.memberId ?? '') ? 'on' : ''} title={who} aria-label={`${r.emoji} ${r.memberIds.length}, ${who}`} disabled={!on.react} onClick={() => on.react?.(m, r.emoji)}>{r.emoji} <span>{r.memberIds.length}</span></button>
        })}</div>}
        {on.thread && m.replyCount > 0 && <button type="button" className="msg-replies" aria-label={`${m.replyCount} repl${m.replyCount === 1 ? 'y' : 'ies'}`} onClick={() => on.thread!(m)}>
          <span className="avatars">{m.repliers.slice(0, 3).map(id => <Avatar key={id} name={byId(id)?.name} color={byId(id)?.avatarColor} size={24} />)}</span>
          <b>{m.replyCount} repl{m.replyCount === 1 ? 'y' : 'ies'}</b>{m.lastReplyAt && <span className="muted">{when(m.lastReplyAt)}</span>}</button>}
        {sent?.status === 'failed' && <div className="msg-failed" role="alert"><Ticks status="failed" /><span>{sent.why ? `Not sent. ${sent.why}` : 'Not sent'}</span><button type="button" className="link-btn" onClick={sent.retry}>Try again</button><button type="button" className="link-btn" onClick={sent.drop}>Delete</button></div>}
        {sent?.line && <button type="button" className="msg-seen" aria-label={`${sent.line.text}. Message info`} onClick={() => on.info?.(m)}>{sent.line.people.length > 0 && <span className="avatars">{sent.line.people.slice(0, 4).map(id => <Avatar key={id} name={byId(id)?.name} color={byId(id)?.avatarColor} size={18} />)}</span>}{sent.line.text}</button>}
      </div>
      {sent?.show && sent.status !== 'failed' && !m.deleted && <span className="msg-state"><Ticks status={sent.status} /></span>}
      {/* For the mouse. The keyboard opens the same actions with Enter, touch by holding the message. */}
      {live && (on.react || items.length > 0) && <div className="msg-tools">
        {on.react && <button type="button" tabIndex={-1} title="React" aria-expanded={pop === 'react'} onClick={e => open('react', e.currentTarget)}><SmileIcon s={18} /><span className="sr-only">React</span></button>}
        {items.filter(x => x.bar).map(x => <button key={x.label} type="button" tabIndex={-1} title={x.label} onClick={x.go}><Icon name={x.icon} size={18} /><span className="sr-only">{x.label}</span></button>)}
        {more.length > 0 && <button type="button" tabIndex={-1} title="More" aria-haspopup="menu" aria-expanded={pop === 'more'} onClick={e => open('more', e.currentTarget)}><Icon name="more" size={18} /><span className="sr-only">More</span></button>}
      </div>}
      {pop && <Popover anchor={anchor} onClose={() => setPop(null)} align={pop === 'all' ? 'start' : 'end'} width={pop === 'more' ? 240 : 320} label="Message actions">
        {pop !== 'more' && on.react && <Reactions onPick={react} />}
        {pop !== 'react' && <>{state}{list(pop === 'more' ? more : items)}</>}
      </Popover>}
    </div>
  )
}

function Reactions({ onPick }: { onPick: (e: string) => void }) {
  const [all, setAll] = useState(false)
  return <div className="react-pick">
    <div className="quick">{QUICK.map((e, i) => <button key={e} type="button" autoFocus={i === 0} aria-label={`React ${e}`} onClick={() => onPick(e)}>{e}</button>)}
      <button type="button" className="quick-more" aria-label="More emoji" title="More emoji" aria-expanded={all} onClick={() => setAll(x => !x)}><Icon name={all ? 'minus' : 'plus'} size={18} /></button></div>
    {all && <div className="react-all"><EmojiGrid onPick={onPick} /></div>}
  </div>
}
