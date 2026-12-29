import { useId, useLayoutEffect, useRef, useState, type KeyboardEvent, type ReactNode, type RefObject, type TextareaHTMLAttributes } from 'react'
import { flushSync } from 'react-dom'
import { useAuth, useDirectory } from './lib'
import { Face } from './presence'
import type { Member } from './types'
import { Icon } from './ui'

/* @mentions: a message box with a list of people, and names shown as chips. */

/** Stands for everyone in the chat, in the list of picked people. */
export const EVERYONE = 'everyone'

const count = (text: string, part: string) => text.toLowerCase().split(part.toLowerCase()).length - 1
/** Those picked whose name is still in the text. With two people of one name, as many as the name is there. */
function still(text: string, ids: string[], nameOf: (id: string) => string | undefined) {
  const left = new Map<string, number>()
  return ids.filter(id => {
    const n = nameOf(id); if (!n) return false
    const k = left.get(n) ?? count(text, '@' + n)
    left.set(n, k - 1)
    return k > 0
  })
}
/** The @ being written just before the caret, and what follows it. A name can have one space in it. */
const writing = (before: string) => { const m = /(?:^|[\s([{])@([^\s@]*(?: [^\s@]+)?)$/u.exec(before); return m ? { from: before.length - m[1].length - 1, q: m[1].toLowerCase() } : null }

type Rest = Omit<TextareaHTMLAttributes<HTMLTextAreaElement>, 'value' | 'onChange'>
/**
 * A textarea in which typing @ offers people: arrows and Enter, or a tap. `onChange` gives the text and who is mentioned in it;
 * send those ids along as `mentionIds`. Hand them back as `mentionIds` to keep them in a form or a draft.
 */
export function MentionBox({ value, onChange, people, mentionIds, everyone, boxRef, onKeyDown, onBlur, ...rest }: Rest & {
  value: string; onChange: (text: string, mentionIds: string[]) => void; people: Member[]; mentionIds?: string[]
  /** Offers "everyone" too, with this explanation. It comes back as the id EVERYONE. */ everyone?: string; boxRef?: RefObject<HTMLTextAreaElement | null>
}) {
  const own = useRef<HTMLTextAreaElement>(null), box = boxRef ?? own
  const mine = useRef<string[]>([]), list = useRef<HTMLDivElement>(null), id = useId()
  const [open, setOpen] = useState<{ from: number; q: string } | null>(null)
  const [at, setAt] = useState(0)
  const [below, setBelow] = useState(false)
  const shut = useRef(-1) // the @ whose list was closed with Esc
  const { me } = useAuth()
  const nameOf = (x: string) => (x === EVERYONE ? EVERYONE : people.find(p => p.id === x)?.name)
  const tell = (text: string, more?: string) => { const ids = still(text, [...(mentionIds ?? mine.current).filter(x => x !== more), ...(more ? [more] : [])], nameOf); mine.current = ids; onChange(text, ids) }

  const others = open ? people.filter(p => p.id !== me?.memberId && p.name.toLowerCase().split(' ').some((_, i, all) => all.slice(i).join(' ').startsWith(open.q))) : []
  const shown: { id: string; name: string; member?: Member }[] = open ? [...others.slice(0, 40).map(p => ({ id: p.id, name: p.name, member: p })), ...(everyone && EVERYONE.startsWith(open.q) ? [{ id: EVERYONE, name: EVERYONE }] : [])] : []
  const on = shown.length > 0
  const look = () => {
    const b = box.current; if (!b) return
    const w = b.selectionStart === b.selectionEnd ? writing(b.value.slice(0, b.selectionStart)) : null
    if (!w || w.from !== shut.current) shut.current = -1
    const next = w && w.from !== shut.current ? w : null
    if (next?.from !== open?.from || next?.q !== open?.q) { setOpen(next); setAt(0); if (next && !open) setBelow(b.getBoundingClientRect().top < 300) }
  }
  const pick = (x: { id: string; name: string }) => {
    const b = box.current; if (!b || !open) return
    const end = open.from + x.name.length + 2, after = value.slice(open.from + 1 + open.q.length).replace(/^ /, '')
    // At once, not a frame later: a letter typed in between would land at the end of the text.
    flushSync(() => { tell(value.slice(0, open.from) + '@' + x.name + ' ' + after, x.id); setOpen(null) })
    b.focus({ preventScroll: true }); b.setSelectionRange(end, end)
  }
  const key = (e: KeyboardEvent<HTMLTextAreaElement>) => {
    if (on && !e.nativeEvent.isComposing) {
      if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); setAt(i => (i + (e.key === 'ArrowDown' ? 1 : shown.length - 1)) % shown.length); return }
      if ((e.key === 'Enter' && !e.shiftKey) || e.key === 'Tab') { e.preventDefault(); pick(shown[Math.min(at, shown.length - 1)]); return }
      if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); shut.current = open!.from; setOpen(null); return }
    }
    onKeyDown?.(e)
  }
  useLayoutEffect(() => { list.current?.children[at]?.scrollIntoView({ block: 'nearest' }) }, [at])
  return <div className="mention-wrap">
    <textarea {...rest} ref={box} value={value} onChange={e => { tell(e.target.value); look() }} onSelect={look} onKeyDown={key} onBlur={e => { setOpen(null); onBlur?.(e) }}
      aria-autocomplete="list" aria-controls={on ? id : undefined} aria-activedescendant={on ? `${id}-${at}` : undefined} />
    {on && <div ref={list} id={id} className={'mention-list' + (below ? ' below' : '')} role="listbox" aria-label="People to mention">
      {shown.map((x, i) => <button key={x.id} id={`${id}-${i}`} type="button" role="option" tabIndex={-1} aria-selected={i === at} onMouseDown={e => e.preventDefault()} onMouseMove={() => { if (i !== at) setAt(i) }} onClick={() => pick(x)}>
        {x.member ? <Face id={x.id} name={x.name} color={x.member.avatarColor} size={30} /> : <span className="mention-all" aria-hidden="true"><Icon name="bell" size={16} /></span>}
        <span><b>{x.name}</b><small>{x.member ? x.member.title || x.member.role : everyone}</small></span></button>)}</div>}
    <span className="sr-only" role="status">{on ? `${shown.length} to choose from. Use the arrow keys and Enter.` : ''}</span>
  </div>
}

/** Names of the people mentioned, for `withNames`. */
export function useMentionNames(ids?: string[], all?: boolean): { name: string; me: boolean }[] {
  const { byId } = useDirectory()
  const { me } = useAuth()
  const names = (ids ?? []).flatMap(id => { const n = byId(id)?.name, mine = id === me?.memberId; return n ? [{ name: n, me: mine }, { name: n.split(' ')[0], me: mine }] : [] })
  return [...names, ...(all ? [{ name: EVERYONE, me: true }] : [])].sort((a, b) => b.name.length - a.name.length)
}
/** The text with the mentioned names as chips. Only real mentions: an @ that told nobody stays plain. */
export function withNames(text: string, names: { name: string; me: boolean }[], key: string | number = ''): ReactNode {
  if (!names.length || !text.includes('@')) return text
  const parts = text.split(new RegExp(`@(${names.map(n => n.name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('|')})(?![\\p{L}\\p{M}\\p{N}_])`, 'giu'))
  return parts.map((x, i) => (i % 2 ? <span key={`${key}-${i}`} className={'at-name' + (names.find(n => n.name.toLowerCase() === x.toLowerCase())?.me ? ' me' : '')}>@{x}</span> : x))
}
