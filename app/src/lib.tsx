import { createContext, useCallback, useContext, useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { ApiError, get, onSignedOut, post, setToken, tryRestoreSession } from './api'
import { useRememberedFestival } from './daily'
import { forgetPerson } from './leftovers'
import { setWork } from './work'
import type { Invitation, Me, Member, Session, Theme, WorkspaceChoice } from './types'

/* ---------------- Session ---------------- */
/** Where to go right after signing in (set by the sign-in page before the session is stored). */
export const afterSignIn = { path: '/', /** After the invitations have been answered. */ then: '/' }
/** Things to finish while still signed in, such as stopping this browser's notifications. */
export const beforeSignOut: (() => Promise<unknown>)[] = []
interface AuthState {
  me: Me | null; workspaces: WorkspaceChoice[]; ready: boolean; invitations: Invitation[]
  signedIn: (s: Session) => void; signOut: () => Promise<void>; switchTo: (id: string, to?: string) => Promise<void>; reloadMe: () => Promise<void>
}
const AuthCtx = createContext<AuthState>(null!)
export const useAuth = () => useContext(AuthCtx)

export function AuthProvider({ children }: { children: ReactNode }) {
  const [me, setMe] = useState<Me | null>(null)
  const [workspaces, setWorkspaces] = useState<WorkspaceChoice[]>([])
  const [ready, setReady] = useState(false)
  const [invitations, setInvitations] = useState<Invitation[]>([])

  const signedIn = useCallback((s: Session) => { forget(); setToken(s.accessToken); setZone(s.me.timeZone); setWork(s.me.work); setMe(s.me); setWorkspaces(s.workspaces); setInvitations(s.invitations ?? []) }, [])
  const reloadMe = useCallback(async () => {
    const m = await get<Me>('/me'); setZone(m.timeZone); setWork(m.work); setMe(m)
  }, [])

  useEffect(() => {
    tryRestoreSession<Session>().then(s => { if (s) signedIn(s); setReady(true) })
    return onSignedOut(ended => { if (ended) forgetPerson(); forget(); setMe(null) })
  }, [signedIn])

  const value = useMemo<AuthState>(() => ({
    me, workspaces, ready, invitations, signedIn, reloadMe,
    signOut: async () => { await Promise.allSettled(beforeSignOut.map(f => f())); try { await post('/auth/logout') } finally { forgetPerson(); forget(); setToken(null); setMe(null) } },
    switchTo: async (id: string, to = '/') => { signedIn(await post<Session>('/auth/switch', { workspaceId: id })); location.assign(to) },
  }), [me, workspaces, ready, invitations, signedIn, reloadMe])
  return <AuthCtx.Provider value={value}>{children}</AuthCtx.Provider>
}

export const isAdmin = (me: Me | null) => me?.role === 'Admin' || me?.role === 'Owner'
export const isLead = (me: Me | null) => isAdmin(me) || me?.role === 'Lead'
export const isGuest = (me: Me | null) => me?.role === 'Guest'
/** The switches from Settings, Roles & permissions. The server checks them too; this is for hiding or explaining. */
export type Permission = 'projects.create' | 'projects.edit' | 'projects.archive' | 'tasks.create' | 'tasks.assign' | 'tasks.edit' | 'tasks.delete' | 'hours.see' | 'timesheets.approve' | 'leave.approve'
  | 'people.invite' | 'people.manage' | 'places.manage' | 'report.see' | 'data.export' | 'calls.start' | 'ai.use' | 'billing.manage' | 'workspace.settings'
export const can = (me: Me | null, what: Permission) => !!me?.can?.includes(what)
/** Inside one project: its lead can always run it. */
export const canIn = (me: Me | null, project: { leadMemberId: string | null } | null | undefined, what: Permission) => can(me, what) || (!!me && !isGuest(me) && project?.leadMemberId === me.memberId)
/** Has a team to look after: hours to see, weeks to approve. */
export const runsTeam = (me: Me | null) => isLead(me) || !!me?.managesPeople || can(me, 'hours.see') || can(me, 'timesheets.approve')
/** "Ask Karan to do this." */
export const askWho = (me: Me | null, what = 'if you need this') => `Ask ${me?.ask ? firstName(me.ask) : 'an owner or admin'} ${what}.`

/* ---------------- Toasts ---------------- */
/** `to` opens a page, `onClick` does something (Undo). */
interface ToastLink { label: string; to?: string; onClick?: () => void }
type Toast = { text: string; error?: boolean; link?: ToastLink } | null
const ToastCtx = createContext<(text: string, error?: boolean, link?: ToastLink) => void>(() => {})
export const useToast = () => useContext(ToastCtx)
export function ToastProvider({ children }: { children: ReactNode }) {
  const [toast, setToastState] = useState<Toast>(null)
  const timer = useRef<number>(0)
  const show = useCallback((text: string, error = false, link?: ToastLink) => {
    setToastState({ text, error, link }); clearTimeout(timer.current)
    timer.current = window.setTimeout(() => setToastState(null), link ? 6000 : 3800)
  }, [])
  return (
    <ToastCtx.Provider value={show}>
      {children}
      <div aria-live="polite">{toast && <div className={'toast' + (toast.error ? ' error' : '')} role="status">{toast.text}{toast.link && (toast.link.to ? <Link to={toast.link.to} onClick={() => setToastState(null)}>{toast.link.label}</Link> : <button type="button" className="toast-do" onClick={() => { setToastState(null); toast.link?.onClick?.() }}>{toast.link.label}</button>)}</div>}</div>
    </ToastCtx.Provider>
  )
}

/* ---------------- Data loading ---------------- */
/** What each address answered last time, kept in memory only and cleared on sign-out. Pages show it at once and refresh behind it, so nothing blinks. */
const cache = new Map<string, unknown>()
/** Answers asked for ahead of time and still on their way. */
const ahead = new Map<string, Promise<unknown>>()
const forget = () => { cache.clear(); ahead.clear() }
export const forgetPages = forget
/** Something a page wants to find again when it is opened next, for this session only. */
export const kept = { get: <T,>(key: string) => cache.get(key) as T | undefined, set: (key: string, v: unknown) => { cache.set(key, v) } }
/** Fetches what a page will need just before it opens (the pointer is on its link), so it opens filled in. Does nothing for what is already known. */
export function prefetch(paths: string[]) {
  for (const path of paths) {
    if (cache.has(path) || ahead.has(path)) continue
    const p = get(path)
    ahead.set(path, p)
    p.then(d => { if (ahead.get(path) === p) cache.set(path, d) }).catch(() => {}).finally(() => { if (ahead.get(path) === p) ahead.delete(path) })
  }
}
/** Tells every open page that something was added or changed, so lists refresh quietly. */
export const changed = () => { ahead.clear(); dispatchEvent(new Event('pt:changed')) }
export function useData<T>(path: string | null, deps: unknown[] = []) {
  const known = (p: string | null) => (p ? (cache.get(p) as T | undefined) ?? null : null)
  const [state, setState] = useState<{ path: string | null; data: T | null }>(() => ({ path, data: known(path) }))
  const [error, setError] = useState<ApiError | null>(null)
  const [loading, setLoading] = useState(true)
  const [tick, setTick] = useState(0)
  let data = state.data
  if (path && state.path !== path) {
    // Settled while drawing, so what is known shows in the very first frame. Another filter of the same list keeps the old rows until the new ones arrive.
    data = cache.has(path) ? known(path) : state.path?.split('?')[0] === path.split('?')[0] ? state.data : null
    setState({ path, data }); setError(null)
  }
  const setData = useCallback<React.Dispatch<React.SetStateAction<T | null>>>(v => setState(old => {
    const next = typeof v === 'function' ? (v as (o: T | null) => T | null)(old.data) : v
    if (old.path && next !== null) cache.set(old.path, next)
    return { path: old.path, data: next }
  }), [])
  useEffect(() => {
    if (!path) { setLoading(false); return }
    let live = true
    setLoading(true)
    const early = tick === 0 ? ahead.get(path) as Promise<T> | undefined : undefined
    ;(early ?? get<T>(path)).then(d => { cache.set(path, d); if (live) { setState({ path, data: d }); setError(null) } })
      .catch(e => { if (live) setError(e instanceof ApiError ? e : new ApiError(0, 'Network problem. Check your connection.')) })
      .finally(() => { if (live) setLoading(false) })
    return () => { live = false }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [path, tick, ...deps])
  const reload = useCallback(() => setTick(t => t + 1), [])
  useEffect(() => { addEventListener('pt:changed', reload); return () => removeEventListener('pt:changed', reload) }, [reload])
  return { data, setData, error, loading, reload }
}

/** The person changed their mind in a question that came up while saving: undo it, say nothing. */
export class Cancelled extends Error {}
/** Runs an action, shows errors as a toast, returns whether it worked. */
export function useAction() {
  const toast = useToast()
  const [busy, setBusy] = useState(false)
  const run = useCallback(async <T,>(fn: () => Promise<T>, success?: string): Promise<T | undefined> => {
    setBusy(true)
    try { const r = await fn(); if (success) toast(success); return r }
    catch (e) { if (!(e instanceof Cancelled)) toast(e instanceof ApiError ? e.message : 'Something went wrong. Please try again.', true); return undefined }
    finally { setBusy(false) }
  }, [toast])
  return { run, busy }
}

/* ---------------- Team directory (names, colours) ---------------- */
interface Directory { members: Member[]; byId: (id: string | null | undefined) => Member | undefined; reload: () => void }
const DirCtx = createContext<Directory>({ members: [], byId: () => undefined, reload: () => {} })
export const useDirectory = () => useContext(DirCtx)
export function DirectoryProvider({ children }: { children: ReactNode }) {
  const { data, reload } = useData<Member[]>('/members')
  const value = useMemo<Directory>(() => {
    const map = new Map((data ?? []).map(m => [m.id, m]))
    return { members: (data ?? []).filter(m => m.status !== 'Removed'), byId: id => (id ? map.get(id) : undefined), reload }
  }, [data, reload])
  return <DirCtx.Provider value={value}>{children}</DirCtx.Provider>
}

/* ---------------- Festival theme ---------------- */
const ThemeCtx = createContext<Theme | null>(null)
export const useFestival = () => useContext(ThemeCtx)
export function ThemeProvider({ children }: { children: ReactNode }) {
  const { data: loaded, loading } = useData<Theme | null>('/theme')
  const data = useRememberedFestival(loaded, loading)
  useLayoutEffect(() => {
    const root = document.documentElement.style
    if (data) { root.setProperty('--header-bg', data.background); root.setProperty('--accent', data.accent) }
    else { root.removeProperty('--header-bg'); root.removeProperty('--accent') }
  }, [data])
  return <ThemeCtx.Provider value={data ?? null}>{children}</ThemeCtx.Provider>
}

/* ---------------- Back button ---------------- */
/** A page with unsaved changes sets `hold` to ask before going back. Listening starts here because it has to come before the router's own listener. */
export const backButton: { hold: ((e: PopStateEvent) => void) | null } = { hold: null }
addEventListener('popstate', e => backButton.hold?.(e))

/* ---------------- Formatting (Indian English) ---------------- */
const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec']
const DAYS = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday']
export const parseDate = (d: string) => { const [y, m, day] = d.slice(0, 10).split('-').map(Number); return new Date(y, m - 1, day) }
export const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
export const addDays = (d: string, n: number) => { const x = parseDate(d); x.setDate(x.getDate() + n); return iso(x) }
export const weekStartOf = (d: string) => { const x = parseDate(d); x.setDate(x.getDate() - ((x.getDay() + 6) % 7)); return iso(x) }
/* One clock for work: "today", weeks, late and due follow the workspace's time zone, as on the server, wherever the person or their laptop is.
   Moments (when a message came) and greetings follow the person's own device. */
let zone = 'Asia/Kolkata'
export const setZone = (z: string | undefined) => { if (z) zone = z }
export const todayIso = () => { try { return new Intl.DateTimeFormat('en-CA', { timeZone: zone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date()) } catch { return iso(new Date()) } }
export const greeting = () => { const h = new Date().getHours(); return h >= 5 && h < 12 ? 'Good morning' : h >= 12 && h < 17 ? 'Good afternoon' : 'Good evening' }
export const fmtDate = (d: string | null | undefined) => { if (!d) return '—'; const x = parseDate(d); return `${x.getDate()} ${MONTHS[x.getMonth()]}` }
export const fmtDay = (d: string) => { const x = parseDate(d); return `${DAYS[x.getDay()]}, ${x.getDate()} ${MONTHS[x.getMonth()]}` }
export const shortDay = (d: string) => DAYS[parseDate(d).getDay()].slice(0, 3)
export const fmtRange = (a: string | null, b: string | null) => (a || b ? `${fmtDate(a)} – ${fmtDate(b)}` : 'No dates')
export const hrs = (n: number) => `${Math.round(n * 100) / 100}h`
export const firstName = (name: string | undefined) => (name ?? '').split(' ')[0]
export const initials = (name: string | undefined) => (name ?? '?').split(/\s+/).filter(Boolean).slice(0, 2).map(w => w[0]!.toUpperCase()).join('')
export function weekNumber(d: string) {
  const x = parseDate(d); x.setDate(x.getDate() + 3 - ((x.getDay() + 6) % 7))
  const y = new Date(x.getFullYear(), 0, 4)
  return 1 + Math.round(((x.getTime() - y.getTime()) / 86400000 - 3 + ((y.getDay() + 6) % 7)) / 7)
}
export function ago(ts: string | null | undefined) {
  if (!ts) return ''
  const s = (Date.now() - new Date(ts).getTime()) / 1000
  if (s < 60) return 'just now'
  if (s < 3600) return `${Math.floor(s / 60)} min ago`
  if (s < 86400) return `${Math.floor(s / 3600)}h ago`
  if (s < 7 * 86400) return `${Math.floor(s / 86400)}d ago`
  return fmtDate(ts.slice(0, 10))
}
export function dueLabel(t: { dueDate: string | null; isLate: boolean; daysLate: number; status: string }) {
  if (t.status === 'Done') return { text: 'Done', tone: 'mint' }
  if (t.status === 'Cancelled') return { text: 'Cancelled', tone: 'sand' }
  if (t.status === 'Waiting' && t.dueDate) return { text: 'Paused', tone: 'sand' }
  if (!t.dueDate) return { text: 'No due date', tone: 'sand' }
  if (t.isLate) return { text: t.daysLate === 1 ? '1 day late' : `${t.daysLate} days late`, tone: 'coral' }
  const days = Math.round((parseDate(t.dueDate).getTime() - parseDate(todayIso()).getTime()) / 86400000)
  if (days === 0) return { text: 'Due today', tone: 'yellow' }
  if (days === 1) return { text: 'Due tomorrow', tone: 'yellow' }
  if (days <= 6) return { text: `Due ${shortDay(t.dueDate)}`, tone: 'yellow' }
  return { text: `Due ${fmtDate(t.dueDate)}`, tone: 'sand' }
}
export const LEAVE_LABEL: Record<string, string> = { Leave: 'Leave', Sick: 'Sick leave', HalfDay: 'Half day', WorkFromHome: 'Work from home' }
/** Paise as rupees: whole rupees stay whole. */
export const inr = (paise: number) => '₹' + (paise / 100).toLocaleString('en-IN', { minimumFractionDigits: paise % 100 ? 2 : 0, maximumFractionDigits: 2 })
/** A moment, as a date in the reader's own time zone, with the year. */
export const fmtMoment = (ts: string | null | undefined) => (ts ? new Date(ts).toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: 'numeric' }) : '—')
export const planName = (p: string) => p.charAt(0).toUpperCase() + p.slice(1)
export const fileSize = (n: number) => (n < 1048576 ? `${Math.round(n / 1024)} KB` : n < 1073741824 ? `${(n / 1048576).toFixed(1)} MB` : `${(n / 1073741824).toFixed(1)} GB`)
