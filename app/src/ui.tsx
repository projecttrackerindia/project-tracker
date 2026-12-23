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

export function Modal({ title, onClose, children, footer }: { title: string; onClose: () => void; children: ReactNode; footer?: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null)
  const close = useRef(onClose)
  useLayoutEffect(() => { close.current = onClose })
  // Once, when the dialog opens. Running it again on a redraw would pull the cursor out of the field being typed in.
  useEffect(() => {
    const prev = document.activeElement as HTMLElement | null
    ref.current?.querySelector<HTMLElement>('input, textarea, select, button')?.focus()
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') close.current() }
    window.addEventListener('keydown', onKey)
    return () => { window.removeEventListener('keydown', onKey); prev?.focus() }
  }, [])
  // Rendered on the page itself, so a dialog opened from the dark header doesn't inherit its white text.
  return createPortal(
    <div className="modal-back" onMouseDown={e => { if (e.target === e.currentTarget) onClose() }}>
      <div className="modal" role="dialog" aria-modal="true" aria-label={title} ref={ref}>
        <div className="spread"><h2 style={{ fontSize: 26, fontWeight: 800 }}>{title}</h2>
          <button className="icon-btn" style={{ background: 'var(--sand)', color: 'var(--ink)' }} onClick={onClose} aria-label="Close"><Icon name="x" /></button></div>
        {children}
        {footer && <div className="spread" style={{ justifyContent: 'flex-end' }}>{footer}</div>}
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
