import { useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import { Icon } from '../ui'

/**
 * The part of a chat that scrolls. It stays at the newest message while you are there, whatever loads or grows,
 * and leaves you alone once you scroll up: then a button tells you about new messages.
 */
export function Scroller({ first, last, mine, onTop, label, children }: { /** id of the oldest message shown */ first?: string; /** id of the newest */ last?: string; /** the newest is your own */ mine?: boolean; onTop?: () => void; label: string; children: ReactNode }) {
  const box = useRef<HTMLDivElement>(null), inner = useRef<HTMLDivElement>(null)
  const stuck = useRef(true)
  const was = useRef({ first, last, height: 0, top: 0 })
  const [away, setAway] = useState(false)
  const [fresh, setFresh] = useState(0)

  const down = () => { const b = box.current; if (b) b.scrollTop = b.scrollHeight }
  const note = () => { const b = box.current; if (b) { was.current.height = b.scrollHeight; was.current.top = b.scrollTop } }
  useLayoutEffect(() => {
    const b = box.current!, p = was.current
    if (last !== p.last) {
      if (mine) { stuck.current = true; setAway(false) }
      else if (!stuck.current && p.last) setFresh(n => n + 1)
    }
    if (stuck.current) down()
    // Older messages were added above: keep what you were reading where it was.
    else if (first !== p.first && p.first) b.scrollTop = p.top + (b.scrollHeight - p.height)
    p.first = first; p.last = last; note()
  }, [first, last, mine])
  useEffect(() => {
    const watch = new ResizeObserver(() => { if (stuck.current) down(); note() })
    watch.observe(box.current!); watch.observe(inner.current!)
    return () => watch.disconnect()
  }, [])
  const scrolled = () => {
    const b = box.current!, left = b.scrollHeight - b.scrollTop - b.clientHeight
    stuck.current = left < 40; note()
    setAway(left > 160); if (left < 40) setFresh(0)
    if (b.scrollTop < 240) onTop?.()
  }
  // Up and down move from message to message; Enter on one opens its actions.
  const key = (e: KeyboardEvent) => {
    const at = e.target as HTMLElement
    if ((e.key !== 'ArrowUp' && e.key !== 'ArrowDown') || !at.classList.contains('msg')) return
    const all = [...inner.current!.querySelectorAll<HTMLElement>('.msg')], to = all[all.indexOf(at) + (e.key === 'ArrowUp' ? -1 : 1)]
    if (to) { e.preventDefault(); to.focus() }
  }
  return (
    <div className="msgs-wrap">
      <div ref={box} className="msgs" role="log" aria-label={label} onScroll={scrolled} onKeyDown={key}><div ref={inner} className="msgs-in">{children}</div></div>
      {(away || fresh > 0) && <button type="button" className={'to-latest' + (fresh ? ' fresh' : '')} title="Go to the latest message" onClick={() => { box.current!.scrollTo({ top: box.current!.scrollHeight, behavior: 'smooth' }) }}>
        {fresh > 0 ? <span>{fresh} new message{fresh === 1 ? '' : 's'}</span> : <span className="sr-only">Go to the latest message</span>}<Icon name="down" size={18} /></button>}
    </div>
  )
}
