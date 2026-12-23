import { useRef, useState, type MouseEvent, type PointerEvent } from 'react'
import { Link } from 'react-router-dom'
import { Popover } from '../controls'
import { firstName, useAuth, useDirectory, useToast } from '../lib'
import { useCreate } from '../popups'
import type { Message } from '../types'
import { Avatar, Icon } from '../ui'
import { FileCard } from '../files/parts'
import { CallCard, EmojiGrid, MessageText, QUICK, SmileIcon } from './parts'
import { Sticker } from './Stickers'
import { clock, full, MAX_TEXT, when } from './text'

export interface MessageActions { thread?: (m: Message) => void; remove?: (m: Message) => void; react?: (m: Message, emoji: string) => void; edit?: (m: Message, body: string) => Promise<unknown> }

export function MessageItem({ m, on, joined, projectId, last }: { m: Message; on: MessageActions; /** shown without name and picture */ joined?: boolean; projectId?: string | null; last?: boolean }) {
  const { byId } = useDirectory()
  const { me } = useAuth()
  const create = useCreate()
  const toast = useToast()
  const [pop, setPop] = useState<'react' | 'more' | 'all' | null>(null)
  const [editing, setEditing] = useState<string | null>(null)
  const row = useRef<HTMLDivElement>(null), anchor = useRef<HTMLElement | null>(null)
  const press = useRef<{ t?: ReturnType<typeof setTimeout>; x: number; y: number; touch: boolean; held: boolean; typing: boolean }>({ x: 0, y: 0, touch: false, held: false, typing: false })
  const a = byId(m.authorMemberId), mine = m.authorMemberId === me?.memberId, name = a?.name ?? 'Someone'
  const live = !m.deleted && editing === null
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
  const move = (e: PointerEvent) => { const p = press.current; if (Math.hypot(e.clientX - p.x, e.clientY - p.y) > 8) stop() }
  const tap = (e: MouseEvent) => { const p = press.current, yes = p.touch && !p.held && !p.typing && live && !inside(e.target); p.touch = false; if (yes) open('all', row.current!) }

  const items = [
    on.thread && { label: 'Reply in thread', icon: 'thread', go: () => on.thread!(m), bar: true },
    editable && { label: 'Edit', icon: 'edit', go: () => setEditing(m.body), bar: true },
    !!m.body && { label: 'Copy text', icon: 'list', go: () => { navigator.clipboard.writeText(m.body).then(() => toast('Copied.'), () => toast("Your browser didn't allow copying.", true)) } },
    !!m.body && { label: 'Create a task from this', icon: 'check', go: () => create.task({ title: m.body.split('\n')[0].slice(0, 200), description: m.body.length > 200 || m.body.includes('\n') ? m.body : '', ...(projectId ? { projectId } : {}) }) },
    mine && on.remove && { label: 'Delete', icon: 'trash', go: () => on.remove!(m), bar: true, danger: true },
  ].filter(x => !!x)
  const more = items.filter(x => !x.bar)

  const list = (xs: typeof items) => <div className="menu" role="menu" aria-label="Message actions">{xs.map(x => <button key={x.label} type="button" role="menuitem" className={x.danger ? 'danger' : ''} onClick={() => { setPop(null); x.go() }}><Icon name={x.icon} size={18} /><span className="option-text">{x.label}</span></button>)}</div>
  return (
    <div ref={row} className={'msg' + (joined ? ' joined' : '') + (pop ? ' open' : '')} role="article" aria-label={`${name}, ${clock(m.createdAt)}`} tabIndex={last ? 0 : -1}
      onPointerDown={down} onPointerMove={move} onPointerUp={stop} onPointerCancel={() => { stop(); press.current.touch = false }} onClick={tap} onTouchEnd={e => { if (press.current.held) e.preventDefault() }}
      onContextMenu={e => { if (press.current.touch && !inside(e.target)) e.preventDefault() }}
      onKeyDown={e => { if (e.key === 'Enter' && e.target === row.current && live) { e.preventDefault(); open('all', row.current!) } }}>
      <div className="msg-side">{joined ? <time className="msg-time" title={full(m.createdAt)}>{clock(m.createdAt)}</time> : <Avatar name={a?.name} color={a?.avatarColor} size={36} />}</div>
      <div className="msg-main">
        {!joined && <div className="msg-by"><b>{name}</b><time title={full(m.createdAt)}>{clock(m.createdAt)}</time></div>}
        {m.deleted ? <div className="msg-gone">Message deleted</div> : editing !== null ? (
          <form className="msg-edit" onSubmit={async e => { e.preventDefault(); const t = editing.trim(); if (t === m.body) setEditing(null); else if (t && await on.edit!(m, t)) setEditing(null) }}>
            <textarea className="textarea" autoFocus value={editing} maxLength={MAX_TEXT} onChange={e => setEditing(e.target.value)} aria-label="Edit message"
              onFocus={e => e.target.setSelectionRange(e.target.value.length, e.target.value.length)}
              onKeyDown={e => { if (e.key === 'Escape') { e.stopPropagation(); setEditing(null) } if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing && !matchMedia('(hover: none)').matches) { e.preventDefault(); e.currentTarget.form!.requestSubmit() } }} />
            <span><button className="btn small" disabled={!editing.trim()}>Save</button><button type="button" className="btn small ghost" onClick={() => setEditing(null)}>Cancel</button></span></form>
        ) : <>
          {m.body && <MessageText body={m.body} />}
          {m.sticker && <Sticker name={m.sticker} size={132} />}
          {m.callUrl && <CallCard m={m} mine={mine} name={firstName(a?.name) || 'Someone'} />}
          {m.attachments.length > 0 && <div className="files">{m.attachments.map(f => <FileCard key={f.id} a={f} />)}</div>}
          {m.editedAt && <span className="msg-edited" title={full(m.editedAt)}>edited</span>}
        </>}
        {m.sharedTask && <Link to={`/tasks/${m.sharedTask.id}`} className="msg-task"><Icon name="check" size={16} /><span className="muted">{m.sharedTask.key}</span><span>{m.sharedTask.title}</span></Link>}
        {!m.deleted && m.reactions.length > 0 && <div className="reactions">{m.reactions.map(r => {
          const who = r.memberIds.map(id => id === me?.memberId ? 'You' : firstName(byId(id)?.name) || 'Someone').join(', ')
          return <button key={r.emoji} type="button" className={r.memberIds.includes(me?.memberId ?? '') ? 'on' : ''} title={who} aria-label={`${r.emoji} ${r.memberIds.length}, ${who}`} disabled={!on.react} onClick={() => on.react?.(m, r.emoji)}>{r.emoji} <span>{r.memberIds.length}</span></button>
        })}</div>}
        {on.thread && m.replyCount > 0 && <button type="button" className="msg-replies" aria-label={`${m.replyCount} repl${m.replyCount === 1 ? 'y' : 'ies'}`} onClick={() => on.thread!(m)}>
          <span className="avatars">{m.repliers.slice(0, 3).map(id => <Avatar key={id} name={byId(id)?.name} color={byId(id)?.avatarColor} size={24} />)}</span>
          <b>{m.replyCount} repl{m.replyCount === 1 ? 'y' : 'ies'}</b>{m.lastReplyAt && <span className="muted">{when(m.lastReplyAt)}</span>}</button>}
      </div>
      {/* For the mouse. The keyboard opens the same actions with Enter, touch by holding the message. */}
      {live && (on.react || items.length > 0) && <div className="msg-tools">
        {on.react && <button type="button" tabIndex={-1} title="React" aria-expanded={pop === 'react'} onClick={e => open('react', e.currentTarget)}><SmileIcon s={18} /><span className="sr-only">React</span></button>}
        {items.filter(x => x.bar).map(x => <button key={x.label} type="button" tabIndex={-1} title={x.label} onClick={x.go}><Icon name={x.icon} size={18} /><span className="sr-only">{x.label}</span></button>)}
        {more.length > 0 && <button type="button" tabIndex={-1} title="More" aria-haspopup="menu" aria-expanded={pop === 'more'} onClick={e => open('more', e.currentTarget)}><Icon name="more" size={18} /><span className="sr-only">More</span></button>}
      </div>}
      {pop && <Popover anchor={anchor} onClose={() => setPop(null)} align={pop === 'all' ? 'start' : 'end'} width={pop === 'more' ? 240 : 320} label="Message actions">
        {pop !== 'more' && on.react && <Reactions onPick={react} />}
        {pop !== 'react' && list(pop === 'more' ? more : items)}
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
