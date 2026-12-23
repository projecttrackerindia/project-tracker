import { useCallback, useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import { Icon } from '../ui'

/**
 * The part of a chat that scrolls. It stays at the newest message while you are there, whatever loads or grows,
 * and leaves you alone once you scroll up: then a button tells you about new messages.
 */
export function Scroller({ first, last, mine, onTop, onLook, ready, jump, label, children, target, below, onBottom, onLatest }: { /** Shows this message (its data-mid) in the upper part and marks it for a moment, once for every `key`. */ target?: { id: string; key: string }; /** What is shown is a stretch from the past: newer messages follow, and `onLatest` goes to the end of the chat. */ below?: boolean; onBottom?: () => void; onLatest?: () => void; /** the newest message on the screen (its data-mid), and whether that is the end */ onLook?: (id: string, end: boolean) => void; /** changes when it is time to look again */ ready?: unknown; /** there is something unread further up: a line marked data-new, or older messages that `load` brings in first */ jump?: { id: string; load: () => Promise<void> } | null; /** id of the oldest message shown */ first?: string; /** id of the newest */ last?: string; /** the newest is your own */ mine?: boolean; onTop?: () => void; label: string; children: ReactNode }) {
  const box = useRef<HTMLDivElement>(null), inner = useRef<HTMLDivElement>(null)
  const stuck = useRef(true)
  const was = useRef({ first, last, below, height: 0, top: 0 })
  const [away, setAway] = useState(false)
  const [fresh, setFresh] = useState(0)
  const [above, setAbove] = useState(false), done = useRef<string | null>(null)

  // What is really on the screen: from the end back to the first message that has begun above the lower edge.
  const watch = useRef({ onLook, jump }), late = useRef<ReturnType<typeof setTimeout>>(undefined)
  useLayoutEffect(() => { watch.current = { onLook, jump } })
  const look = useCallback(() => {
    const b = box.current; if (!b) return
    const edge = b.getBoundingClientRect(), all = inner.current!.querySelectorAll<HTMLElement>('[data-mid]')
    for (let i = all.length - 1; i >= 0; i--) {
      const r = all[i].getBoundingClientRect()
      if (r.top < edge.bottom - Math.min(24, r.height / 2)) { watch.current.onLook?.(all[i].dataset.mid!, b.scrollHeight - b.scrollTop - b.clientHeight < 40); break }
    }
    const j = watch.current.jump, line = inner.current!.querySelector('[data-new]')
    if (j && line && line.getBoundingClientRect().top >= edge.top - 4) done.current = j.id
    setAbove(!!j && done.current !== j.id)
  }, [])
  const lookSoon = useCallback(() => { late.current ??= setTimeout(() => { late.current = undefined; look() }, 120) }, [look])
  useEffect(() => {
    addEventListener('focus', look); document.addEventListener('visibilitychange', look)
    return () => { removeEventListener('focus', look); document.removeEventListener('visibilitychange', look); clearTimeout(late.current); late.current = undefined }
  }, [look])
  useEffect(() => { lookSoon() }, [last, ready, jump?.id, lookSoon])
  const toNew = async () => {
    await jump!.load(); await new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))
    const b = box.current, line = inner.current?.querySelector('[data-new]')
    if (!b || !line) return
    stuck.current = false; done.current = jump!.id; setAbove(false)
    b.scrollTo({ top: b.scrollTop + line.getBoundingClientRect().top - b.getBoundingClientRect().top - 48 })
  }

  const down = () => { const b = box.current; if (b) b.scrollTop = b.scrollHeight }
  const note = () => { const b = box.current; if (b) { was.current.height = b.scrollHeight; was.current.top = b.scrollTop } }
  useLayoutEffect(() => {
    const b = box.current!, p = was.current
    if (last !== p.last) {
      if (mine) { stuck.current = true; setAway(false) }
      else if (!stuck.current && p.last && !p.below) setFresh(n => n + 1)
    }
    if (stuck.current) down()
    // Older messages were added above: keep what you were reading where it was.
    else if (first !== p.first && p.first) b.scrollTop = p.top + (b.scrollHeight - p.height)
    p.first = first; p.last = last; p.below = below; note()
  }, [first, last, mine, below])
  const gone = useRef('')
  useLayoutEffect(() => {
    const b = box.current!, el = target && gone.current !== target.key ? [...inner.current!.querySelectorAll<HTMLElement>('[data-mid]')].find(x => x.dataset.mid === target.id) : undefined
    if (!el) return
    gone.current = target!.key; stuck.current = false
    b.scrollTop += el.getBoundingClientRect().top - b.getBoundingClientRect().top - Math.max(24, (b.clientHeight - el.offsetHeight) / 3)
    note(); el.classList.add('found'); setTimeout(() => el.classList.remove('found'), 2600)
  }, [target, first, last])
  useEffect(() => {
    const watch = new ResizeObserver(() => { if (stuck.current) down(); note() })
    watch.observe(box.current!); watch.observe(inner.current!)
    return () => watch.disconnect()
  }, [])
  const scrolled = () => {
    const b = box.current!, left = b.scrollHeight - b.scrollTop - b.clientHeight
    stuck.current = left < 40 && !below; note()
    setAway(left > 160); if (left < 40) setFresh(0)
    if (below && left < 300) onBottom?.()
    if (b.scrollTop < 240) onTop?.()
    lookSoon()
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
      {above && <button type="button" className="to-latest to-new" onClick={() => { void toNew() }}><Icon name="down" size={18} /><span>Jump to first unread</span></button>}
      {(away || below || fresh > 0) && <button type="button" className={'to-latest' + (fresh ? ' fresh' : '')} title="Go to the latest message" onClick={() => { if (below) onLatest?.(); else box.current!.scrollTo({ top: box.current!.scrollHeight, behavior: 'smooth' }) }}>
        {fresh > 0 ? <span>{fresh} new message{fresh === 1 ? '' : 's'}</span> : <span className="sr-only">Go to the latest message</span>}<Icon name="down" size={18} /></button>}
    </div>
  )
}
