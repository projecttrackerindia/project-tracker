import { useEffect, useRef, useState, useSyncExternalStore } from 'react'
import type { HubConnection } from '@microsoft/signalr'
import { Link, useLocation, useNavigate } from 'react-router-dom'
import { del, get, post } from './api'
import { Popover } from './controls'
import { ago, beforeSignOut, changed, useData, useToast } from './lib'
import { deviceId, handheld } from './presence'
import { inApp, phoneAlerts } from './phone'
import type { Notification as Note } from './types'
import { Icon } from './ui'

/* Alerts: the bell, desktop notifications, sounds and the unread badge. */

export type Kind = 'messages' | 'mentions' | 'calls' | 'tasks' | 'time' | 'leave' | 'other'
export type Sound = 'message' | 'mention' | 'task' | 'success' | 'ring'
interface Alert { note: { id: string; kind: string; group: Kind; title: string; body: string; link: string; tag: string; acts?: object[] }; quiet: boolean; desktop: boolean; mute: boolean }

/* ---------------- Choices for this computer ---------------- */
export interface Here { sound: 'off' | 'soft' | 'normal'; silent: Kind[]; desktop: boolean }
const KEY = 'pt:alerts'
const DEFAULT: Here = { sound: 'normal', silent: [], desktop: true }
let here: Here = (() => { try { return { ...DEFAULT, ...JSON.parse(localStorage.getItem(KEY) ?? '{}') } } catch { return DEFAULT } })()
const subs = new Set<() => void>()
const ping = () => subs.forEach(f => f())
export function setHere(p: Partial<Here>) { here = { ...here, ...p }; try { localStorage.setItem(KEY, JSON.stringify(here)) } catch { /* for this visit only */ } ping() }
addEventListener('storage', e => { if (e.key === KEY && e.newValue) { try { here = { ...DEFAULT, ...JSON.parse(e.newValue) } } catch { /* keep what we have */ } ping() } })
const listen = (f: () => void) => { subs.add(f); return () => { subs.delete(f) } }
export const useHere = () => useSyncExternalStore(listen, () => here)

/* ---------------- Sound ---------------- */
let audio: AudioContext | null = null
const loaded = new Map<Sound, Promise<AudioBuffer>>()
const buffer = (s: Sound) => {
  let b = loaded.get(s)
  if (!b) { b = fetch(`/sounds/${s}.mp3`).then(r => r.arrayBuffer()).then(d => audio!.decodeAudioData(d)); b.catch(() => loaded.delete(s)); loaded.set(s, b) }
  return b
}
/** Browsers allow sound only after someone has used the page. */
const unlock = () => { if (!audio) { try { audio = new AudioContext() } catch { return } void buffer('message') } if (audio.state === 'suspended') void audio.resume() }
addEventListener('pointerdown', unlock, { passive: true }); addEventListener('keydown', unlock)
const canPlay = () => audio?.state === 'running'

export async function play(s: Sound, volume = here.sound, loop = false): Promise<() => void> {
  if (volume === 'off' || !canPlay()) return () => {}
  try {
    const b = await buffer(s), src = audio!.createBufferSource(), gain = audio!.createGain()
    gain.gain.value = volume === 'soft' ? .3 : .8
    src.buffer = b; src.loop = loop; src.connect(gain).connect(audio!.destination); src.start()
    dispatchEvent(new CustomEvent('pt:played', { detail: s }))
    return () => { const t = audio!.currentTime; gain.gain.setTargetAtTime(0, t, .04); src.stop(t + .25) }
  } catch { return () => {} }
}
export const soundFor = (group: Kind, kind = ''): Sound => (/approved$|^done$|^back$/.test(kind) ? 'success' : group === 'calls' ? 'ring' : group === 'messages' ? 'message' : group === 'mentions' ? 'mention' : 'task')

let stopRing: (() => void) | null = null
const hush = () => { stopRing?.(); stopRing = null }
async function ring() { hush(); const stop = await play('ring', here.sound, true); stopRing = stop; setTimeout(() => { if (stopRing === stop) hush() }, 24_000) }

/** One sound per burst, across tabs. */
function chime(a: Alert) {
  if (a.mute || here.sound === 'off' || here.silent.includes(a.note.group)) return
  if (a.note.group === 'calls') { void ring(); return }
  try { if (Date.now() - Number(localStorage.getItem('pt:sound-at') ?? 0) < 2500) return; localStorage.setItem('pt:sound-at', String(Date.now())) } catch { /* no storage: plays anyway */ }
  void play(soundFor(a.note.group, a.note.kind))
}

/* ---------------- Desktop ---------------- */
export type Permission = 'unsupported' | 'install' | 'default' | 'granted' | 'denied'
/** In the phone app: asked from the phone itself, and only when the server can send to it. */
let phoneMay: Permission = 'unsupported'
async function askPhone() {
  const phone = phoneAlerts(); if (!phone) return
  const [{ permission }, { on }] = await Promise.all([phone.state(), get<{ on: boolean }>('/push/phone')])
  phoneMay = on ? permission : 'unsupported'
  dispatchEvent(new Event('pt:permission'))
}
export function permission(): Permission {
  if (inApp()) return phoneMay
  if ('Notification' in window && 'serviceWorker' in navigator) return Notification.permission
  // iPhones and iPads allow notifications only for an app on the Home Screen.
  return /iPhone|iPad/.test(navigator.userAgent) && !matchMedia('(display-mode: standalone)').matches ? 'install' : 'unsupported'
}
export function usePermission() {
  const [p, setP] = useState(permission)
  useEffect(() => { const look = () => setP(permission()); addEventListener('pt:permission', look); addEventListener('focus', look); return () => { removeEventListener('pt:permission', look); removeEventListener('focus', look) } }, [])
  return p
}
const worker = async () => { await navigator.serviceWorker.register('/sw.js', { updateViaCache: 'none' }); return navigator.serviceWorker.ready }
const raw = (s: string) => Uint8Array.from(atob(s.replace(/-/g, '+').replace(/_/g, '/')), c => c.charCodeAt(0))

/** Lets the server reach this browser while the app is closed. Without it, notifications still work while a tab is open. */
async function register() {
  const phone = phoneAlerts()
  if (phone) { await post('/push/phone', { ...await phone.register(await get<object>('/push/phone')), device: deviceId() }); return }
  const reg = await worker()
  if (!reg.pushManager) return
  const { key } = await get<{ key: string }>('/push/key'), want = raw(key)
  let sub = await reg.pushManager.getSubscription()
  const old = sub?.options.applicationServerKey
  if (sub && old && String(new Uint8Array(old)) !== String(want)) { await sub.unsubscribe(); sub = null }
  sub ??= await reg.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: want })
  const { endpoint, keys } = sub.toJSON()
  await post('/push', { endpoint, p256dh: keys!.p256dh, auth: keys!.auth, device: deviceId() })
}
/** Whether the server can reach this browser while the app is closed. 'no' is said out loud in Settings, never swallowed. */
export type Reach = 'asking' | 'yes' | 'no'
let reach: Reach = 'asking'
const reached = (r: Reach) => { reach = r; ping() }
export const useReach = () => useSyncExternalStore(listen, () => reach)
export async function subscribe() {
  try { await register(); reached('yes') } catch (e) { reached('no'); throw e }
}
async function forget() {
  if (permission() !== 'granted') return
  await del(`/push/${deviceId()}`)
  if (inApp()) { await phoneAlerts()?.forget(); return }
  await (await (await navigator.serviceWorker.getRegistration())?.pushManager?.getSubscription())?.unsubscribe()
}
beforeSignOut.push(forget)

/** Asks the browser. Call it only from a press. */
export async function turnOn(): Promise<Permission> {
  const phone = phoneAlerts()
  if (phone) {
    phoneMay = (await phone.ask()).permission
    dispatchEvent(new Event('pt:permission'))
    if (phoneMay === 'granted') { setHere({ desktop: true }); await subscribe() }
    return phoneMay
  }
  if (!('Notification' in window)) return permission()
  const p = await Notification.requestPermission()
  dispatchEvent(new Event('pt:permission'))
  if (p === 'granted') { setHere({ desktop: true }); await worker(); await subscribe().catch(() => {}) } // the page says it when that fails
  return p
}
export async function turnOff() { setHere({ desktop: false }); await forget().catch(() => {}) }

async function show(n: Alert['note'], silent: boolean) {
  // The phone app shows its own, and a phone with its screen off gets it from the server.
  if (inApp() || permission() !== 'granted' || !here.desktop || (handheld() && document.hidden && reach === 'yes')) return
  const reg = await worker()
  // The buttons are made in sw.js, so they look the same whether this page or the server showed it.
  const sw = reg.active
  if (n.acts?.length && sw) sw.postMessage({ type: 'pt:show', note: n, silent })
  else await reg.showNotification(n.title, { body: n.body, tag: n.tag, renotify: true, silent, requireInteraction: n.group === 'calls', icon: '/icon-192.png', data: { link: n.link } } as NotificationOptions)
}
let heard: () => void = () => {}
/** shown: it is on the screen. hidden: it came through, but this computer doesn't show it. late: it hasn't come. here: no push in this browser, so only this page showed it. */
export type Tested = 'shown' | 'hidden' | 'late' | 'here'
/** Sends one the whole way, server and push service included, and then looks whether it really arrived and is on the screen. */
export async function test(): Promise<Tested> {
  const phone = phoneAlerts()
  if (phone) {
    const came = new Promise<boolean>(ok => { heard = () => ok(true); setTimeout(() => ok(false), 15000) })
    const { sent } = await post<{ sent: boolean }>('/push/test', { device: deviceId() }).catch(() => ({ sent: false }))
    if (!sent) return 'here'
    if (!await came) return 'late'
    return (await phone.state()).permission === 'granted' ? 'shown' : 'hidden'
  }
  const reg = await worker()
  for (const n of await reg.getNotifications({ tag: 'test' })) n.close()
  let came: () => void = () => {}
  const arrived = new Promise<boolean>(ok => { came = () => ok(true); setTimeout(() => ok(false), 12000) })
  const hear = (e: MessageEvent) => { if (e.data?.type === 'pt:test') came() }
  navigator.serviceWorker.addEventListener('message', hear)
  try {
    const { sent } = await post<{ sent: boolean }>('/push/test', { device: deviceId() }).catch(() => ({ sent: false }))
    void play('message')
    if (!sent) await show({ id: 'test', kind: 'test', group: 'other', title: 'Notifications work', body: "You'll hear from Project Tracker like this.", link: '/settings/emails', tag: 'test' }, true)
    else if (!await arrived) return 'late'
    // Windows and macOS drop it at once when they don't let the browser show any; otherwise it stays in their list.
    await new Promise(r => setTimeout(r, 700))
    return (await reg.getNotifications({ tag: 'test' })).length === 0 ? 'hidden' : sent ? 'shown' : 'here'
  } finally { navigator.serviceWorker.removeEventListener('message', hear) }
}

/* ---------------- One tab answers ---------------- */
const wait = (ms: number) => new Promise(r => setTimeout(r, ms))
/** Every tab hears an alert; the first to take its lock deals with it and the others see that it is taken. */
async function claim(id: string, work: () => void | Promise<void>) {
  if (!navigator.locks) { await work(); return }
  await navigator.locks.request('pt-alert-' + id, { ifAvailable: true }, async lock => { if (!lock) return; await work(); await wait(5000) })
}
const looking = () => !document.hidden && document.hasFocus()
/** The page this alert is about is open in front of the person. */
const onIt = (link: string) => {
  if (!looking()) return false
  const to = new URL(link, location.origin)
  return to.pathname === location.pathname && [...to.searchParams].every(([k, v]) => new URLSearchParams(location.search).get(k) === v)
}

const askedAt = () => { try { return Number(localStorage.getItem('pt:asked') ?? 0) } catch { return Date.now() } }
/** Suggests desktop notifications at a moment they make sense. Never on opening the app, and rarely twice. */
export const suggest = () => { if (permission() === 'default' && Date.now() - askedAt() > 45 * 86_400_000) dispatchEvent(new Event('pt:suggest')) }

let hearing: ((link: string) => void) | null = null
/** A press on a notification, also the one that started the app. The phone is listened to once. */
function hearPhone(open: (link: string) => void) {
  const first = !hearing; hearing = open
  if (!first) return
  phoneAlerts()?.addListener('open', e => hearing?.(e.link))
  phoneAlerts()?.addListener('came', () => heard())
}

/** Mounted once, in the frame around every page. */
export function Alerts({ hub, notes, chats }: { hub: HubConnection | null; notes: number; chats: number }) {
  const nav = useNavigate()
  const loc = useLocation()
  const [ask, setAsk] = useState(false)
  const toast = useToast()
  useBadge(notes, chats)
  const goTo = useRef(nav); goTo.current = nav
  // In the phone app: what is open in front of the person leaves the phone's list.
  useEffect(() => {
    const phone = phoneAlerts(); if (!phone) return
    const tidy = () => { if (!document.hidden) void phone.clear(loc.pathname === '/notifications' ? {} : { link: loc.pathname + loc.search }).catch(() => {}) }
    tidy(); document.addEventListener('visibilitychange', tidy)
    return () => document.removeEventListener('visibilitychange', tidy)
  }, [loc.pathname, loc.search])

  useEffect(() => {
    if (!hub) return
    const on = async (a: Alert) => {
      dispatchEvent(new Event('pt:unread')); dispatchEvent(new Event('pt:alert'))
      // Looking at the chat isn't noticing that someone is back, and the person asked to be told.
      const here = a.note.kind !== 'back' && onIt(a.note.link)
      await wait(here ? 0 : looking() ? 60 : canPlay() ? 140 : 260)
      await claim(a.note.id, async () => {
        if (here) { if (a.note.group === 'calls' && !a.quiet) chime(a); await post(`/notifications/${a.note.id}/read`).catch(() => {}); dispatchEvent(new Event('pt:unread')); return }
        if (a.quiet) return
        chime(a)
        if (a.desktop && !looking()) await show(a.note, canPlay() || a.mute).catch(() => {})
        if (['messages', 'mentions', 'tasks', 'calls'].includes(a.note.group)) suggest()
      })
    }
    hub.on('alert', on)
    return () => hub.off('alert', on)
  }, [hub])

  useEffect(() => {
    const open = (e: MessageEvent) => { if (e.data?.type === 'pt:open' && /^\/(?![/\\])/.test(e.data.link)) nav(e.data.link) }
    const pressed = new Set<string>()
    // A button under a notification that this page showed: done as whoever is signed in here.
    const press = async (e: MessageEvent) => {
      if (e.data?.type !== 'pt:press') return
      const { d, o, text, once } = e.data
      e.ports[0]?.postMessage({ got: true })
      if (pressed.has(once)) return
      pressed.add(once)
      const says = await post<{ says: string }>('/me/press', { d, o, text, once }).then(r => ({ ok: true, says: r.says }), x => ({ ok: false, says: x instanceof Error ? x.message : '' }))
      e.ports[0]?.postMessage(says)
      if (says.ok) { changed(); dispatchEvent(new Event('pt:unread')); dispatchEvent(new Event('pt:alert')) }
    }
    const calls = 'BroadcastChannel' in window ? new BroadcastChannel('pt-calls') : null
    if (calls) calls.onmessage = hush // answered or dismissed, here or in another tab
    const want = () => setAsk(true)
    navigator.serviceWorker?.addEventListener('message', open); navigator.serviceWorker?.addEventListener('message', press)
    addEventListener('pt:call-answered', hush); addEventListener('pt:suggest', want)
    // Kept fresh on each visit: browsers change these addresses now and then.
    const fresh = () => { if (permission() === 'granted' && here.desktop) subscribe().catch(() => {}) }
    // Didn't work, on a bad network for instance: tried again whenever the person comes back.
    const again = () => { if (!document.hidden && reach === 'no') fresh() }
    document.addEventListener('visibilitychange', again); addEventListener('online', again)
    // Someone who put the app on their home screen wants to hear from it, and iPhones ask only after a press.
    const soon = !inApp() && matchMedia('(display-mode: standalone)').matches ? setTimeout(suggest, 2500) : undefined
    if (inApp()) { askPhone().then(fresh).catch(() => {}); hearPhone(link => { if (/^\/(?![/\\])/.test(link)) goTo.current(link) }) } else fresh()
    return () => { clearTimeout(soon); document.removeEventListener('visibilitychange', again); removeEventListener('online', again); hush(); calls?.close(); navigator.serviceWorker?.removeEventListener('message', open); navigator.serviceWorker?.removeEventListener('message', press); removeEventListener('pt:call-answered', hush); removeEventListener('pt:suggest', want) }
  }, [nav])

  // On a phone it would lie over the message box, so it waits until the chat is closed.
  if (!ask || loc.pathname === '/settings/emails' || (matchMedia('(max-width: 760px)').matches && loc.pathname === '/messages')) return null
  const done = () => { setAsk(false); try { localStorage.setItem('pt:asked', String(Date.now())) } catch { /* may ask again next time */ } }
  return <aside className="ask-card" aria-label="Turn on notifications"><span className="tile-icon lavender"><Icon name="bell" /></span>
    <span><b>Know when someone needs you</b><small>Get a notification for messages, tasks and calls. Quiet from 10 pm to 8 am; you can change that.</small></span>
    <span className="ask-do"><button type="button" className="btn small" onClick={async () => { done(); const p = await turnOn(); if (p === 'granted') toast('Notifications are on.'); else if (p === 'denied') toast(inApp() ? 'Your phone blocked them.' : 'Your browser blocked them.', true, { label: 'How to allow', to: '/settings/emails' }) }}>Turn on</button>
      <button type="button" className="btn small ghost" onClick={done}>Not now</button></span></aside>
}

/* ---------------- Unread count on the tab and the app's icon ---------------- */
const icon = (dot: boolean) => `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64"><defs><linearGradient id="g" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#7B4FE8"/><stop offset="1" stop-color="#B78CF7"/></linearGradient></defs><rect width="64" height="64" rx="16" fill="url(#g)"/><path d="M19 33.5l9 8.5 16-18" fill="none" stroke="#fff" stroke-width="6.4" stroke-linecap="round" stroke-linejoin="round"/>${dot ? '<circle cx="49" cy="15" r="13" fill="#E5532D" stroke="#fff" stroke-width="4"/>' : ''}</svg>`
function useBadge(notes: number, chats: number) {
  useEffect(() => {
    const title = document.querySelector('title')
    // Pages set their own title whenever they like; the count goes back in front.
    const fix = () => { const bare = document.title.replace(/^\(\d+\+?\) /, ''), want = notes ? `(${notes > 99 ? '99+' : notes}) ${bare}` : bare; if (document.title !== want) document.title = want }
    fix()
    const watch = new MutationObserver(fix)
    if (title) watch.observe(title, { childList: true, characterData: true, subtree: true })
    return () => watch.disconnect()
  }, [notes])
  const any = notes + chats > 0
  useEffect(() => {
    const link = document.querySelector<HTMLLinkElement>('link[rel=icon]')
    if (link) link.href = any ? 'data:image/svg+xml,' + encodeURIComponent(icon(true)) : '/favicon.svg'
    return () => { if (link) link.href = '/favicon.svg' }
  }, [any])
  useEffect(() => { if ('setAppBadge' in navigator) (notes ? navigator.setAppBadge(notes) : navigator.clearAppBadge()).catch(() => {}) }, [notes])
}

/* ---------------- The bell ---------------- */
/** Takes one, a kind, or everything off the list. A slip is undone from the toast. */
export function useClearNotes() {
  const toast = useToast()
  return async (what: { id?: string; group?: string }, after: () => void) => {
    try {
      const { at, cleared } = await post<{ at: string; cleared: number }>('/notifications/clear', what)
      const told = () => { dispatchEvent(new Event('pt:unread')); dispatchEvent(new Event('pt:alert')); after() }
      told()
      if (cleared) toast(what.id ? 'Notification cleared.' : 'Notifications cleared.', false, { label: 'Undo', onClick: () => { post('/notifications/bring-back', { at }).then(told, () => toast('Could not bring them back.', true)) } })
    } catch { toast('Could not clear them. Please try again.', true); after() }
  }
}
const LOOK: Record<Kind, [string, string]> = { messages: ['lavender', 'send'], mentions: ['lavender', 'chat'], calls: ['mint', 'chat'], tasks: ['yellow', 'list'], time: ['mint', 'clock'], leave: ['pink', 'leave'], other: ['sand', 'bell'] }
const kindOf = (n: Note): Kind => (n.kind === 'call' || (n.kind === 'message' && n.title.includes(' started a call')) ? 'calls' : ['message', 'back'].includes(n.kind) ? 'messages' : ['mention', 'comment'].includes(n.kind) ? 'mentions'
  : n.kind.includes('timesheet') || n.kind === 'hours' ? 'time' : n.kind.includes('leave') ? 'leave' : ['assigned', 'done', 'project'].includes(n.kind) || n.kind.startsWith('task') ? 'tasks' : 'other')

export function Bell({ unread }: { unread: number }) {
  const [open, setOpen] = useState(false)
  const btn = useRef<HTMLButtonElement>(null)
  return <>
    <button ref={btn} type="button" className={'icon-btn' + (open ? ' on' : '')} title="Notifications" aria-haspopup="dialog" aria-expanded={open} aria-label={unread ? `Notifications, ${unread} new` : 'Notifications'} onClick={() => setOpen(o => !o)}>
      <Icon name="bell" />{unread > 0 && <span className="bell-n" aria-hidden="true">{unread > 99 ? '99+' : unread}</span>}</button>
    {open && <Popover anchor={btn} onClose={() => setOpen(false)} width={400} align="end" className="bell-pop"><BellPanel onClose={() => setOpen(false)} /></Popover>}
  </>
}
function BellPanel({ onClose }: { onClose: () => void }) {
  const { data, setData, reload, error } = useData<{ unread: number; items: Note[] }>('/notifications')
  const box = useRef<HTMLDivElement>(null)
  useEffect(() => { box.current?.focus({ preventScroll: true }) }, [])
  useEffect(() => { addEventListener('pt:alert', reload); return () => removeEventListener('pt:alert', reload) }, [reload])
  const now = () => new Date().toISOString(), told = () => dispatchEvent(new Event('pt:unread'))
  const read = (n: Note) => { if (n.readAt) return; setData(d => d && { unread: Math.max(0, d.unread - 1), items: d.items.map(x => (x.id === n.id ? { ...x, readAt: now() } : x)) }); post(`/notifications/${n.id}/read`).then(told, reload) }
  const all = () => { setData(d => d && { unread: 0, items: d.items.map(x => ({ ...x, readAt: x.readAt ?? now() })) }); post('/notifications/read-all').then(told, reload) }
  const wipe = useClearNotes()
  const clear = (n: Note) => { setData(d => d && { unread: Math.max(0, d.unread - (n.readAt ? 0 : 1)), items: d.items.filter(x => x.id !== n.id) }); void wipe({ id: n.id }, reload) }
  const clearAll = () => { setData({ unread: 0, items: [] }); void wipe({}, reload) }
  // What is new comes first, then the latest.
  const items = [...(data?.items ?? [])].sort((a, b) => Number(!!a.readAt) - Number(!!b.readAt)).slice(0, 8)
  return <div ref={box} className="bell" role="dialog" aria-label="Notifications" tabIndex={-1}>
    <header><h2>Notifications</h2>{!!data?.unread && <button type="button" className="link-btn" onClick={all}>Mark all read</button>}
      <Link to="/settings/emails" className="round-btn" aria-label="Notification settings" title="Notification settings" onClick={onClose}><Icon name="settings" size={17} /></Link></header>
    <div className="bell-list">{!data ? error ? <p className="bell-none">{error.message}</p> : [0, 1, 2, 3].map(i => <div key={i} className="skeleton" style={{ height: 52 }} />)
      : !items.length ? <p className="bell-none"><b>Nothing here yet</b>Mentions, new tasks, approvals and leave show up here.</p>
        : items.map(n => { const [tone, name] = LOOK[kindOf(n)]; return <div key={n.id} className={'bell-item' + (n.readAt ? '' : ' new')}>
          <Link to={n.link || '/notifications'} onClick={() => { read(n); onClose() }}><span className={`tile-icon ${tone}`}><Icon name={name} size={17} /></span><span><b>{n.title}</b><small>{[n.body, ago(n.createdAt)].filter(Boolean).join(' · ')}</small></span></Link>
          {!n.readAt && <button type="button" aria-label={`Mark as read: ${n.title}`} title="Mark as read" onClick={() => read(n)}><i /></button>}
          <button type="button" className="bell-x" aria-label={`Clear: ${n.title}`} title="Clear" onClick={() => clear(n)}><Icon name="x" size={15} /></button></div> })}</div>
    <footer><Link to="/notifications" className="btn small" onClick={onClose}>See all notifications</Link>
      {items.length > 0 && <button type="button" className="btn ghost small" onClick={clearAll}>Clear all</button>}</footer>
  </div>
}
