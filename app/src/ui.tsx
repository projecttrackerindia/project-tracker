import { useEffect, useId, useLayoutEffect, useRef, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { Link } from 'react-router-dom'
import { initials } from './lib'
import type { ApiError } from './api'

const PATHS: Record<string, ReactNode> = {
  alert: <><circle cx="12" cy="12" r="9" /><path d="M12 7v6M12 16.5v.5" /></>,
  calendar: <><rect x="3.5" y="5" width="17" height="15" rx="3" /><path d="M3.5 10h17M8 3v4M16 3v4" /></>,
  clock: <><circle cx="12" cy="12" r="8.5" /><path d="M12 7.5V12l3 2" /></>,
  check: <path d="m5 12.5 4.5 4.5L19 7.5" />,
  bell: <><path d="M6 16V11a6 6 0 0 1 12 0v5l1.5 2h-15z" /><path d="M10 20.5a2 2 0 0 0 4 0" /></>,
  search: <><circle cx="11" cy="11" r="7" /><path d="m20 20-3.5-3.5" /></>,
  plus: <path d="M12 5v14M5 12h14" />,
  home: <><path d="M4 11 12 4l8 7" /><path d="M6 10v9h12v-9" /></>,
  list: <path d="M5 7h14M5 12h14M5 17h9" />,
  board: <><rect x="3.5" y="4" width="5" height="16" rx="1.5" /><rect x="9.5" y="4" width="5" height="11" rx="1.5" /><rect x="15.5" y="4" width="5" height="7" rx="1.5" /></>,
  chat: <path d="M5 5h14a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2h-8l-5 4v-4H5a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2z" />,
  chart: <path d="M5 19V10M12 19V5M19 19v-7" />,
  user: <><circle cx="12" cy="8" r="4" /><path d="M4 20c1.5-4 4.5-6 8-6s6.5 2 8 6" /></>,
  play: <path d="M8 5.5v13l10.5-6.5z" />,
  stop: <rect x="6.5" y="6.5" width="11" height="11" rx="2" />,
  x: <path d="M6 6l12 12M18 6 6 18" />,
  arrow: <path d="M5 12h14m-5-5 5 5-5 5" />,
  back: <path d="M19 12H5m5-5-5 5 5 5" />,
  send: <path d="M4 12 20 4l-6 16-3-7z" />,
  lock: <><rect x="5" y="10.5" width="14" height="10" rx="2.5" /><path d="M8 10.5V8a4 4 0 0 1 8 0v2.5" /></>,
  sun: <><circle cx="12" cy="12" r="4" /><path d="M12 2v2M12 20v2M2 12h2M20 12h2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4" /></>,
  download: <path d="M12 4v11m-5-5 5 5 5-5M5 20h14" />,
  upload: <path d="M12 20V9m-5 5 5-5 5 5M5 4h14" />,
  thread: <path d="M4 6h12M4 11h8M14 15l4 4m0 0 0-5m0 5h-5" />,
  shield: <path d="M12 3 5 6v5c0 4.5 3 8.5 7 10 4-1.5 7-5.5 7-10V6z" />,
  down: <path d="m6 9 6 6 6-6" />,
  left: <path d="m14.5 6-6 6 6 6" />,
  right: <path d="m9.5 6 6 6-6 6" />,
  minus: <path d="M5 12h14" />,
  more: <path d="M5 12h.01M12 12h.01M19 12h.01" strokeWidth="3" />,
  menu: <path d="M4 7h16M4 12h16M4 17h16" />,
  folder: <path d="M3.5 7.5a2 2 0 0 1 2-2h4l2 2.5h7a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2h-13a2 2 0 0 1-2-2z" />,
  settings: <><path d="M4 7h9M18 7h2M4 17h2M11 17h9" /><circle cx="15.5" cy="7" r="2.5" /><circle cx="8.5" cy="17" r="2.5" /></>,
  help: <><circle cx="12" cy="12" r="9" /><path d="M9.5 9.5a2.5 2.5 0 1 1 3.4 2.3c-.6.3-.9.7-.9 1.4M12 16.5v.3" /></>,
  spark: <path d="M12 3.5 14 10l6.5 2-6.5 2-2 6.5-2-6.5L3.5 12 10 10z" />,
  edit: <path d="M5 19h3.5L19 8.5 15.5 5 5 15.5zM13 7.5l3.5 3.5" />,
  archive: <><rect x="3.5" y="4.5" width="17" height="4.5" rx="1.5" /><path d="M5.5 9v9a2 2 0 0 0 2 2h9a2 2 0 0 0 2-2V9M10 13h4" /></>,
  org: <><rect x="9" y="3.5" width="6" height="5" rx="1.5" /><rect x="3.5" y="15.5" width="6" height="5" rx="1.5" /><rect x="14.5" y="15.5" width="6" height="5" rx="1.5" /><path d="M12 8.5V12M6.5 15.5V12h11v3.5" /></>,
  repeat: <><path d="M4.5 11.5V10a4 4 0 0 1 4-4h10m-3-3 3 3-3 3" /><path d="M19.5 12.5V14a4 4 0 0 1-4 4h-10m3 3-3-3 3-3" /></>,
  copy: <><rect x="8.5" y="8.5" width="11.5" height="11.5" rx="2.5" /><path d="M15.5 5.5a2 2 0 0 0-2-2h-8a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2" /></>,
  tag: <><path d="M4 5.5A1.5 1.5 0 0 1 5.5 4H12l8 8-7.5 7.5L4 11.5z" /><path d="M8.5 8.5h.01" strokeWidth="3" /></>,
  under: <path d="M6 5v7a3 3 0 0 0 3 3h9m-4-4 4 4-4 4" />,
  leave: <><path d="M4 18h16M12 18V7" /><path d="M4.5 11a7.5 7.5 0 0 1 15 0z" /></>,
  signout: <path d="M14 5H7a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h7M11 12h9m-3.5-3.5L20 12l-3.5 3.5" />,
  clip: <path d="m19.5 11-7.6 7.600a5 5 0 0 1-7-7.100l7.800-7.700a3.300 3.300 0 0 1 4.700 4.700l-7.800 7.700a1.700 1.700 0 0 1-2.400-2.400l7-6.900" />,
  pause: <path d="M9 6v12M15 6v12" strokeWidth="3" />,
  camera: <><path d="M4 8.500a2 2 0 0 1 2-2h2l1.500-2h5l1.500 2h2a2 2 0 0 1 2 2v8.500a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z" /><circle cx="12" cy="12.500" r="3.500" /></>,
  again: <path d="M19.500 12a7.500 7.500 0 1 1-2.200-5.300L20 9.300M20 4.500v4.800h-4.800" />,
  pin: <path d="M9 4h6l-1 6 3.500 3.500v1.500h-11v-1.500L10 10zM12 15v5.500" />,
  reply: <path d="M9.500 6 4 11.500 9.500 17M4.500 11.500H14a6 6 0 0 1 6 6v1" />,
  forward: <path d="M14.500 6 20 11.500 14.500 17M19.500 11.500H10a6 6 0 0 0-6 6v1" />,
  mute: <path d="M6 16.500V11a6 6 0 0 1 9-5.200M18 10v6.500H9M10 19.500a2.200 2.200 0 0 0 4 0M4 4l16 16" />,
  trash: <path d="M5 7h14M10 11v6M14 11v6M7 7l1 13h8l1-13M9 7V4h6v3" />,
}
export function Icon({ name, size = 18, stroke = 2 }: { name: keyof typeof PATHS | string; size?: number; stroke?: number }) {
  return <svg width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={stroke}
    strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">{PATHS[name]}</svg>
}

export function Avatar({ name, color, size = 32 }: { name?: string; color?: string; size?: number }) {
  return <span className="avatar" title={name} style={{ width: size, height: size, background: color ?? '#CDBEFF', fontSize: Math.round(size * 0.38) }}>{initials(name)}</span>
}

export function Pill({ tone = 'sand', children }: { tone?: string; children: ReactNode }) {
  return <span className={`pill ${tone}`}>{children}</span>
}

export function Tile({ tone, to, icon, badge, wide, children }: { tone: string; to: string; icon: string; badge?: ReactNode; wide?: boolean; children: ReactNode }) {
  return (
    <Link to={to} className={`tile ${tone}${wide ? ' wide' : ''}`}>
      <div className="tile-top"><span className="tile-icon"><Icon name={icon} /></span>{badge && <span className="pill dark">{badge}</span>}</div>
      {children}
    </Link>
  )
}

export function Bar({ value, grey, label = 'Progress' }: { value: number; grey?: boolean; label?: string }) {
  const pct = Math.max(0, Math.min(100, value))
  return <div className={'bar' + (grey ? ' grey' : '')} role="progressbar" aria-label={label} aria-valuenow={Math.round(pct)} aria-valuemin={0} aria-valuemax={100}><span style={{ width: `${pct}%` }} /></div>
}

export function Field({ label, hint, error, children }: { label: string; hint?: string; error?: string; children: (id: string) => ReactNode }) {
  const id = useId()
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      {children(id)}
      {error ? <span className="err" role="alert">{error}</span> : hint && <span className="hint">{hint}</span>}
    </div>
  )
}

export function Toggle({ checked, onChange, label }: { checked: boolean; onChange: (v: boolean) => void; label: string }) {
  return <button type="button" role="switch" aria-checked={checked} aria-label={label} className="toggle" onClick={() => onChange(!checked)} />
}

export function SwitchRow({ title, desc, checked, onChange }: { title: string; desc?: string; checked: boolean; onChange: (v: boolean) => void }) {
  return (
    <div className="switch">
      <div><div style={{ fontWeight: 600 }}>{title}</div>{desc && <div className="small muted">{desc}</div>}</div>
      <Toggle checked={checked} onChange={onChange} label={title} />
    </div>
  )
}

/** Every popup. `guard` keeps a click outside from throwing away what was typed. `size`: small for questions, wide for tables. On phones it fills the bottom of the screen. */
export function Modal({ title, onClose, children, footer, size = 'normal', guard }: { title: string; onClose: () => void; children: ReactNode; footer?: ReactNode; size?: 'small' | 'normal' | 'wide'; guard?: boolean }) {
  const ref = useRef<HTMLDivElement>(null)
  const close = useRef(onClose)
  const titleId = useId()
  useLayoutEffect(() => { close.current = onClose })
  // Once, when the dialog opens. Running it again on a redraw would pull the cursor out of the field being typed in.
  useEffect(() => {
    const prev = document.activeElement as HTMLElement | null
    const box = ref.current!
    const first = box.querySelector<HTMLElement>('[autofocus]') ?? box.querySelector<HTMLElement>('.modal-body input:not([type=file]), .modal-body textarea') ?? box
    if (!box.contains(document.activeElement)) first.focus({ preventScroll: true })
    const onKey = (e: KeyboardEvent) => {
      const all = document.querySelectorAll('.modal')
      if (all[all.length - 1] !== box) return // only the dialog on top listens
      if (e.key === 'Escape') close.current()
      if (e.key !== 'Tab') return
      const stops = [...box.querySelectorAll<HTMLElement>('a[href], button:not(:disabled), input:not(:disabled), textarea:not(:disabled), [tabindex="0"]')].filter(x => x.tabIndex >= 0 && x.offsetParent)
      const at = document.activeElement
      if (!stops.length || !box.contains(at)) return
      if (e.shiftKey && (at === stops[0] || at === box)) { e.preventDefault(); stops[stops.length - 1].focus() }
      else if (!e.shiftKey && at === stops[stops.length - 1]) { e.preventDefault(); stops[0].focus() }
    }
    window.addEventListener('keydown', onKey)
    document.documentElement.classList.add('no-scroll')
    return () => {
      window.removeEventListener('keydown', onKey)
      if (!document.querySelector('.modal')) document.documentElement.classList.remove('no-scroll')
      prev?.focus({ preventScroll: true })
    }
  }, [])
  // Rendered on the page itself, so a dialog opened from the dark header doesn't inherit its white text.
  return createPortal(
    <div className="modal-back" onMouseDown={e => { if (e.target === e.currentTarget && !guard) onClose() }}>
      <div className={`modal ${size}`} role="dialog" aria-modal="true" aria-labelledby={titleId} ref={ref} tabIndex={-1}>
        <div className="modal-head"><h2 id={titleId}>{title}</h2>
          <button type="button" className="round-btn" onClick={onClose} aria-label="Close"><Icon name="x" /></button></div>
        <div className="modal-body">{children}</div>
        {footer && <div className="modal-foot">{footer}</div>}
      </div>
    </div>,
    document.body,
  )
}

export function Empty({ title, children, action }: { title: string; children?: ReactNode; action?: ReactNode }) {
  return <div className="empty"><h3>{title}</h3>{children && <p className="muted" style={{ margin: 0, maxWidth: 560 }}>{children}</p>}{action}</div>
}

export function Loading({ rows = 3 }: { rows?: number }) {
  return <div className="stack" aria-busy="true" aria-label="Loading">{Array.from({ length: rows }, (_, i) => <div key={i} className="skeleton" />)}</div>
}

export function ErrorState({ error, retry }: { error: ApiError; retry?: () => void }) {
  return <Empty title="We couldn't load this" action={retry && <button className="btn" onClick={retry}>Try again</button>}>{error.message}</Empty>
}

export function Section({ title, action, children, white, style }: { title: string; action?: ReactNode; children: ReactNode; white?: boolean; style?: React.CSSProperties }) {
  return (
    <section className={'panel' + (white ? ' white' : '')} style={style}>
      <div className="spread"><h2>{title}</h2>{action}</div>
      {children}
    </section>
  )
}

export function Logo({ size = 34 }: { size?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 64 64" aria-hidden="true" style={{ flex: 'none', display: 'block' }}>
      <defs><linearGradient id="pt-logo-g" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stopColor="#7B4FE8" /><stop offset="1" stopColor="#B78CF7" /></linearGradient></defs>
      <rect width="64" height="64" rx="16" fill="url(#pt-logo-g)" />
      <path d="M19 33.5l9 8.5 16-18" fill="none" stroke="#fff" strokeWidth="6.4" strokeLinecap="round" strokeLinejoin="round" />
      <circle cx="44.6" cy="23.2" r="4.6" fill="#fff" />
    </svg>
  )
}
