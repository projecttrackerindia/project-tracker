import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { HubConnectionBuilder, LogLevel, type HubConnection } from '@microsoft/signalr'
import { getToken } from '../api'
import type { Message, Reaction } from '../types'
import type { Mark } from './receipts'

export interface HubEvents { onMessage: (m: Message) => void; onDeleted: (id: string) => void; onChanged: (m: Message) => void; onReactions: (id: string, r: Reaction[]) => void; onTyping: (conversationId: string, memberId: string) => void; onReceipts: (conversationId: string, people: Mark[], threadId?: string | null) => void; /** Something about the chats themselves: a new one, a name, who is in it. */ onChats: () => void; onPins: (conversationId: string, id: string, pinned: boolean) => void }

/** One live connection for the whole app: the call ring keeps it open on every page, and Messages joins its chats on it. */
let shared: { c: HubConnection; version: number; up: boolean; users: Set<() => void>; stop: () => void } | null = null
function connect() {
  const c = new HubConnectionBuilder().withUrl('/hubs/chat', { accessTokenFactory: () => getToken() ?? '' })
    .withAutomaticReconnect({ nextRetryDelayInMilliseconds: x => [0, 2000, 5000, 10000][x.previousRetryCount] ?? 30000 }).configureLogging(LogLevel.Warning).build()
  let stopped = false
  let t: ReturnType<typeof setTimeout>
  const me = { c, version: 0, up: false, users: new Set<() => void>(), stop: () => { stopped = true; clearTimeout(t); c.stop() } }
  const up = () => { if (!stopped) { me.up = true; me.version++; me.users.forEach(f => f()) } }
  c.onreconnected(up)
  // Start on the next tick, so a mount that is immediately undone (React strict mode, fast navigation) never opens a socket.
  const start = (wait: number) => { t = setTimeout(() => { if (!stopped) c.start().then(up).catch(() => start(8000)) }, wait) }
  start(0)
  return me
}

/** The live connection. `version` goes up every time it comes back, so chats can be joined again and anything missed fetched. */
export function useHub() {
  const [state, setState] = useState<{ hub: HubConnection | null; version: number }>({ hub: null, version: 0 })
  useEffect(() => {
    const mine = shared ??= connect()
    const look = () => setState({ hub: mine.c, version: mine.version })
    mine.users.add(look)
    if (mine.up) look()
    return () => {
      mine.users.delete(look)
      // Closed when the last user is gone (signing out), unless the next one arrives in the same moment.
      setTimeout(() => { if (!mine.users.size && shared === mine) { shared = null; mine.stop() } }, 0)
    }
  }, [])
  return state
}

export function useChatHub(events: HubEvents) {
  const state = useHub(), { hub } = state
  const handlers = useRef(events)
  useLayoutEffect(() => { handlers.current = events })
  useEffect(() => {
    if (!hub) return
    const on: [string, (x: never) => void][] = [
      ['message', (m: Message) => handlers.current.onMessage(m)],
      ['changed', (m: Message) => handlers.current.onChanged(m)],
      ['reactions', (x: { id: string; reactions: Reaction[] }) => handlers.current.onReactions(x.id, x.reactions)],
      ['typing', (x: { conversationId: string; memberId: string }) => handlers.current.onTyping(x.conversationId, x.memberId)],
      ['receipts', (x: { conversationId: string; people: Mark[]; threadId?: string | null }) => handlers.current.onReceipts(x.conversationId, x.people, x.threadId)],
      ['chats', () => handlers.current.onChats()],
      ['pins', (x: { conversationId: string; id: string; pinned: boolean }) => handlers.current.onPins(x.conversationId, x.id, x.pinned)],
      ['deleted', (x: { id: string }) => handlers.current.onDeleted(x.id)],
    ]
    on.forEach(([k, f]) => hub.on(k, f as (...a: unknown[]) => void))
    return () => on.forEach(([k, f]) => hub.off(k, f as (...a: unknown[]) => void))
  }, [hub])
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
