import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { HubConnectionBuilder, LogLevel, type HubConnection } from '@microsoft/signalr'
import { getToken } from '../api'
import type { Message, Reaction } from '../types'

export interface HubEvents { onMessage: (m: Message) => void; onDeleted: (id: string) => void; onChanged: (m: Message) => void; onReactions: (id: string, r: Reaction[]) => void; onTyping: (conversationId: string, memberId: string) => void }

/** The live connection. `version` goes up every time it comes back, so chats can be joined again and anything missed fetched. */
export function useChatHub(events: HubEvents) {
  const [state, setState] = useState<{ hub: HubConnection | null; version: number }>({ hub: null, version: 0 })
  const handlers = useRef(events)
  useLayoutEffect(() => { handlers.current = events })
  useEffect(() => {
    const c = new HubConnectionBuilder().withUrl('/hubs/chat', { accessTokenFactory: () => getToken() ?? '' })
      .withAutomaticReconnect({ nextRetryDelayInMilliseconds: x => [0, 2000, 5000, 10000][x.previousRetryCount] ?? 30000 }).configureLogging(LogLevel.Warning).build()
    c.on('message', (m: Message) => handlers.current.onMessage(m))
    c.on('changed', (m: Message) => handlers.current.onChanged(m))
    c.on('reactions', (x: { id: string; reactions: Reaction[] }) => handlers.current.onReactions(x.id, x.reactions))
    c.on('typing', (x: { conversationId: string; memberId: string }) => handlers.current.onTyping(x.conversationId, x.memberId))
    c.on('deleted', (x: { id: string }) => handlers.current.onDeleted(x.id))
    let stopped = false
    let t: ReturnType<typeof setTimeout>
    const up = () => { if (!stopped) setState(s => ({ hub: c, version: s.version + 1 })) }
    c.onreconnected(up)
    // Start on the next tick, so a mount that is immediately undone (React strict mode, fast navigation) never opens a socket.
    const start = (wait: number) => { t = setTimeout(() => { if (!stopped) c.start().then(up).catch(() => start(8000)) }, wait) }
    start(0)
    return () => { stopped = true; clearTimeout(t); c.stop() }
  }, [])
  return state
}

export function useMedia(query: string) {
  const [on, setOn] = useState(() => matchMedia(query).matches)
  useEffect(() => {
    const q = matchMedia(query), change = () => setOn(q.matches)
    change(); q.addEventListener('change', change)
    return () => q.removeEventListener('change', change)
  }, [query])
  return on
}

/** Phones slide the keyboard over the page. This tells the styles how much room is left, so the message box sits right above it. */
export function useKeyboardRoom(on: boolean) {
  useEffect(() => {
    const v = window.visualViewport, root = document.documentElement
    if (!on || !v) return
    const clear = () => { root.classList.remove('kb'); root.style.removeProperty('--vvh'); root.style.removeProperty('--vvt') }
    const fit = () => {
      if (v.scale > 1.05 || window.innerHeight - v.height < 120) { clear(); return }
      root.classList.add('kb'); root.style.setProperty('--vvh', `${v.height}px`); root.style.setProperty('--vvt', `${v.offsetTop}px`)
    }
    fit(); v.addEventListener('resize', fit); v.addEventListener('scroll', fit)
    return () => { v.removeEventListener('resize', fit); v.removeEventListener('scroll', fit); clear() }
  }, [on])
}
