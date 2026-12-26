import { useEffect, useRef, useState } from 'react'
import { loadMeet } from './calls'
import { useHub } from './live'
import { VideoIcon } from './parts'

interface Ring { id: string; conversationId: string; from: string; chat: string; url: string }
const RINGS_FOR = 45_000

/** A teammate is calling: a small card on whatever page is open, with Join and Dismiss. */
export default function CallRing() {
  const [rings, setRings] = useState<Ring[]>([])
  const { hub } = useHub()
  const tabs = useRef<BroadcastChannel | null>(null)
  useEffect(() => { loadMeet().catch(() => {}) }, [])
  useEffect(() => {
    const stop = (id: string) => setRings(l => l.filter(r => r.id !== id))
    const other = 'BroadcastChannel' in window ? new BroadcastChannel('pt-calls') : null
    if (other) other.onmessage = e => stop(String(e.data))
    tabs.current = other
    const here = (e: Event) => { const id = (e as CustomEvent<string>).detail; stop(id); other?.postMessage(id) }
    addEventListener('pt:call-answered', here)
    return () => { removeEventListener('pt:call-answered', here); other?.close(); tabs.current = null }
  }, [])
  useEffect(() => {
    if (!hub) return
    const timers = new Set<ReturnType<typeof setTimeout>>()
    const ring = (r: Ring) => {
      if (!r.url.startsWith('https://meet.google.com/')) return
      setRings(l => [...l.filter(x => x.conversationId !== r.conversationId), r].slice(-3))
      timers.add(setTimeout(() => setRings(l => l.filter(x => x.id !== r.id)), RINGS_FOR))
      dispatchEvent(new Event('pt:unread'))
    }
    hub.on('call', ring)
    return () => { hub.off('call', ring); timers.forEach(clearTimeout) }
  }, [hub])
  const done = (id: string) => { setRings(l => l.filter(r => r.id !== id)); tabs.current?.postMessage(id) }
  return (
    <div className="rings" role="region" aria-label="Incoming calls" aria-live="assertive">
      {rings.map(r => <div key={r.id} className="ring">
        <span className="ring-face"><VideoIcon s={20} /></span>
        <span className="ring-text"><b title={r.from}>{r.from} is calling</b><small title={r.chat}>{r.chat || 'Direct message'}</small></span>
        <span className="ring-do"><button type="button" className="btn small ghost" onClick={() => done(r.id)}>Dismiss</button>
          <a className="btn small" href={r.url} target="_blank" rel="noopener noreferrer" onClick={() => done(r.id)}>Join</a></span>
      </div>)}
    </div>
  )
}
