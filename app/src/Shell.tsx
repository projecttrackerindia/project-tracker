import { useEffect, useRef, useState, type ReactNode, Suspense, lazy } from 'react'
import { Link, NavLink, useNavigate } from 'react-router-dom'
import { get } from './api'
import { useAi } from './ai'
import { firstName, useAuth, useData, useFestival } from './lib'
import { Avatar, Icon, Logo } from './ui'

const TABS = [
  { to: '/', label: 'Home', icon: 'home', end: true },
  { to: '/my-work', label: 'My work', icon: 'user' },
  { to: '/tasks', label: 'Tasks', icon: 'list' },
  { to: '/time', label: 'Time', icon: 'clock' },
  { to: '/messages', label: 'Messages', icon: 'chat' },
  { to: '/report', label: 'Report', icon: 'chart' },
]
/** Joins the menu on wide screens once it is turned on. Phones reach it from Home and the person's own menu. */
const ASSISTANT = { to: '/assistant', label: 'Assistant', icon: 'chat', end: false }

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
        <input value={q} placeholder="Search tasks, people" aria-label="Search tasks, projects and people"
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

function MeMenu() {
  const { me, workspaces, signOut, switchTo } = useAuth()
  const { status } = useAi()
  const [open, setOpen] = useState(false)
  const ref = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const close = (e: MouseEvent) => { if (!ref.current?.contains(e.target as Node)) setOpen(false) }
    document.addEventListener('mousedown', close)
    return () => document.removeEventListener('mousedown', close)
  }, [])
  return (
    <div ref={ref} style={{ position: 'relative' }}>
      <button className="me-btn" style={{ background: me?.avatarColor ?? 'var(--yellow)', border: 0, cursor: 'pointer' }}
        aria-haspopup="menu" aria-expanded={open} aria-label="Your menu" onClick={() => setOpen(o => !o)}>
        {firstName(me?.name).slice(0, 2) || 'You'}
      </button>
      {open && (
        <div className="search-results" role="menu" style={{ width: 260, left: 'auto' }}>
          <div style={{ padding: '8px 10px 10px' }}><div style={{ fontWeight: 700 }}>{me?.name}</div><div className="small muted">{me?.email}</div></div>
          {[...(status?.available ? [['/assistant', 'Assistant']] : []), ['/settings/profile', 'Your profile'], ['/leave', 'Leave & time off'], ['/org', 'Org chart'], ['/holidays', 'Holidays & festivals'], ['/notifications', 'Notifications'], ['/settings', 'Settings'], ['/settings/privacy', 'Privacy & your data'], ['/help', 'Help & support'], ...(me?.isPlatformAdmin ? [['/admin', 'Owner admin panel']] : [])].map(([to, label]) => (
            <Link key={to} to={to} role="menuitem" onClick={() => setOpen(false)}>{label}</Link>
          ))}
          {workspaces.length > 1 && <h4>Switch workspace</h4>}
          {workspaces.length > 1 && workspaces.map(w => (
            <a key={w.id} href="#" role="menuitem" onClick={e => { e.preventDefault(); if (w.id !== me?.workspaceId) switchTo(w.id) }}>
              {w.name}{w.id === me?.workspaceId && <span className="small muted">· current</span>}
            </a>
          ))}
          <a href="#" role="menuitem" onClick={e => { e.preventDefault(); signOut() }}>Sign out</a>
        </div>
      )}
    </div>
  )
}

// Loaded only on festival days, so it costs nothing the rest of the year.
const FestivalScene = lazy(() => import('./FestivalArt').then(m => ({ default: m.FestivalScene })))

export function Page({ eyebrow, title, subtitle, actions, children, compact, chatting }: {
  eyebrow?: ReactNode; title?: ReactNode; subtitle?: ReactNode; actions?: ReactNode; children: ReactNode; compact?: boolean; chatting?: boolean
}) {
  const festival = useFestival()
  const [still, setStill] = useState(() => { try { return localStorage.getItem('pt:festival-still') === '1' } catch { return false } })
  const toggleStill = () => setStill(v => { try { localStorage.setItem('pt:festival-still', v ? '0' : '1') } catch { /* private window: applies to this page only */ } return !v })
  const unread = useUnread()
  const { on: assistant } = useAi()
  useEffect(() => { if (typeof title === 'string') document.title = `${title} · Project Tracker` }, [title])
  return (
    <>
      <a href="#main" className="sr-only">Skip to content</a>
      <header className={'hdr' + (compact ? ' compact' : '') + (festival ? ' festive' : '') + (chatting ? ' chatting' : '')}>
        {festival && <>
          <div className="festival-pattern" style={{ backgroundImage: `radial-gradient(${festival.pattern} 2px, transparent 2.5px)`, backgroundSize: '26px 26px' }} />
          <div className="garland" aria-hidden="true">{Array.from({ length: 24 }, (_, i) => <span key={i} style={{ background: festival.garland[i % festival.garland.length] }} />)}</div>
          <Suspense fallback={null}><FestivalScene festivalKey={festival.key} paused={still} /></Suspense>
        </>}
        <div className="hdr-row">
          <Link to="/" className="brand" aria-label="Project Tracker home"><Logo /><span className="brand-name">Project Tracker</span></Link>
          <nav className="nav" aria-label="Main">{[...TABS, ...(assistant ? [ASSISTANT] : [])].map(t => <NavLink key={t.to} to={t.to} end={t.end} className={({ isActive }) => (isActive ? 'on' : '')}>
            {t.label}{t.to === '/messages' && unread.chats > 0 && <span className="count" aria-label={`${unread.chats} unread`}>{unread.chats > 99 ? '99+' : unread.chats}</span>}</NavLink>)}</nav>
          <div className="hdr-right">
            <Search />
            <Link to="/notifications" className="icon-btn" aria-label={unread.notes ? `Notifications, ${unread.notes} new` : 'Notifications'}><Icon name="bell" />{unread.notes > 0 && <span className="dot" />}</Link>
            <MeMenu />
          </div>
        </div>
        {(title || eyebrow) && (
          <div className="hero">
            <div className="hero-text">
              {festival && <span className="eyebrow greeting" style={{ fontWeight: 600 }}>{festival.greeting}
                <button type="button" onClick={toggleStill} aria-label={still ? 'Play festival animation' : 'Pause festival animation'} title={still ? 'Play animation' : 'Pause animation'}>
                  <svg width="10" height="10" viewBox="0 0 10 10" fill="currentColor" aria-hidden="true">{still ? <path d="M2 0.5 9 5 2 9.5Z" /> : <path d="M1.5 0.5h2.4v9H1.5zM6.1 0.5h2.4v9H6.1z" />}</svg></button></span>}
              {eyebrow && <span className="eyebrow"><span className="dot" />{eyebrow}</span>}
              {title && <h1>{title}</h1>}
              {subtitle && <p>{subtitle}</p>}
            </div>
            {actions && <div className="hero-actions">{actions}</div>}
          </div>
        )}
      </header>
      {!compact && !chatting && <Announcement />}
      <main id="main" className="main">{children}</main>
      <nav className="tabbar" aria-label="Main">
        {TABS.filter(t => t.to !== '/report').map(t => (
          <NavLink key={t.to} to={t.to} end={t.end} className={({ isActive }) => (isActive ? 'on' : '')} style={{ position: 'relative' }}><Icon name={t.icon} size={20} />{t.label}
            {t.to === '/messages' && unread.chats > 0 && <span className="count" style={{ position: 'absolute', top: 0, right: 4 }} aria-label={`${unread.chats} unread`}>{unread.chats > 99 ? '99+' : unread.chats}</span>}</NavLink>
        ))}
      </nav>
    </>
  )
}
