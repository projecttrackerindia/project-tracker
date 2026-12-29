import { useEffect, useRef, useState } from 'react'
import { get } from '../api'
import { Popover } from '../controls'
import { firstName, useDirectory } from '../lib'
import type { Message } from '../types'
import { Avatar, Icon } from '../ui'
import { oneLine } from './Quote'
import { when } from './text'

/** The strip above a chat: the newest pinned message, and the others behind the number. Its height is there from the start. */
export function PinBar({ chat, count, tick, onShow, onUnpin }: { chat: string; count: number; /** goes up when a pin changes */ tick: number; onShow: (m: Message) => void; onUnpin: (m: Message) => void }) {
  const { byId } = useDirectory()
  const [pins, setPins] = useState<Message[] | null>(null)
  const [open, setOpen] = useState(false)
  const btn = useRef<HTMLButtonElement>(null)
  useEffect(() => { let live = true; get<Message[]>(`/conversations/${chat}/pins`).then(p => { if (live) setPins(p) }).catch(() => {}); return () => { live = false } }, [chat, count, tick])
  const top = pins?.[0]
  return <div className="pin-bar">
    <button type="button" className="pin-top" disabled={!top} onClick={() => top && onShow(top)} aria-label={top ? `Pinned: ${oneLine(top)}. Show it` : 'Pinned message'}>
      <Icon name="pin" size={16} />{top ? <span><b>{firstName(byId(top.authorMemberId)?.name) || 'Someone'}</b> {oneLine(top)}</span> : <i className="sk line" />}</button>
    <button ref={btn} type="button" className="btn small ghost" aria-haspopup="dialog" aria-expanded={open} onClick={() => setOpen(o => !o)}>{count} pinned</button>
    {open && <Popover anchor={btn} onClose={() => setOpen(false)} width={380} align="end" label="Pinned messages"><div className="pin-list" role="dialog" aria-label="Pinned messages">
      <h3>Pinned messages</h3>
      {pins?.map(m => { const a = byId(m.authorMemberId); return <div key={m.id} className="person-line"><Avatar name={a?.name} color={a?.avatarColor} size={34} />
        <button type="button" className="pin-one" onClick={() => { setOpen(false); onShow(m) }}><b>{a?.name ?? 'Someone'} <time>{when(m.createdAt)}</time></b><small>{oneLine(m)}</small></button>
        <button type="button" className="round-btn" aria-label={`Unpin: ${oneLine(m)}`} title="Unpin" onClick={() => onUnpin(m)}><Icon name="x" size={16} /></button></div> })}</div></Popover>}
  </div>
}
