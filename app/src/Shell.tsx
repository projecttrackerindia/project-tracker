import { createContext, lazy, Suspense, useCallback, useContext, useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { Link, NavLink, Outlet, useLocation, useNavigate, useNavigationType } from 'react-router-dom'
import { get } from './api'
import { useAi } from './ai'
import { Boundary } from './Boundary'
import { Menu, Popover } from './controls'
import { DailyArt, useLookName } from './daily'
import { can, changed, firstName, fmtMoment, greeting, isGuest, runsTeam, useAuth, useData, useFestival, prefetch, todayIso, weekStartOf } from './lib'
import { Bell } from './notify'
import { useCreate } from './popups'
import { Face, MyStatus, PresenceDot } from './presence'
import { Avatar, Icon, Loading, Logo } from './ui'

/** The main menu. `also` lists other addresses that belong to the same place, so the right item stays lit. */
const TABS: { to: string; label: string; icon: string; end?: boolean; also?: string[] }[] = [
  { to: '/', label: 'Home', icon: 'home', end: true, also: ['/welcome'] },
  { to: '/my-work', label: 'My work', icon: 'user' },
  { to: '/projects', label: 'Projects', icon: 'folder' },
  { to: '/tasks', label: 'Tasks', icon: 'list', also: ['/board'] },
  { to: '/calendar', label: 'Calendar', icon: 'calendar', also: ['/leave', '/holidays'] },
  { to: '/time', label: 'Time', icon: 'clock' },
  { to: '/messages', label: 'Messages', icon: 'chat' },
  { to: '/report', label: 'Report', icon: 'chart' },
]
/** What each place shows first. Fetched when the pointer or a finger reaches its link. */
const needs = (to: string, lead: boolean): string[] => {
  const week = weekStartOf(todayIso())
  switch (to) {
    case '/': return ['/dashboard', '/time/week-check', '/tasks?overdue=true&take=6', '/tasks?dueThisWeek=true&take=6']
    case '/my-work': return ['/my-work', '/time/week-check', '/tasks?mine=true&open=true', '/timer', '/workspace']
    case '/projects': return ['/projects']
    case '/tasks': return ['/tasks/groups?by=status', '/projects']
    case '/calendar': return ['/projects', '/offices']
    case '/time': return [`/time/week?weekStart=${week}`, '/timer', '/tasks?mine=true&open=true', '/tasks?open=true&take=100', '/workspace', ...(lead ? ['/timesheets/review', `/time/team?weekStart=${week}`] : [])]
    case '/messages': return ['/conversations']
    case '/report': return [`/reports/weekly?weekStart=${week}`]
    case '/notifications': return ['/notifications']
    case '/files': return ['/files?', '/files/space', '/projects']
    case '/org': return ['/teams']
    case '/settings': return ['/workspace', '/teams', '/offices']
    default: return []
  }
}
const useAhead = () => { const lead = runsTeam(useAuth().me); return (to: string) => { const go = () => prefetch(needs(to, lead)); return { onPointerEnter: go, onFocus: go } } }
/** The menu for this person: no Report where the role doesn't include it. */
const useTabs = () => { const { me } = useAuth(); return TABS.filter(t => t.to !== '/report' || can(me, 'report.see')) }

/** Inside one project (its list or board) the menu shows Projects, where its back link leads. */
const place = (l: { pathname: string; search: string }) => (/^\/(tasks|board|plan|files)$/.test(l.pathname) && new URLSearchParams(l.search).get('project') ? '/projects' : l.pathname)
const lit = (path: string, t: (typeof TABS)[number]) => (t.end ? path === t.to : path === t.to || path.startsWith(t.to + '/')) || !!t.also?.some(x => path.startsWith(x))

interface SearchResults {
  tasks: { id: string; key: string; title: string; status: string; color: string }[]
  projects: { id: string; name: string; key: string; color: string }[]
  people: { id: string; name: string; title: string; avatarColor: string }[]
  totals?: { tasks: number; projects: number; people: number }
}

function Search() {
  const [q, setQ] = useState('')
  const [open, setOpen] = useState(false)
  const [res, setRes] = useState<SearchResults | null>(null)
  const [active, setActive] = useState(0)
  const nav = useNavigate()
  const box = useRef<HTMLDivElement>(null)

  useEffect(() => {
    if (q.trim().length < 2) { setRes(null); return }
    const t = setTimeout(() => get<SearchResults>('/search?q=' + encodeURIComponent(q.trim())).then(setRes).catch(() => setRes(null)), 180)
    return () => clearTimeout(t)
  }, [q])
  useEffect(() => {
    const close = (e: MouseEvent) => { if (!box.current?.contains(e.target as Node)) setOpen(false) }
    const key = (e: KeyboardEvent) => {
      if ((e.key === 'k' && (e.metaKey || e.ctrlKey)) || (e.key === '/' && !(e.target as HTMLElement).closest('input,textarea'))) {
        e.preventDefault(); setOpen(true); box.current?.querySelector('input')?.focus()
      }
    }
    document.addEventListener('mousedown', close); document.addEventListener('keydown', key)
    return () => { document.removeEventListener('mousedown', close); document.removeEventListener('keydown', key) }
  }, [])

  // Each kind ends with a way to the full list when there is more than fits here.
  const all = (kind: string, to: string, n: number, shown: number) => (n > shown ? [{ to, node: <span className="see-all">See all {n.toLocaleString('en-IN')} {kind}<Icon name="right" size={14} /></span> }] : [])
  const find = encodeURIComponent(q.trim())
  const parts = res ? [
    { name: 'Tasks', links: [...res.tasks.map(t => ({ to: `/tasks/${t.id}`, node: <><span className="dot-sq" style={{ background: t.color }} /><span className="small muted">{t.key}</span><span className="hit">{t.title}</span>{t.status === 'Done' && <span className="small muted">Done</span>}</> })), ...all('tasks', `/tasks?q=${find}`, res.totals?.tasks ?? 0, res.tasks.length)] },
    { name: 'Projects', links: [...res.projects.map(p => ({ to: `/tasks?project=${p.id}`, node: <><span className="dot-sq" style={{ background: p.color }} /><span className="hit">{p.name}</span><span className="small muted">{p.key}</span></> })), ...all('projects', `/projects?q=${find}`, res.totals?.projects ?? 0, res.projects.length)] },
    { name: 'People', links: [...res.people.map(p => ({ to: `/tasks?assignee=${p.id}`, node: <><Face id={p.id} name={p.name} color={p.avatarColor} size={24} /><span className="hit">{p.name}</span><span className="small muted">{p.title}</span></> })), ...all('people', `/org?q=${find}`, res.totals?.people ?? 0, res.people.length)] },
  ].filter(p => p.links.length) : []
  const links = parts.flatMap(p => p.links)
  const go = (to: string) => { setOpen(false); setQ(''); nav(to) }

  return (
    <div ref={box} className={'search-box' + (open ? ' open' : '')}>
      <label className={'search' + (open ? ' open' : '')} onClick={() => setOpen(true)}>
        <Icon name="search" size={16} />
        <input value={q} placeholder="Search" aria-label="Search tasks, projects and people"
          onFocus={() => setOpen(true)} onChange={e => { setQ(e.target.value); setActive(0) }}
          onKeyDown={e => {
            if (e.key === 'ArrowDown') { e.preventDefault(); setActive(a => Math.min(a + 1, links.length - 1)) }
            if (e.key === 'ArrowUp') { e.preventDefault(); setActive(a => Math.max(a - 1, 0)) }
            if (e.key === 'Enter' && links[active]) go(links[active].to)
            if (e.key === 'Escape') setOpen(false)
          }} />
      </label>
      {open && res && (
        <div className="search-results" role="listbox">
          {links.length === 0 && <p className="muted small" style={{ margin: 12 }}>Nothing matches “{q}”.</p>}
          {parts.map(p => { const at = links.indexOf(p.links[0]); return <div key={p.name} role="group" aria-label={p.name}><h4>{p.name}</h4>
            {p.links.map((l, i) => <a key={l.to} href={l.to} className={at + i === active ? 'active' : ''} onClick={e => { e.preventDefault(); go(l.to) }} role="option" aria-selected={at + i === active}>{l.node}</a>)}</div> })}
        </div>
      )}
    </div>
  )
}

/** Unread notifications and unread chat messages, refreshed every minute and when the tab comes back into view. */
function useUnread() {
  const [n, setN] = useState({ notes: 0, chats: 0 })
  useEffect(() => {
    let live = true
    const load = () => Promise.all([
      get<{ unread: number }>('/notifications?kind=__count').then(r => r.unread).catch(() => 0),
      get<{ unread: number }>('/conversations/unread').then(r => r.unread).catch(() => 0),
    ]).then(([notes, chats]) => { if (live) setN({ notes, chats }) })
    load()
    const t = setInterval(load, 60000)
    const onVisible = () => { if (document.visibilityState === 'visible') load() }
    document.addEventListener('visibilitychange', onVisible)
    addEventListener('pt:unread', load)
    return () => { live = false; clearInterval(t); document.removeEventListener('visibilitychange', onVisible); removeEventListener('pt:unread', load) }
  }, [])
  return n
}

/** A message from the people who run Project Tracker (planned maintenance, news). Hidden once closed, until the text changes. */
function Announcement() {
  const { data } = useData<{ text: string }>('/announcement')
  const [closed, setClosed] = useState(() => { try { return localStorage.getItem('pt:announcement') ?? '' } catch { return '' } })
  if (!data?.text || closed === data.text) return null
  return <div className="announce" role="status"><Icon name="bell" size={16} /><span>{data.text}</span>
    <button className="link-btn" onClick={() => { setClosed(data.text); try { localStorage.setItem('pt:announcement', data.text) } catch { /* closed for this page only */ } }}>Close</button></div>
}

/** The workspace will ask for a second step, and this person has none yet. Stays until it is done. */
function SecondStepNotice() {
  const { me } = useAuth()
  if (!me?.secondStepBy) return null
  return <div className="announce" role="status"><Icon name="lock" size={16} /><span>{me.workspaceName} asks for a second step when you sign in. Please set it up by {fmtMoment(me.secondStepBy)}.</span>
    <Link to="/settings/devices">Set it up</Link></div>
}

/** Places that aren't in the main menu, in one order everywhere (your menu, and "More" on phones). */
function usePlaces() {
  const { me } = useAuth()
  const { status: ai, on: aiOn } = useAi()
  return [
    ...(ai?.available && (aiOn || can(me, 'workspace.settings')) ? [{ to: '/assistant', label: 'AI agents', icon: 'spark' }] : []),
    { to: '/files', label: 'Files', icon: 'clip' }, { to: '/leave', label: 'Leave & time off', icon: 'leave' }, { to: '/holidays', label: 'Holidays & festivals', icon: 'sun' },
    ...(isGuest(me) ? [] : [{ to: '/org', label: 'Org chart', icon: 'org' }]), { to: '/notifications', label: 'Notifications', icon: 'bell' },
    { to: '/settings', label: 'Settings', icon: 'settings' }, { to: '/help', label: 'Help & support', icon: 'help' },
  ]
}

function Person({ onPick, places }: { onPick: () => void; places: { to: string; label: string; icon: string }[] }) {
  const { me, workspaces, signOut, switchTo } = useAuth()
  const ahead = useAhead()
  return <>
    <Link to="/settings/profile" role="menuitem" className="me-card" onClick={onPick}><Avatar name={me?.name} color={me?.avatarColor} size={40} />
      <span className="option-text"><b>{me?.name}</b><small>{me?.email}</small></span></Link>
    <MyStatus onPick={onPick} />
    <div className="menu-line" />
    {places.map(p => <Link key={p.to} to={p.to} role="menuitem" {...ahead(p.to)} onClick={onPick}><Icon name={p.icon} size={17} />{p.label}</Link>)}
    {workspaces.length > 1 && <><div className="menu-line" /><h4>Workspaces</h4>
      {workspaces.map(w => <button key={w.id} type="button" role="menuitem" onClick={() => { onPick(); if (w.id !== me?.workspaceId) switchTo(w.id) }}><span className="option-text">{w.name}</span>{w.id === me?.workspaceId && <Icon name="check" size={16} />}</button>)}</>}
    <div className="menu-line" />
    <button type="button" role="menuitem" onClick={() => { onPick(); signOut() }}><Icon name="signout" size={17} />Sign out</button>
  </>
}

function MeMenu() {
  const { me } = useAuth()
  const places = usePlaces()
  const [open, setOpen] = useState(false)
  const btn = useRef<HTMLButtonElement>(null)
  return <>
    <button ref={btn} className="me-btn" style={{ background: me?.avatarColor ?? 'var(--yellow)', border: 0, cursor: 'pointer' }}
      aria-haspopup="menu" aria-expanded={open} aria-label="Your menu" onClick={() => setOpen(o => !o)}>{firstName(me?.name).slice(0, 2) || 'You'}<PresenceDot id={me?.memberId} quiet size={13} /></button>
    {open && <Popover anchor={btn} onClose={() => setOpen(false)} width={270} align="end"><div role="menu" aria-label="Your menu" className="menu"><Person places={places} onPick={() => setOpen(false)} /></div></Popover>}
  </>
}

/** Create anything from any page. */
function useNewItems() {
  const { me } = useAuth()
  const create = useCreate()
  const { on: ai } = useAi()
  const loc = useLocation()
  const project = new URLSearchParams(loc.search).get('project') ?? undefined
  return [
    can(me, 'tasks.create') && { label: 'Task', icon: 'check', onClick: () => create.task({ projectId: project, ...(loc.pathname === '/my-work' ? { assigneeMemberId: me?.memberId } : {}) }) },
    can(me, 'projects.create') && { label: 'Project', icon: 'folder', onClick: create.project },
    { label: 'Log time', icon: 'clock', onClick: () => create.time() },
    { label: 'Time off', icon: 'leave', onClick: () => create.leave() },
    ai && can(me, 'tasks.create') && { label: 'Plan with AI', icon: 'spark', to: `/assistant?do=plan${project ? `&project=${project}` : ''}` },
    ai && can(me, 'tasks.create') && { label: 'Tasks from notes', icon: 'spark', to: `/assistant?do=notes${project ? `&project=${project}` : ''}` },
  ]
}

function TabBar({ chats }: { chats: number }) {
  const loc = useLocation(), pathname = loc.pathname, at = place(loc)
  const items = useNewItems()
  const places = usePlaces()
  const ahead = useAhead()
  const [more, setMore] = useState(false)
  const btn = useRef<HTMLButtonElement>(null)
  const tab = (to: string) => { const t = TABS.find(x => x.to === to)!; return (
    <Link key={to} to={to} {...ahead(to)} onClick={() => { if (pathname === to) window.scrollTo(0, 0) }} className={lit(at, t) ? 'on' : ''} aria-current={lit(at, t) ? 'page' : undefined}><Icon name={t.icon} size={20} />{t.label}
      {to === '/messages' && chats > 0 && <span className="count" aria-label={`${chats} unread`}>{chats > 99 ? '99+' : chats}</span>}</Link>) }
  const rest = useTabs().filter(t => !['/', '/tasks', '/messages'].includes(t.to))
  return (
    <nav className="tabbar" aria-label="Main">
      {tab('/')}{tab('/tasks')}
      <Menu button={<Icon name="plus" size={22} />} label="Create" className="tab-new" items={items} />
      {tab('/messages')}
      <button ref={btn} type="button" aria-haspopup="menu" aria-expanded={more} className={rest.some(t => lit(at, t)) || places.some(p => pathname.startsWith(p.to)) ? 'on' : ''} onClick={() => setMore(o => !o)}><Icon name="menu" size={20} />More</button>
      {more && <Popover anchor={btn} onClose={() => setMore(false)} width={300} align="end"><div role="menu" aria-label="More" className="menu">
        <div className="more-grid">{rest.map(t => <Link key={t.to} to={t.to} {...ahead(t.to)} role="menuitem" className={lit(at, t) ? 'on' : ''} onClick={() => setMore(false)}><Icon name={t.icon} size={20} />{t.label}</Link>)}</div>
        <Person places={places} onPick={() => setMore(false)} /></div></Popover>}
    </nav>
  )
}

// Loaded only on festival days, so it costs nothing the rest of the year.
const Landscape = lazy(() => import('./Landscape').then(m => ({ default: m.Landscape })))

/* ---------------- Scrolling ---------------- */
/** Views of the same thing: moving between them keeps your place. */
const sameThing = (a: string, b: string) => [/^\/settings\/./, /^\/(tasks|board|plan)$/].some(x => x.test(a) && x.test(b))
/** The chat list and an open chat share an address, but are two pages: a chat always fills the screen, so it never starts partway down. */
const placeOf = (l: { pathname: string; search: string }) => (l.pathname === '/messages' && new URLSearchParams(l.search).has('c') ? '/messages#chat' : l.pathname)
/** A new page starts at the top, Back returns to where you were, and a tab, filter or section never moves the page. */
function useSteadyScroll() {
  const loc = useLocation(), how = useNavigationType()
  const project = new URLSearchParams(loc.search).get('project')
  const path = placeOf(loc)
  const at = useRef({ key: loc.key, path, project, y: 0 })
  const seen = useRef(new Map<string, number>())
  useEffect(() => {
    history.scrollRestoration = 'manual'
    // The page never gets shorter than what is on screen. Otherwise a shorter list or a refresh would pull everything down.
    const on = () => {
      if (at.current.path === '/messages#chat') return // the keyboard may push it for a moment; it must be free to slide back
      const y = Math.max(0, Math.min(scrollY, document.documentElement.scrollHeight - innerHeight))
      at.current.y = y; document.body.style.minHeight = y ? `${y + innerHeight}px` : ''
    }
    addEventListener('scroll', on, { passive: true })
    return () => { removeEventListener('scroll', on); document.body.style.minHeight = '' }
  }, [])
  // A page left open overnight moves to the new day (and from morning to afternoon) by itself.
  const [, tick] = useState('')
  useEffect(() => {
    let was = todayIso() + greeting()
    const look = () => { const now = todayIso() + greeting(); if (now !== was) { was = now; tick(now); changed() } }
    const t = setInterval(look, 30000); document.addEventListener('visibilitychange', look)
    return () => { clearInterval(t); document.removeEventListener('visibilitychange', look) }
  }, [])
  useLayoutEffect(() => {
    const from = at.current
    if (from.key === loc.key) return
    seen.current.set(from.key, from.y).set(from.path, from.y)
    let y = 0
    if (path === '/messages#chat') y = 0
    else if (how === 'POP') y = seen.current.get(loc.key) ?? 0
    else if (from.project === project && (from.path === path || sameThing(from.path, path))) {
      const side = from.path !== path && document.querySelector('.set-page') // a new section starts at its top, beside the menu that stays put
      y = side ? Math.min(from.y, Math.max(0, side.getBoundingClientRect().top + scrollY - 20)) : from.y
    } else if ((loc.state as { back?: boolean } | null)?.back) y = seen.current.get(path) ?? 0
    at.current = { key: loc.key, path: path, project, y }
    document.body.style.minHeight = y ? `${y + innerHeight}px` : ''
    if (scrollY !== y) window.scrollTo(0, y)
  }, [loc, how, project, path])
}
// Presence, alerts, the call ring and receipts. Brings the live connection with it, so it loads after the page itself.
const LiveApp = lazy(() => import('./live-app'))

/** The line under the open page in the menu. One line that slides from place to place. */
function useSlidingLine(on: string | undefined, count: number) {
  const nav = useRef<HTMLElement>(null), line = useRef<HTMLElement>(null)
  useLayoutEffect(() => {
    const box = nav.current, el = line.current
    if (!box || !el) return
    const place = () => {
      const a = box.querySelector<HTMLElement>('a.on')
      el.style.opacity = a ? '1' : '0'
      if (!a || !a.offsetWidth) return
      const first = !el.style.width; if (first) el.style.transition = 'none' // appears in its place, and slides only from there
      el.style.width = `${a.offsetWidth}px`; el.style.transform = `translateX(${a.offsetLeft}px)`
      if (first) { void el.offsetWidth; el.style.transition = '' }
    }
    place()
    const watch = new ResizeObserver(place); watch.observe(box)
    return () => watch.disconnect()
  }, [on, count])
  return { nav, line }
}

/* ---------------- The frame around every page ---------------- */
interface Frame { slot: HTMLElement | null; setChatting: (v: boolean) => void; still: boolean; toggleStill: () => void }
const FrameCtx = createContext<Frame | null>(null)

/** Header, menu and phone bar. It stays in place while pages change inside it, so moving around never blinks or jumps. */
export function Layout() {
  const tabs = useTabs()
  const festival = useFestival()
  const [still, setStill] = useState(() => { try { return localStorage.getItem('pt:festival-still') === '1' } catch { return false } })
  const toggleStill = useCallback(() => setStill(v => { try { localStorage.setItem('pt:festival-still', v ? '0' : '1') } catch { /* private window: applies to this page only */ } return !v }), [])
  const unread = useUnread()
  const { status: ai, on: aiOn } = useAi()
  const { me } = useAuth()
  const loc = useLocation(), pathname = loc.pathname, at = place(loc)
  const [slot, setSlot] = useState<HTMLElement | null>(null)
  const [chatting, setChat] = useState(false)
  const setChatting = useCallback((v: boolean) => setChat(v), [])
  const frame = useMemo<Frame>(() => ({ slot, setChatting, still, toggleStill }), [slot, setChatting, still, toggleStill])
  useSteadyScroll()
  const ahead = useAhead()
  const { nav, line } = useSlidingLine(tabs.find(t => lit(at, t))?.to, tabs.length)
  return (
    <FrameCtx.Provider value={frame}>
      <a href="#main" className="skip">Skip to content</a>
      <header className={'hdr' + (festival ? ' festive' : '') + (chatting ? ' chatting' : '')}>
        {festival && <Suspense fallback={null}><Landscape festival={festival.key} paused={still} /></Suspense>}
        {!festival && <DailyArt />}
        <div className="hdr-in">
          <div className="hdr-row">
            <Link to="/" className="brand" aria-label="Project Tracker home"><Logo /><span className="brand-name">Project Tracker</span></Link>
            <nav ref={nav} className="nav" aria-label="Main">{tabs.map(t => <NavLink key={t.to} to={t.to} end={t.end} {...ahead(t.to)} aria-current={lit(at, t) ? 'page' : undefined} className={lit(at, t) ? 'on' : ''}>
              {t.label}{t.to === '/messages' && unread.chats > 0 && <span className="count" aria-label={`${unread.chats} unread`}>{unread.chats > 99 ? '99+' : unread.chats}</span>}</NavLink>)}<i ref={line} className="nav-line" aria-hidden="true" /></nav>
            <div className="hdr-right">
              <Search />
              {ai?.available && (aiOn || can(me, 'workspace.settings')) && <Link to="/assistant" className={'icon-btn ai-btn hide-phone' + (pathname.startsWith('/assistant') ? ' on' : '')} aria-label="AI agents" title="AI agents"><Icon name="spark" /></Link>}
              <Bell unread={unread.notes} />
              <Menu button={<><Icon name="plus" size={16} /><span>New</span></>} label="Create" className="new-btn" items={useNewItems()} />
              <MeMenu />
            </div>
          </div>
          <div className="hero-slot" ref={setSlot} />
        </div>
      </header>
      {pathname === '/' && <><Announcement /><SecondStepNotice /></>}
      <Suspense fallback={<main id="main" className="main"><Loading rows={2} /></main>}><Boundary at={pathname}><Outlet /></Boundary></Suspense>
      <TabBar chats={unread.chats} />
      <Suspense fallback={null}><LiveApp notes={unread.notes} chats={unread.chats} /></Suspense>
    </FrameCtx.Provider>
  )
}

export interface Fact { label: string; /** Undefined while loading. */ value?: number; on: boolean; onClick: () => void; /** Coral when it isn't zero. */ alarm?: boolean }
/** Counts up once, when the number first arrives. Later changes just show. */
function CountUp({ to }: { to?: number }) {
  const [n, setN] = useState<number | undefined>(), done = useRef(false)
  useEffect(() => {
    if (to === undefined) return
    if (done.current || to < 2 || matchMedia('(prefers-reduced-motion: reduce)').matches) { done.current = true; setN(to); return }
    let frame = 0; const from = performance.now()
    const step = (now: number) => { const p = Math.min(1, Math.max(0, now - from) / 650); setN(Math.round(to * (1 - (1 - p) ** 3))); if (p < 1) frame = requestAnimationFrame(step); else done.current = true }
    frame = requestAnimationFrame(step)
    return () => cancelAnimationFrame(frame)
  }, [to])
  return <>{n ?? '\u00a0'}</>
}

/** The date belongs to pages about days. Anywhere else the title is enough. */
const DATED = /^\/($|my-work|calendar)/
/** A page's title area and content: the title, one quiet line under it, and the page's own actions on the right.
    `back` shows where the page belongs and leads there; use it on every page that isn't in the main menu. */
export function Page({ eyebrow, back, title, subtitle, actions, facts, children, chatting }: {
  /** Big numbers on the right that say how things stand. Pressing one shows only those. */ facts?: Fact[]
  eyebrow?: ReactNode; back?: { to: string; label: string }; title?: ReactNode; subtitle?: ReactNode; actions?: ReactNode; children: ReactNode; /** Older pages pass it; every page has the same header now. */ compact?: boolean; chatting?: boolean
}) {
  const frame = useContext(FrameCtx)
  const lookName = useLookName(), festival = useFestival(), { pathname } = useLocation()
  useEffect(() => { if (typeof title === 'string') document.title = `${title} · Project Tracker` }, [title])
  const setChatting = frame?.setChatting
  useLayoutEffect(() => { setChatting?.(!!chatting); return () => setChatting?.(false) }, [chatting, setChatting])
  // Long names get smaller letters, so the header stays as tall as it is.
  const size = typeof title !== 'string' || title.length <= 24 ? '' : title.length <= 48 ? 'mid' : 'long'
  const first = back ? <Link to={back.to} state={{ back: true }} className="eyebrow back"><Icon name="back" size={14} />{back.label}</Link>
    : festival && frame ? <span className="eyebrow greeting">{festival.greeting}</span>
      : eyebrow && DATED.test(pathname) ? <span className="eyebrow" title={lookName}><Icon name="calendar" size={14} />{eyebrow}</span> : null
  // Whatever moves by itself for long can be stopped.
  const pause = festival && frame && !back &&
      <button type="button" className="still" onClick={frame.toggleStill} aria-label={frame.still ? 'Play festival animation' : 'Pause festival animation'} title={frame.still ? 'Play animation' : 'Pause animation'}>
        <svg width="10" height="10" viewBox="0 0 10 10" fill="currentColor" aria-hidden="true">{frame.still ? <path d="M2 0.5 9 5 2 9.5Z" /> : <path d="M1.5 0.5h2.4v9H1.5zM6.1 0.5h2.4v9H6.1z" />}</svg></button>
  const hero = (
    <div className="hero">
      <div className="hero-text">
        {title ? <h1 className={size} title={size && typeof title === 'string' ? title : undefined}><span>{title}</span></h1> : <span className="hero-wait" aria-hidden="true" />}
        <div className="hero-line">{first}{subtitle && <p>{subtitle}</p>}{pause}</div>
      </div>
      {facts && <div className="hero-actions nums" role="group" aria-label="Show only">{facts.map(f => <button key={f.label} type="button" aria-pressed={f.on} aria-label={`${f.value ?? 0} ${f.label}`} className={(f.on ? 'on' : '') + (f.alarm && f.value ? ' alarm' : '')} onClick={f.onClick}><b><CountUp to={f.value} /></b><span>{f.label}</span></button>)}</div>}
      {actions && <div className="hero-actions">{actions}</div>}
    </div>
  )
  // Outside the frame (a public page opened by someone signed in, a paused workspace) the page brings its own plain header.
  if (!frame) return <><header className="hdr"><DailyArt /><div className="hdr-in"><div className="hdr-row"><Link to="/" className="brand" aria-label="Project Tracker home"><Logo /><span className="brand-name">Project Tracker</span></Link></div>{hero}</div></header><main id="main" className="main">{children}</main></>
  return <>{frame.slot && createPortal(hero, frame.slot)}<main id="main" className="main">{children}</main></>
}
