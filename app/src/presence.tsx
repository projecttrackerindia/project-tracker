import { useEffect, useRef, useState, useSyncExternalStore, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import type { HubConnection } from '@microsoft/signalr'
import { ApiError, get, post, put } from './api'
import { DatePicker, Select, TimePicker } from './controls'
import { addDays, firstName, fmtDate, iso, parseDate, todayIso, useAction, useAuth, useDirectory, useToast } from './lib'
import { Avatar, Field, Icon, Modal } from './ui'

/* Who is available. Kept outside React, so 400 people changing redraws only the dots that changed. */

export type PresenceState = 'available' | 'away' | 'focus' | 'call' | 'leave' | 'offline' | 'none'
export interface Person { id: string; state: PresenceState; place: 'home' | 'half' | null; until: string | null; back: string | null; seen: 'today' | 'yesterday' | 'week' | null; off: boolean; emoji: string | null; text: string | null }
export interface MyPresence { mode: 'Auto' | 'Focus' | 'Offline'; until: string | null; emoji: string; text: string; textUntil: string | null; hidden: boolean; inCall: boolean }
interface Everyone { people: Person[]; me: MyPresence; watching: string[]; hours: { start: string; end: string } }

const store = { people: new Map<string, Person>(), me: null as MyPresence | null, watching: new Set<string>(), hours: null as Everyone['hours'] | null }
const listeners = new Set<() => void>()
const tell = () => listeners.forEach(f => f())
const listen = (f: () => void) => { listeners.add(f); return () => { listeners.delete(f) } }
export const usePresence = (id?: string | null) => useSyncExternalStore(listen, () => (id ? store.people.get(id) : undefined))
export const useMyPresence = () => useSyncExternalStore(listen, () => store.me)
export const useWorkHours = () => useSyncExternalStore(listen, () => store.hours)
const useWatching = (id: string) => useSyncExternalStore(listen, () => store.watching.has(id))
const setMine = (me: MyPresence) => { store.me = me; tell() }
export const setWorkHours = (h: Everyone['hours']) => { store.hours = h; tell() }

/** A random name for this browser, so the server knows whether the app is open in it. Says nothing about the computer. */
let device = ''
export function deviceId() {
  if (device) return device
  try { device = localStorage.getItem('pt:device') ?? '' } catch { /* private window */ }
  if (!device) { device = crypto.randomUUID?.() ?? Math.random().toString(36).slice(2); try { localStorage.setItem('pt:device', device) } catch { /* for this visit only */ } }
  return device
}

/** A phone or tablet: put away, its pages freeze without a word, so the server has to know in time. */
export const handheld = () => matchMedia('(hover: none) and (pointer: coarse)').matches

/** Tells the server "I'm here" and keeps everyone's state up to date. Mounted once, in the frame around every page. */
export function PresenceLink({ hub, version }: { hub: HubConnection | null; version: number }) {
  const { me } = useAuth()
  const id = me?.memberId
  useEffect(() => {
    if (!hub || !version) return
    const changes = (list: Person[]) => {
      for (const p of list) store.people.set(p.id, p)
      if (id && store.me && list.some(p => p.id === id)) store.me = { ...store.me, inCall: store.people.get(id)?.state === 'call' }
      tell()
    }
    hub.on('presence', changes)
    // Only whether this app was used since the last time. Nothing about what, and nothing outside this page.
    let used = !document.hidden, last = 0, put = false // put away
    const beat = () => { if (document.hidden && handheld()) return Promise.resolve(); put = false; const active = used; used = false; last = Date.now(); return hub.invoke('Here', deviceId(), active).catch(() => { used ||= active }) }
    const use = () => {
      if (document.hidden) { if (handheld() && !put) { put = true; hub.invoke('Hidden').catch(() => {}) } return }
      used = true; if (put || Date.now() - last > 60_000) void beat()
    }
    const load = () => get<Everyone>('/presence').then(r => { store.people = new Map(r.people.map(p => [p.id, p])); store.me = r.me; store.watching = new Set(r.watching); store.hours = r.hours; tell() }).catch(() => {})
    let live = true
    void beat().then(() => { if (live) load() })
    const every = setInterval(beat, 60_000)
    // Opening a Meet link anywhere in the app means joining that call.
    const join = (e: MouseEvent) => { if ((e.target as Element).closest?.('a[href^="https://meet.google.com/"]')) post('/presence/call', { on: true }).catch(() => {}) }
    const names = ['pointerdown', 'keydown', 'wheel', 'touchstart'] as const
    names.forEach(n => addEventListener(n, use, { passive: true }))
    document.addEventListener('visibilitychange', use); document.addEventListener('click', join, true)
    return () => {
      live = false; clearInterval(every); hub.off('presence', changes)
      names.forEach(n => removeEventListener(n, use))
      document.removeEventListener('visibilitychange', use); document.removeEventListener('click', join, true)
    }
  }, [hub, version, id])
  // Signing out forgets everybody.
  useEffect(() => () => { store.people = new Map(); store.me = null; store.watching = new Set(); store.hours = null }, [])
  return <StatusDialog />
}

/* ---------------- Words ---------------- */
const time = (d: Date) => d.toLocaleTimeString('en-IN', { hour: 'numeric', minute: '2-digit' })
const WEEK = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday']
function dayWord(d: string) {
  const t = todayIso()
  return d === addDays(t, 1) ? 'tomorrow' : d > t && d < addDays(t, 7) ? `on ${WEEK[parseDate(d).getDay()]}` : `on ${fmtDate(d)}`
}
export function untilWord(ts: string) { const d = new Date(ts), day = iso(d); return day === todayIso() ? time(d) : `${dayWord(day).replace(/^on /, '')}, ${time(d)}` }
const SEEN = { today: 'here today', yesterday: 'here yesterday', week: 'here this week' }
const NAME: Record<PresenceState, string> = { available: 'Available', away: 'Away', focus: 'In focus', call: 'In a call', leave: 'On leave', offline: 'Offline', none: '' }

/** "Away", "On leave · back on Monday", "Offline · here yesterday". */
export function describe(p: Person | undefined, more = true): string {
  if (!p || p.state === 'none') return ''
  const words = [p.state === 'focus' && p.until ? `In focus until ${untilWord(p.until)}` : p.state === 'offline' && p.off ? 'Outside work hours' : NAME[p.state]]
  if (p.state === 'leave' && p.back) words.push(`back ${dayWord(p.back)}`)
  if (p.place && p.state !== 'leave') words.push(p.place === 'home' ? 'working from home' : 'half day')
  if (p.state === 'offline' && p.seen) words.push(SEEN[p.seen])
  if (more && (p.emoji || p.text)) words.push([p.emoji, p.text].filter(Boolean).join(' '))
  return words.join(' · ')
}

/* ---------------- The mark on an avatar ---------------- */
/** Each state has its own shape, so colour is never the only sign. */
const SHAPES: Record<Exclude<PresenceState, 'none'>, ReactNode> = {
  available: <><circle cx="8" cy="8" r="7" fill="#1b8a55" /><path d="m4.9 8.3 2.2 2.2 4-4.6" fill="none" stroke="#fff" strokeWidth="1.9" strokeLinecap="round" strokeLinejoin="round" /></>,
  away: <><circle cx="8" cy="8" r="7" fill="#f0b429" /><path d="M8 4.2V8l2.6 1.7" fill="none" stroke="#111" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" /></>,
  focus: <><circle cx="8" cy="8" r="7" fill="#d1432b" /><path d="M4.6 8h6.8" stroke="#fff" strokeWidth="2.4" strokeLinecap="round" /></>,
  call: <><rect x="1" y="1" width="14" height="14" rx="4" fill="#6b46d6" /><path d="M4 6h5v4H4zM9.6 7.6 12 6v4L9.6 8.4z" fill="#fff" stroke="#fff" strokeWidth=".8" strokeLinejoin="round" /></>,
  leave: <><path d="M8 .8 15.2 8 8 15.2.8 8z" fill="#b83a84" stroke="#b83a84" strokeLinejoin="round" /><path d="M5.4 8h5.2M8.6 6l2 2-2 2" fill="none" stroke="#fff" strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" /></>,
  offline: <circle cx="8" cy="8" r="5.7" fill="#fff" stroke="#767676" strokeWidth="2.4" />,
}
export function PresenceDot({ id, size = 14, quiet }: { id?: string | null; size?: number; /** The words are already next to it. */ quiet?: boolean }) {
  const p = usePresence(id)
  if (!p || p.state === 'none') return null
  const words = describe(p)
  return <span className="pres" data-state={p.state} title={words} style={{ width: size, height: size }} {...(quiet ? { 'aria-hidden': true } : { role: 'img', 'aria-label': words })}>
    <svg viewBox="0 0 16 16" width="100%" height="100%" aria-hidden="true">{SHAPES[p.state]}</svg></span>
}
/** An avatar with its mark. */
export function Face({ id, name, color, size = 32, quiet }: { id?: string | null; name?: string; color?: string; size?: number; quiet?: boolean }) {
  return <span className="face"><Avatar name={name} color={color} size={size} /><PresenceDot id={id} quiet={quiet} size={Math.max(11, Math.min(18, Math.round(size * .36)))} /></span>
}
/** For the line under a name: their state, then what they do. */
export function PresenceLine({ id, children }: { id?: string | null; children?: ReactNode }) {
  const words = describe(usePresence(id))
  return <>{words}{words && children ? ' · ' : ''}{children}</>
}

/* ---------------- Above the message box ---------------- */
/** Says so when now isn't a good moment, and offers to tell you when it is. */
export function AwayLine({ id }: { id?: string | null }) {
  const p = usePresence(id), name = firstName(useDirectory().byId(id)?.name)
  const watching = useWatching(id ?? '')
  const { run, busy } = useAction()
  if (!p || !name) return null
  const [text, watch] = p.state === 'leave' ? [`${name} is on leave${p.back ? `, back ${dayWord(p.back)}` : ''}.`, true]
    : p.state === 'focus' ? [`${name} is in focus${p.until ? ` until ${untilWord(p.until)}` : ''} and won't be disturbed.`, true]
      : p.state === 'offline' && p.off ? [`It's outside ${name}'s work hours. They'll see this when they're back.`, true] : ['', false]
  if (!text) return null
  const flip = () => run(async () => { await put(`/presence/${id}/watch`, { on: !watching }); if (watching) store.watching.delete(id!); else store.watching.add(id!); tell() }, watching ? undefined : `We'll tell you once ${name} is back.`)
  return <div className="away-line" role="status"><PresenceDot id={id} quiet size={13} /><span>{text}</span>
    {watch && <button type="button" className="link-btn" disabled={busy} aria-pressed={watching} onClick={flip}>{watching ? "We'll tell you" : "Tell me when they're back"}</button>}</div>
}

/* ---------------- Your own status ---------------- */
const openStatus = () => dispatchEvent(new Event('pt:status'))

/** In your menu: how others see you now, and the way to change it. */
export function MyStatus({ onPick }: { onPick: () => void }) {
  const { me } = useAuth()
  const p = usePresence(me?.memberId), mine = useMyPresence()
  const { run, busy } = useAction()
  if (!mine) return null
  const busyNow = mine.inCall || mine.mode !== 'Auto'
  return <div className="my-status">
    <button type="button" role="menuitem" onClick={() => { onPick(); openStatus() }}><PresenceDot id={me?.memberId} quiet size={16} />
      <span className="option-text"><b>{mine.hidden ? 'Not sharing' : describe(p, false) || 'Available'}</b><small>{[mine.emoji, mine.text].filter(Boolean).join(' ') || 'Set your status'}</small></span></button>
    {busyNow && !mine.hidden && <button type="button" role="menuitem" className="btn small ghost" disabled={busy} onClick={() => run(async () => setMine(await put<MyPresence>('/presence/mode', { mode: 'Auto' })))}>I'm back</button>}
  </div>
}

const at = (h: number, m = 0, days = 0) => { const d = new Date(); d.setDate(d.getDate() + days); d.setHours(h, m, 0, 0); return d }
const after = (min: number) => new Date(Date.now() + min * 60_000)
const tomorrow = () => { const [h, m] = (store.hours?.start ?? '09:30').split(':').map(Number); return at(h, m, 1) }
const FOR = [{ value: '30', label: '30 minutes' }, { value: '60', label: '1 hour' }, { value: '120', label: '2 hours' }, { value: 'tomorrow', label: 'Until tomorrow' }, { value: 'custom', label: 'Choose a time' }]
const CLEAR = [{ value: '30', label: 'After 30 minutes' }, { value: '60', label: 'After 1 hour' }, { value: '240', label: 'After 4 hours' }, { value: 'day', label: 'At the end of today' }, { value: 'week', label: 'At the end of the week' }, { value: '', label: "Don't clear" }]
const QUICK: [string, string, string][] = [['🍽️', 'At lunch', '60'], ['🎧', 'Deep work', '120'], ['🚆', 'Commuting', '60'], ['📅', 'In meetings', '240'], ['☕', 'Short break', '30']]
const moment = (v: string) => (v === '' ? null : v === 'tomorrow' ? tomorrow() : v === 'day' ? at(23, 59) : v === 'week' ? at(23, 59, (7 - new Date().getDay()) % 7) : after(Number(v)))

function StatusDialog() {
  const [open, setOpen] = useState(false)
  useEffect(() => { const f = () => setOpen(true); addEventListener('pt:status', f); return () => removeEventListener('pt:status', f) }, [])
  return open && store.me ? <StatusForm mine={store.me} onClose={() => setOpen(false)} /> : null
}
function StatusForm({ mine, onClose }: { mine: MyPresence; onClose: () => void }) {
  const [mode, setMode] = useState(mine.mode)
  const [length, setLength] = useState(mine.mode === 'Focus' ? 'keep' : '60')
  const [day, setDay] = useState(todayIso()), [clock, setClock] = useState('18:00')
  const [emoji, setEmoji] = useState(mine.emoji), [text, setText] = useState(mine.text)
  const [clear, setClear] = useState(mine.textUntil ? 'keep' : mine.text ? '' : '60')
  const [error, setError] = useState('')
  const toast = useToast()
  const { run, busy } = useAction()
  const first = useRef<HTMLInputElement>(null)
  const save = () => {
    let until = length === 'keep' ? mine.until : length === 'custom' ? new Date(`${day}T${clock}:00`).toISOString() : moment(length)!.toISOString()
    if (mode !== 'Focus') until = null
    if (until && until <= new Date().toISOString()) { setError('Pick a time later than now.'); return }
    void run(async () => {
      try {
        if (mode !== mine.mode || until !== mine.until) await put('/presence/mode', { mode, until })
        const words = text.trim(), gone = !words && !emoji
        setMine(await put<MyPresence>('/presence/status', { emoji, text: words, until: gone ? null : clear === 'keep' ? mine.textUntil : moment(clear)?.toISOString() ?? null }))
        toast('Status saved.'); onClose()
      } catch (e) { if (e instanceof ApiError && e.status === 400) setError(e.message); else throw e }
    })
  }
  const pick = (value: MyPresence['mode'], title: string, about: string, extra?: ReactNode) => <div className={'status-pick' + (mode === value ? ' on' : '')}>
    <label><input type="radio" name="status" checked={mode === value} onChange={() => setMode(value)} /><span><b>{title}</b><small>{about}</small></span></label>{mode === value && extra}</div>
  return (
    <Modal title="Your status" size="small" onClose={onClose} footer={<><button type="button" className="btn ghost" onClick={onClose}>Cancel</button><button type="button" className="btn" disabled={busy} onClick={save}>Save</button></>}>
      <div className="status-form">
        <div className="field"><label htmlFor="status-text">What are you up to?</label>
          <span className="status-text"><input className="input" aria-label="Emoji" value={emoji} placeholder="🙂" onChange={e => setEmoji(e.target.value.slice(0, 16))} />
            <input ref={first} id="status-text" className="input" value={text} maxLength={80} placeholder="e.g. Preparing the demo" onChange={e => setText(e.target.value)} />
            {(text || emoji) && <button type="button" className="round-btn" aria-label="Clear status" onClick={() => { setText(''); setEmoji('') }}><Icon name="x" size={16} /></button>}</span>
          <span className="chips">{QUICK.map(([e, t, c]) => <button key={t} type="button" className="btn small ghost" onClick={() => { setEmoji(e); setText(t); setClear(c) }}>{e} {t}</button>)}</span></div>
        <Field label="Clear it">{id => <Select id={id} value={clear} onChange={setClear} options={mine.textUntil ? [{ value: 'keep', label: `At ${untilWord(mine.textUntil)}` }, ...CLEAR] : CLEAR} />}</Field>
        <div role="radiogroup" aria-label="Availability" className="status-picks">
          {pick('Auto', 'Available', 'Changes by itself when you step away, join a call or are on leave.')}
          {pick('Focus', 'Focus', 'No sounds or desktop notifications.', <div className="status-for"><Select label="How long" value={length} onChange={setLength} options={mine.until && mine.mode === 'Focus' ? [{ value: 'keep', label: `Until ${untilWord(mine.until)}` }, ...FOR] : FOR} />
            {length === 'custom' && <span className="status-when"><DatePicker label="Focus until, day" value={day} onChange={setDay} min={todayIso()} /><TimePicker label="Focus until, time" value={clock} onChange={setClock} /></span>}</div>)}
          {pick('Offline', 'Appear offline', 'You can keep working. Others see you as offline until you change it.')}
        </div>
        {error && <span className="err" role="alert">{error}</span>}
        <Link to="/settings/emails" className="small" onClick={onClose}>Notification and availability settings</Link>
      </div>
    </Modal>
  )
}

/** Settings: whether others see anything at all. */
export function ShareSwitch({ children }: { children: (on: boolean, flip: (on: boolean) => void) => ReactNode }) {
  const mine = useMyPresence()
  const { run } = useAction()
  return <>{children(!mine?.hidden, on => { void run(async () => setMine(await put<MyPresence>('/presence/share', { on }))) })}</>
}
