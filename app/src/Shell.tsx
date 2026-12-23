import { createContext, lazy, Suspense, useCallback, useContext, useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { Link, NavLink, Outlet, useLocation, useNavigate } from 'react-router-dom'
import { get } from './api'
import { useAi } from './ai'
import { Menu, Popover } from './controls'
import { can, firstName, isGuest, useAuth, useData, useFestival } from './lib'
import { useCreate } from './popups'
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
/** The menu for this person: no Report where the role doesn't include it. */
const useTabs = () => { const { me } = useAuth(); return TABS.filter(t => t.to !== '/report' || can(me, 'report.see')) }
/** Inside one project (its list or board) the menu shows Projects, where its back link leads. */
const place = (l: { pathname: string; search: string }) => (/^\/(tasks|board)$/.test(l.pathname) && new URLSearchParams(l.search).get('project') ? '/projects' : l.pathname)
const lit = (path: string, t: (typeof TABS)[number]) => (t.end ? path === t.to : path === t.to || path.startsWith(t.to + '/')) || !!t.also?.some(x => path.startsWith(x))

interface SearchResults {
  tasks: { id: string; key: string; title: string; status: string; color: string }[]
  projects: { id: string; name: string; key: string; color: string }[]
  people: { id: string; name: string; title: string; avatarColor: string }[]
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

  const links = res ? [
    ...res.tasks.map(t => ({ to: `/tasks/${t.id}`, node: <><span style={{ width: 10, height: 10, borderRadius: 3, background: t.color }} /><span className="small muted">{t.key}</span>{t.title}</> })),
    ...res.projects.map(p => ({ to: `/tasks?project=${p.id}`, node: <><span style={{ width: 10, height: 10, borderRadius: 3, background: p.color }} />{p.name}</> })),
    ...res.people.map(p => ({ to: `/tasks?assignee=${p.id}`, node: <><Avatar name={p.name} color={p.avatarColor} size={24} />{p.name}<span className="small muted">{p.title}</span></> })),
  ] : []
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
          {res.tasks.length > 0 && <h4>Tasks</h4>}
          {links.map((l, i) => (
            <div key={l.to + i}>
              {i === res.tasks.length && res.projects.length > 0 && <h4>Projects</h4>}
              {i === res.tasks.length + res.projects.length && res.people.length > 0 && <h4>People</h4>}
              <a href={l.to} className={i === active ? 'active' : ''} onClick={e => { e.preventDefault(); go(l.to) }} role="option" aria-selected={i === active}>{l.node}</a>
            </div>
          ))}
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
      get<{ unread: number }[]>('/conversations').then(c => c.reduce((a, x) => a + x.unread, 0)).catch(() => 0),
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

/** Places that aren't in the main menu, in one order everywhere (your menu, and "More" on phones). */
function usePlaces() {
  const { me } = useAuth()
  const { on } = useAi()
  return [
    ...(on ? [{ to: '/assistant', label: 'Assistant', icon: 'spark' }] : []),
    { to: '/leave', label: 'Leave & time off', icon: 'leave' }, { to: '/holidays', label: 'Holidays & festivals', icon: 'sun' },
    ...(isGuest(me) ? [] : [{ to: '/org', label: 'Org chart', icon: 'org' }]), { to: '/notifications', label: 'Notifications', icon: 'bell' },
    { to: '/settings', label: 'Settings', icon: 'settings' }, { to: '/help', label: 'Help & support', icon: 'help' },
    ...(me?.isPlatformAdmin ? [{ to: '/admin', label: 'Owner admin panel', icon: 'shield' }] : []),
  ]
}

function Person({ onPick, places }: { onPick: () => void; places: { to: string; label: string; icon: string }[] }) {
  const { me, workspaces, signOut, switchTo } = useAuth()
  return <>
    <Link to="/settings/profile" role="menuitem" className="me-card" onClick={onPick}><Avatar name={me?.name} color={me?.avatarColor} size={40} />
      <span className="option-text"><b>{me?.name}</b><small>{me?.email}</small></span></Link>
    <div className="menu-line" />
    {places.map(p => <Link key={p.to} to={p.to} role="menuitem" onClick={onPick}><Icon name={p.icon} size={17} />{p.label}</Link>)}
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
      aria-haspopup="menu" aria-expanded={open} aria-label="Your menu" onClick={() => setOpen(o => !o)}>{firstName(me?.name).slice(0, 2) || 'You'}</button>
    {open && <Popover anchor={btn} onClose={() => setOpen(false)} width={270} align="end"><div role="menu" aria-label="Your menu" className="menu"><Person places={places} onPick={() => setOpen(false)} /></div></Popover>}
  </>
}

/** Create anything from any page. */
function useNewItems() {
  const { me } = useAuth()
  const create = useCreate()
  const loc = useLocation()
  const project = new URLSearchParams(loc.search).get('project') ?? undefined
  return [
    can(me, 'tasks.create') && { label: 'Task', icon: 'check', onClick: () => create.task({ projectId: project }) },
    can(me, 'projects.create') && { label: 'Project', icon: 'folder', onClick: create.project },
    { label: 'Log time', icon: 'clock', onClick: () => create.time() },
    { label: 'Time off', icon: 'leave', onClick: () => create.leave() },
  ]
}

function TabBar({ chats }: { chats: number }) {
  const loc = useLocation(), pathname = loc.pathname, at = place(loc)
  const items = useNewItems()
  const places = usePlaces()
  const [more, setMore] = useState(false)
  const btn = useRef<HTMLButtonElement>(null)
  const tab = (to: string) => { const t = TABS.find(x => x.to === to)!; return (
    <Link key={to} to={to} className={lit(at, t) ? 'on' : ''} aria-current={lit(at, t) ? 'page' : undefined}><Icon name={t.icon} size={20} />{t.label}
      {to === '/messages' && chats > 0 && <span className="count" aria-label={`${chats} unread`}>{chats > 99 ? '99+' : chats}</span>}</Link>) }
  const rest = useTabs().filter(t => !['/', '/tasks', '/messages'].includes(t.to))
  return (
    <nav className="tabbar" aria-label="Main">
      {tab('/')}{tab('/tasks')}
      <Menu button={<Icon name="plus" size={22} />} label="Create" className="tab-new" items={items} />
      {tab('/messages')}
      <button ref={btn} type="button" aria-haspopup="menu" aria-expanded={more} className={rest.some(t => lit(at, t)) || places.some(p => pathname.startsWith(p.to)) ? 'on' : ''} onClick={() => setMore(o => !o)}><Icon name="menu" size={20} />More</button>
      {more && <Popover anchor={btn} onClose={() => setMore(false)} width={300} align="end"><div role="menu" aria-label="More" className="menu">
        <div className="more-grid">{rest.map(t => <Link key={t.to} to={t.to} role="menuitem" className={lit(at, t) ? 'on' : ''} onClick={() => setMore(false)}><Icon name={t.icon} size={20} />{t.label}</Link>)}</div>
        <Person places={places} onPick={() => setMore(false)} /></div></Popover>}
    </nav>
  )
}

// Loaded only on festival days, so it costs nothing the rest of the year.
const FestivalScene = lazy(() => import('./FestivalArt').then(m => ({ default: m.FestivalScene })))

/* ---------------- The frame around every page ---------------- */
interface Frame { slot: HTMLElement | null; setChatting: (v: boolean) => void }
const FrameCtx = createContext<Frame | null>(null)

/** Header, menu and phone bar. It stays in place while pages change inside it, so moving around never blinks or jumps. */
export function Layout() {
  const tabs = useTabs()
  const festival = useFestival()
  const [still, setStill] = useState(() => { try { return localStorage.getItem('pt:festival-still') === '1' } catch { return false } })
  const toggleStill = () => setStill(v => { try { localStorage.setItem('pt:festival-still', v ? '0' : '1') } catch { /* private window: applies to this page only */ } return !v })
  const unread = useUnread()
  const { on: assistant } = useAi()
  const loc = useLocation(), pathname = loc.pathname, at = place(loc)
  const [slot, setSlot] = useState<HTMLElement | null>(null)
  const [chatting, setChat] = useState(false)
  const setChatting = useCallback((v: boolean) => setChat(v), [])
  const frame = useMemo<Frame>(() => ({ slot, setChatting }), [slot, setChatting])
  useLayoutEffect(() => { window.scrollTo(0, 0) }, [pathname])
  return (
    <FrameCtx.Provider value={frame}>
      <a href="#main" className="skip">Skip to content</a>
      <header className={'hdr' + (festival ? ' festive' : '') + (chatting ? ' chatting' : '')}>
        {festival && <>
          <div className="festival-pattern" style={{ backgroundImage: `radial-gradient(${festival.pattern} 2px, transparent 2.5px)`, backgroundSize: '26px 26px' }} />
          <div className="garland" aria-hidden="true">{Array.from({ length: 24 }, (_, i) => <span key={i} style={{ background: festival.garland[i % festival.garland.length] }} />)}</div>
          <Suspense fallback={null}><FestivalScene festivalKey={festival.key} paused={still} /></Suspense>
        </>}
        <div className="hdr-in">
          <div className="hdr-row">
            <Link to="/" className="brand" aria-label="Project Tracker home"><Logo /><span className="brand-name">Project Tracker</span></Link>
            <nav className="nav" aria-label="Main">{tabs.map(t => <NavLink key={t.to} to={t.to} end={t.end} aria-current={lit(at, t) ? 'page' : undefined} className={lit(at, t) ? 'on' : ''}>
              {t.label}{t.to === '/messages' && unread.chats > 0 && <span className="count" aria-label={`${unread.chats} unread`}>{unread.chats > 99 ? '99+' : unread.chats}</span>}</NavLink>)}</nav>
            <div className="hdr-right">
              <Search />
              <Menu button={<><Icon name="plus" size={16} /><span>New</span></>} label="Create" className="new-btn" items={useNewItems()} />
              {assistant && <Link to="/assistant" className={'icon-btn hide-phone' + (pathname.startsWith('/assistant') ? ' on' : '')} aria-label="Assistant" title="Assistant"><Icon name="spark" /></Link>}
              <Link to="/notifications" className={'icon-btn' + (pathname === '/notifications' ? ' on' : '')} title="Notifications" aria-label={unread.notes ? `Notifications, ${unread.notes} new` : 'Notifications'}><Icon name="bell" />{unread.notes > 0 && <span className="dot" />}</Link>
              <MeMenu />
            </div>
          </div>
          {festival && <span className="eyebrow greeting">{festival.greeting}
            <button type="button" onClick={toggleStill} aria-label={still ? 'Play festival animation' : 'Pause festival animation'} title={still ? 'Play animation' : 'Pause animation'}>
              <svg width="10" height="10" viewBox="0 0 10 10" fill="currentColor" aria-hidden="true">{still ? <path d="M2 0.5 9 5 2 9.5Z" /> : <path d="M1.5 0.5h2.4v9H1.5zM6.1 0.5h2.4v9H6.1z" />}</svg></button></span>}
          <div className="hero-slot" ref={setSlot} />
        </div>
      </header>
      {pathname === '/' && <Announcement />}
      <Suspense fallback={<main id="main" className="main"><Loading rows={2} /></main>}><Outlet /></Suspense>
      <TabBar chats={unread.chats} />
    </FrameCtx.Provider>
  )
}

/** A page's title area and content. `back` shows where the page belongs and leads there; use it on every page that isn't in the main menu. */
export function Page({ eyebrow, back, title, subtitle, actions, children, chatting }: {
  eyebrow?: ReactNode; back?: { to: string; label: string }; title?: ReactNode; subtitle?: ReactNode; actions?: ReactNode; children: ReactNode; /** Older pages pass it; every page has the same header now. */ compact?: boolean; chatting?: boolean
}) {
  const frame = useContext(FrameCtx)
  useEffect(() => { if (typeof title === 'string') document.title = `${title} · Project Tracker` }, [title])
  const setChatting = frame?.setChatting
  useLayoutEffect(() => { setChatting?.(!!chatting); return () => setChatting?.(false) }, [chatting, setChatting])
  const hero = (
    <div className="hero">
      <div className="hero-text">
        {back ? <Link to={back.to} className="eyebrow back"><Icon name="back" size={14} />{back.label}</Link> : eyebrow && <span className="eyebrow"><span className="dot" />{eyebrow}</span>}
        {title ? <h1>{title}</h1> : <span className="hero-wait" aria-hidden="true" />}
        {subtitle && <p>{subtitle}</p>}
      </div>
      {actions && <div className="hero-actions">{actions}</div>}
    </div>
  )
  // Outside the frame (a public page opened by someone signed in, a paused workspace) the page brings its own plain header.
  if (!frame) return <><header className="hdr"><div className="hdr-in"><div className="hdr-row"><Link to="/" className="brand" aria-label="Project Tracker home"><Logo /><span className="brand-name">Project Tracker</span></Link></div>{hero}</div></header><main id="main" className="main">{children}</main></>
  return <>{frame.slot && createPortal(hero, frame.slot)}<main id="main" className="main">{children}</main></>
}
