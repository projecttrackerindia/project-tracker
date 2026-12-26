import { createContext, Fragment, useCallback, useContext, useEffect, useId, useLayoutEffect, useMemo, useRef, useState, type CSSProperties, type KeyboardEvent as RKey, type ReactNode, type RefObject } from 'react'
import { createPortal } from 'react-dom'
import { Link } from 'react-router-dom'
import { addDays, fmtDate, iso, parseDate, todayIso } from './lib'
import { Icon, Modal } from './ui'

/* ---------------- Popover: the base of every dropdown, date picker and menu ---------------- */
const PHONE = 760
/** Floats next to its anchor and stays on screen; on phones it slides up from the bottom. Closes on Esc, outside click, or choosing. */
export function Popover({ anchor, onClose, children, width, min = 200, align = 'start', label, className = '' }: {
  anchor: RefObject<HTMLElement | null>; onClose: () => void; children: ReactNode; width?: number | 'anchor'; /** The least width when it follows its anchor. */ min?: number; align?: 'start' | 'end'; label?: string; className?: string
}) {
  const box = useRef<HTMLDivElement>(null)
  const [pos, setPos] = useState<CSSProperties>({ opacity: 0 }) // not visibility: what is inside takes the focus before the place is known
  const sheet = window.innerWidth <= PHONE
  const close = useRef(onClose)
  useLayoutEffect(() => { close.current = onClose })
  useLayoutEffect(() => {
    if (sheet) { setPos({}); return }
    const place = () => {
      const a = anchor.current?.getBoundingClientRect(), b = box.current
      if (!a || !b) return
      const w = width === 'anchor' ? Math.min(Math.max(a.width, min), window.innerWidth - 16) : width ?? b.offsetWidth
      const h = b.scrollHeight, below = window.innerHeight - a.bottom - 14, above = a.top - 14
      const up = below < Math.min(h, 380) && above > below
      const left = Math.max(8, Math.min(align === 'end' ? a.right - w : a.left, window.innerWidth - w - 8))
      setPos({ left, width: w, maxHeight: Math.min(440, Math.max(160, up ? above : below)), ...(up ? { bottom: window.innerHeight - a.top + 6 } : { top: a.bottom + 6 }) })
    }
    place()
    const watch = new ResizeObserver(place)
    if (box.current) watch.observe(box.current)
    window.addEventListener('scroll', place, true); window.addEventListener('resize', place)
    return () => { watch.disconnect(); window.removeEventListener('scroll', place, true); window.removeEventListener('resize', place) }
  }, [anchor, align, width, min, sheet])
  useEffect(() => {
    const down = (e: MouseEvent) => { const t = e.target as Node; if (!box.current?.contains(t) && !anchor.current?.contains(t) && !(t as Element).closest?.('.toast')) close.current() /* Undo in the toast leaves it open */ }
    // Caught before the dialog underneath sees it, so Esc closes one thing at a time.
    const key = (e: KeyboardEvent) => { if (e.key === 'Escape' && [...document.querySelectorAll('.popover')].pop() === box.current) { e.preventDefault(); e.stopPropagation(); close.current(); anchor.current?.focus() } }
    document.addEventListener('mousedown', down); window.addEventListener('keydown', key, true)
    return () => { document.removeEventListener('mousedown', down); window.removeEventListener('keydown', key, true) }
  }, [anchor])
  const host = anchor.current?.closest('.modal-back') ?? document.body
  return createPortal(<>
    {sheet && <div className="sheet-back" onMouseDown={e => { e.stopPropagation(); onClose() }} />}
    <div ref={box} className={`popover${sheet ? ' sheet' : ''} ${className}`} style={pos} aria-label={label} onMouseDown={e => e.stopPropagation()}>{children}</div>
  </>, host)
}

/* ---------------- Dropdown ---------------- */
export interface Option { value: string; label: string; hint?: string; /** A short code at the end of the line, like a project's key. */ tag?: string; icon?: ReactNode; disabled?: boolean
  /** Long lists of people and projects are searchable sooner, and show the ones picked lately on top. */ kind?: 'person' | 'project' }
/** Replaces the browser's own dropdown. Type to search; arrows, Enter and Esc work. Use inside <Field> by passing its id, or give a label. */
export function Select({ id, label, value, onChange, options, placeholder = 'Choose', small, disabled, search, find, style, className = '', align }: {
  id?: string; label?: string; value: string; onChange: (v: string) => void; options: Option[]; placeholder?: string; small?: boolean; disabled?: boolean
  /** Shows a search box. On by itself from 6 people or projects, and from 9 of anything else. */ search?: boolean; /** Asks the server for more matches than the options given. */ find?: (q: string) => Promise<Option[]>; style?: CSSProperties; className?: string; align?: 'start' | 'end'
}) {
  const btn = useRef<HTMLButtonElement>(null)
  const [open, setOpen] = useState(false)
  const listId = useId()
  const at = options.find(o => o.value === value)
  const searches = search ?? (!!find || options.length >= (kindOf(options) ? 6 : 9))
  const shut = () => { setOpen(false); btn.current?.focus() }
  return <>
    <button ref={btn} id={id} type="button" role="combobox" aria-label={label} aria-haspopup="listbox" aria-expanded={open} aria-controls={open ? listId : undefined} disabled={disabled}
      className={`select-btn${small ? ' small' : ''}${open ? ' open' : ''} ${className}`} style={style} onClick={() => setOpen(o => !o)}
      onKeyDown={e => { if (!open && (e.key === 'ArrowDown' || e.key === 'ArrowUp')) { e.preventDefault(); setOpen(true) } }}>
      {at?.icon}<span className={'select-text' + (at ? '' : ' empty')}>{at?.label ?? placeholder}</span><Icon name="down" size={16} />
    </button>
    {open && <Popover anchor={btn} onClose={() => setOpen(false)} width="anchor" min={searches ? 290 : 200} align={align}>
      <Options id={listId} options={options} value={value} search={searches} find={find} label={label ?? placeholder} onPick={v => { shut(); remember(kindOf(options), v); if (v !== value) onChange(v) }} onTab={() => setOpen(false)} />
    </Popover>}
  </>
}

const kindOf = (options: Option[]) => options.find(o => o.value)?.kind
const recent = (kind: string): string[] => { try { return JSON.parse(localStorage.getItem('pt:recent:' + kind) ?? '[]') } catch { return [] } }
const remember = (kind: string | undefined, v: string) => { if (kind && v) try { localStorage.setItem('pt:recent:' + kind, JSON.stringify([v, ...recent(kind).filter(x => x !== v)].slice(0, 4))) } catch { /* private window */ } }
/** Every word has to be there. Names that start with the text come first, then those with a word that does. */
export function matches<T>(list: T[], q: string, text: (x: T) => string): T[] {
  const s = q.trim().toLowerCase()
  if (!s) return list
  const words = s.split(/\s+/)
  return list.map(x => ({ x, t: text(x).toLowerCase() })).filter(({ t }) => words.every(w => t.includes(w)))
    .map(({ x, t }) => ({ x, n: t.startsWith(s) ? 0 : t.includes(' ' + s) ? 1 : 2 })).sort((a, b) => a.n - b.n).map(({ x }) => x)
}
const STEP = 60 // rows drawn at a time; scrolling draws more

function Options({ id, options, value, search, find, label, onPick, onTab }: { id: string; options: Option[]; value: string; search: boolean; find?: (q: string) => Promise<Option[]>; label: string; onPick: (v: string) => void; onTab: () => void }) {
  const [q, setQ] = useState('')
  const [more, setMore] = useState<{ q: string; list: Option[] }>({ q: '', list: [] })
  const [late] = useState(() => (options.length > 8 ? recent(kindOf(options) ?? '-') : []))
  const { all, top } = useMemo(() => {
    if (q.trim()) { const had = matches(options, q, o => `${o.label} ${o.hint ?? ''} ${o.tag ?? ''}`), ids = new Set(had.map(o => o.value)); return { all: more.q === q.trim() ? [...had, ...more.list.filter(o => !ids.has(o.value))] : had, top: 0 } }
    // "Everyone" and the like stay first, then the ones picked lately.
    const first = options.filter(o => !o.value), used = late.map(v => options.find(o => o.value === v)).filter(o => !!o)
    return used.length ? { all: [...first, ...used, ...options.filter(o => o.value && !late.includes(o.value))], top: first.length + used.length } : { all: options, top: 0 }
  }, [q, options, late, more])
  const [on, setOn] = useState(() => Math.max(0, all.findIndex(o => o.value === value)))
  const [size, setSize] = useState(() => Math.max(STEP, on + 20))
  const [used, setUsed] = useState(false) // nothing is highlighted until the mouse or a key moves over the list
  const shown = all.slice(0, Math.max(size, on + 10))
  useEffect(() => {
    const s = q.trim(); if (!find || s.length < 2) return
    let live = true
    const t = setTimeout(() => find(s).then(list => { if (live) setMore({ q: s, list }) }).catch(() => {}), 200)
    return () => { live = false; clearTimeout(t) }
  }, [q, find])
  const list = useRef<HTMLDivElement>(null)
  const typed = useRef({ s: '', t: 0 })
  const box = useRef<HTMLInputElement>(null)
  useEffect(() => { if (!search) list.current?.focus({ preventScroll: true }); else if (window.innerWidth > PHONE) box.current?.focus({ preventScroll: true }) }, [search])
  useEffect(() => { list.current?.querySelector('[data-on]')?.scrollIntoView({ block: 'nearest' }) }, [on, q])
  const key = (e: RKey) => {
    if (e.key !== 'Tab') setUsed(true)
    if (e.key === 'ArrowDown') { e.preventDefault(); setOn(i => Math.min(i + 1, all.length - 1)) }
    else if (e.key === 'ArrowUp') { e.preventDefault(); setOn(i => Math.max(i - 1, 0)) }
    else if (e.key === 'Home' && !search) { e.preventDefault(); setOn(0) }
    else if (e.key === 'End' && !search) { e.preventDefault(); setOn(all.length - 1) }
    else if (e.key === 'Enter' || (e.key === ' ' && !search)) { e.preventDefault(); const o = shown[on]; if (o && !o.disabled) onPick(o.value) }
    else if (e.key === 'Tab') onTab()
    else if (!search && e.key.length === 1) {
      const now = Date.now(); typed.current = { s: now - typed.current.t < 700 ? typed.current.s + e.key.toLowerCase() : e.key.toLowerCase(), t: now }
      const i = all.findIndex(o => o.label.toLowerCase().startsWith(typed.current.s)); if (i >= 0) setOn(i)
    }
  }
  return <>
    {search && <label className="pop-search"><Icon name="search" size={16} /><input ref={box} value={q} placeholder="Search" aria-label={`Search ${label}`} aria-controls={id} aria-activedescendant={shown[on] ? `${id}-${on}` : undefined}
      onChange={e => { setQ(e.target.value); setOn(0) }} onKeyDown={key} /></label>}
    <div ref={list} id={id} role="listbox" aria-label={label} tabIndex={search ? -1 : 0} aria-activedescendant={shown[on] ? `${id}-${on}` : undefined} className={'options' + (used ? '' : ' quiet')} onKeyDown={search ? undefined : key}
      onScroll={e => { const b = e.currentTarget; if (shown.length < all.length && b.scrollHeight - b.scrollTop - b.clientHeight < 300) setSize(n => n + STEP) }}>
      {shown.map((o, i) => <Fragment key={o.value}>
        {top > 0 && i === all.findIndex(x => x.value) && <div className="option-part" role="presentation">Recent</div>}{top > 0 && i === top && <div className="option-part" role="presentation">All</div>}
        <div id={`${id}-${i}`} role="option" aria-selected={o.value === value} aria-disabled={o.disabled} data-on={i === on || undefined}
          className="option" onMouseMove={() => { setUsed(true); setOn(i) }} onClick={() => { if (!o.disabled) onPick(o.value) }}>
          {o.icon}<span className="option-text">{o.label}{o.hint && <small>{o.hint}</small>}</span>{o.tag && <span className="option-tag">{o.tag}</span>}<span className="option-tick">{o.value === value && <Icon name="check" size={16} />}</span></div></Fragment>)}
      {shown.length === 0 && <p className="small muted" style={{ margin: 10 }}>Nothing matches “{q}”.</p>}
    </div>
  </>
}
/** A small colour square for project options. */
export const Dot = ({ color }: { color: string }) => <span aria-hidden="true" className="dot-sq" style={{ background: color }} />

/* ---------------- Dates ---------------- */
const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December']
const longDate = (d: string) => { const x = parseDate(d); return `${x.getDate()} ${MONTHS[x.getMonth()].slice(0, 3)} ${x.getFullYear()}` }
/** Reads what people type: 25/12/2026, 25-12, 25 Dec 2026, 25 dec, 2026-12-25, today, tomorrow. Day comes first. */
export function readDate(s: string): string | null {
  const t = s.trim().toLowerCase(); if (!t) return ''
  if (t === 'today') return todayIso(); if (t === 'tomorrow') return addDays(todayIso(), 1)
  const make = (y: number, m: number, d: number) => { const x = new Date(y, m, d); return x.getMonth() === m && x.getDate() === d && y > 1970 && y < 2200 ? iso(x) : null }
  let m = /^(\d{4})-(\d{1,2})-(\d{1,2})$/.exec(t); if (m) return make(+m[1], +m[2] - 1, +m[3])
  const year = (y?: string) => (y ? (y.length === 2 ? 2000 + +y : +y) : new Date().getFullYear())
  m = /^(\d{1,2})[/.\- ](\d{1,2})(?:[/.\- ](\d{4}|\d{2}))?$/.exec(t); if (m) return make(year(m[3]), +m[2] - 1, +m[1])
  m = /^(\d{1,2})(?:st|nd|rd|th)?[ \-]([a-z]{3,9})(?:[ ,\-]+(\d{4}|\d{2}))?$/.exec(t)
  if (m) { const i = MONTHS.findIndex(x => x.toLowerCase().startsWith(m![2].slice(0, 3))); if (i >= 0) return make(year(m[3]), i, +m[1]) }
  return null
}

/** One month of days with keyboard support: arrows move, PageUp/PageDown change month, Enter picks. */
export function MonthGrid({ value, onPick, min, max, from, autoFocus }: { value: string; onPick: (d: string) => void; min?: string; max?: string; /** Shades the days from here to the chosen one. */ from?: string; autoFocus?: boolean }) {
  const [cur, setCur] = useState(value || (min && min > todayIso() ? min : todayIso()))
  const [pickMonth, setPickMonth] = useState(false)
  const grid = useRef<HTMLDivElement>(null)
  const x = parseDate(cur), y = x.getFullYear(), m = x.getMonth()
  const lead = (new Date(y, m, 1).getDay() + 6) % 7
  const days = Array.from({ length: 42 }, (_, i) => iso(new Date(y, m, 1 - lead + i)))
  const shift = (n: number) => setCur(c => { const d = parseDate(c), last = new Date(d.getFullYear(), d.getMonth() + n + 1, 0).getDate(); return iso(new Date(d.getFullYear(), d.getMonth() + n, Math.min(d.getDate(), last))) })
  const off = (d: string) => (!!min && d < min) || (!!max && d > max)
  const moved = useRef(!!autoFocus)
  useEffect(() => { if (moved.current) grid.current?.querySelector<HTMLElement>('[tabindex="0"]')?.focus() }, [cur])
  const key = (e: RKey) => {
    const step: Record<string, number> = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -7, ArrowDown: 7 }
    if (e.key in step) { e.preventDefault(); moved.current = true; setCur(c => addDays(c, step[e.key])) }
    if (e.key === 'PageUp' || e.key === 'PageDown') { e.preventDefault(); moved.current = true; shift(e.key === 'PageUp' ? -1 : 1) }
  }
  return (
    <div className="mini-cal">
      <div className="mini-head">
        <button type="button" className="round-btn" aria-label={pickMonth ? 'Previous year' : 'Previous month'} onClick={() => shift(pickMonth ? -12 : -1)}><Icon name="left" size={16} /></button>
        <button type="button" className="mini-title" aria-expanded={pickMonth} onClick={() => setPickMonth(p => !p)}>{pickMonth ? y : `${MONTHS[m]} ${y}`}</button>
        <button type="button" className="round-btn" aria-label={pickMonth ? 'Next year' : 'Next month'} onClick={() => shift(pickMonth ? 12 : 1)}><Icon name="right" size={16} /></button>
      </div>
      {pickMonth ? <div className="mini-months">{MONTHS.map((n, i) => <button key={n} type="button" className={i === m ? 'on' : ''} onClick={() => { shift(i - m); setPickMonth(false) }}>{n.slice(0, 3)}</button>)}</div> : (
        <div ref={grid} className="mini-days" role="group" aria-label={`${MONTHS[m]} ${y}`} onKeyDown={key}>
          {['Mo', 'Tu', 'We', 'Th', 'Fr', 'Sa', 'Su'].map(d => <span key={d} aria-hidden="true">{d}</span>)}
          {days.map(d => { const p = parseDate(d); return (
            <button key={d} type="button" tabIndex={d === cur ? 0 : -1} disabled={off(d)} aria-label={`${p.getDate()} ${MONTHS[p.getMonth()]} ${p.getFullYear()}`} aria-pressed={d === value} aria-current={d === todayIso() ? 'date' : undefined}
              className={(p.getMonth() !== m ? 'out ' : '') + ([0, 6].includes(p.getDay()) ? 'we ' : '') + (d === value ? 'on ' : '') + (from && value && d >= from && d < value ? 'in ' : '')} onClick={() => onPick(d)}>{p.getDate()}</button>) })}
        </div>)}
    </div>
  )
}

/** Replaces the browser's date box: type a date the Indian way or pick it. Value is YYYY-MM-DD or ''. */
export function DatePicker({ id, label, value, onChange, min, max, from, placeholder = 'Pick a date', required, small, disabled, style }: {
  id?: string; label?: string; value: string; onChange: (d: string) => void; min?: string; max?: string; from?: string; placeholder?: string; required?: boolean; small?: boolean; disabled?: boolean; style?: CSSProperties
}) {
  const wrap = useRef<HTMLDivElement>(null)
  const [open, setOpen] = useState(false)
  const [text, setText] = useState<string | null>(null) // while typing
  const ok = (d: string) => !(min && d < min) && !(max && d > max)
  const type = (s: string) => { setText(s); const d = readDate(s); if (d && ok(d)) onChange(d); else if (d === '' && !required) onChange('') }
  const pick = (d: string) => { onChange(d); setText(null); setOpen(false) }
  const bad = text !== null && text !== '' && (() => { const d = readDate(text); return d === null || (d !== '' && !ok(d)) })()
  const quick = ([['Today', todayIso()], ['Tomorrow', addDays(todayIso(), 1)], ['Next Monday', addDays(todayIso(), ((8 - parseDate(todayIso()).getDay()) % 7) || 7)]] as const).filter(([, d]) => ok(d))
  return (
    <div ref={wrap} className={'date-box' + (small ? ' small' : '') + (open ? ' open' : '') + (bad ? ' bad' : '')} style={style}>
      <input id={id} aria-label={label} aria-invalid={bad || undefined} disabled={disabled} required={required} inputMode={window.innerWidth <= PHONE ? 'none' : 'text'} autoComplete="off" placeholder={placeholder} value={text ?? (value ? longDate(value) : '')}
        onClick={() => setOpen(true)} onFocus={e => e.target.select()} onChange={e => type(e.target.value)} onBlur={() => setText(null)}
        onKeyDown={e => { if (e.key === 'ArrowDown') { e.preventDefault(); setOpen(true) } if (e.key === 'Enter' && open) { e.preventDefault(); setText(null); setOpen(false) } if (e.key === 'Tab') setOpen(false) }} />
      {value && !required && !disabled && <button type="button" className="date-x" aria-label={`Clear ${label ?? 'date'}`} onClick={() => pick('')}><Icon name="x" size={14} /></button>}
      <button type="button" className="date-open" tabIndex={-1} aria-label="Open calendar" disabled={disabled} onClick={() => setOpen(o => !o)}><Icon name="calendar" size={17} /></button>
      {open && <Popover anchor={wrap} onClose={() => { setOpen(false); setText(null) }} width={312} label="Choose a date">
        <MonthGrid key={value} value={value} onPick={pick} min={min} max={max} from={from} />
        {quick.length > 0 && <div className="mini-quick">{quick.map(([n, d]) => <button key={n} type="button" className="chip small" onClick={() => pick(d)}>{n}</button>)}</div>}
      </Popover>}
    </div>
  )
}
export { fmtDate as shortDate, longDate }

/** Times in half hours, e.g. for the report and timesheet deadline. Value is HH:mm. */
export function TimePicker({ value, onChange, ...rest }: { id?: string; label?: string; value: string; onChange: (v: string) => void; small?: boolean; disabled?: boolean; style?: CSSProperties }) {
  const v = value.slice(0, 5)
  const all = Array.from({ length: 48 }, (_, i) => `${String(i >> 1).padStart(2, '0')}:${i % 2 ? '30' : '00'}`)
  if (v && !all.includes(v)) all.push(v)
  const name = (t: string) => { const [h, m] = t.split(':').map(Number); return `${h % 12 || 12}:${String(m).padStart(2, '0')} ${h < 12 ? 'am' : 'pm'}` }
  return <Select {...rest} value={v} onChange={onChange} options={all.sort().map(t => ({ value: t, label: name(t) }))} />
}

/** A number with − and + buttons. Keeps text while typing, so 7.5 can be typed. */
export function NumberField({ id, label, value, onChange, min = 0, max = 100000, step = 1, suffix, placeholder, required, disabled, small, style }: {
  id?: string; label?: string; value: string; onChange: (v: string) => void; min?: number; max?: number; step?: number; suffix?: string; placeholder?: string; required?: boolean; disabled?: boolean; small?: boolean; style?: CSSProperties
}) {
  const n = Number(value) || 0
  const by = (d: number) => onChange(String(Math.round(Math.min(max, Math.max(min, n + d)) * 100) / 100))
  return (
    <div className={'num-box' + (small ? ' small' : '')} style={style}>
      <button type="button" tabIndex={-1} aria-label={`Less${label ? ` ${label.toLowerCase()}` : ''}`} disabled={disabled || n <= min} onClick={() => by(-step)}><Icon name="minus" size={15} /></button>
      <input id={id} aria-label={label} inputMode="decimal" value={value} placeholder={placeholder} required={required} disabled={disabled}
        onChange={e => { const s = e.target.value.replace(',', '.'); if (/^\d*\.?\d{0,2}$/.test(s)) onChange(s) }}
        onBlur={() => { if (value !== '' && (n < min || n > max)) onChange(String(Math.min(max, Math.max(min, n)))) }}
        onKeyDown={e => { if (e.key === 'ArrowUp' || e.key === 'ArrowDown') { e.preventDefault(); by(e.key === 'ArrowUp' ? step : -step) } }} />
      {suffix && <span className="small muted" aria-hidden="true">{suffix}</span>}
      <button type="button" tabIndex={-1} aria-label={`More${label ? ` ${label.toLowerCase()}` : ''}`} disabled={disabled || n >= max} onClick={() => by(step)}><Icon name="plus" size={15} /></button>
    </div>
  )
}

/* ---------------- Menu, tabs, checkbox ---------------- */
export interface MenuItem { label: string; hint?: string; icon?: string; to?: string; onClick?: () => void; danger?: boolean; disabled?: boolean }
/** A button that opens a list of actions. `button` is what the button shows. */
export function Menu({ button, items, label, className = 'btn ghost small', align = 'end', width = 230, style }: { button: ReactNode; items: (MenuItem | false | null | undefined)[]; label: string; className?: string; align?: 'start' | 'end'; width?: number; style?: CSSProperties }) {
  const btn = useRef<HTMLButtonElement>(null), list = useRef<HTMLDivElement>(null)
  const [open, setOpen] = useState(false)
  useEffect(() => { if (open) list.current?.querySelector<HTMLElement>('[role=menuitem]')?.focus() }, [open])
  const key = (e: RKey) => {
    const all = [...(list.current?.querySelectorAll<HTMLElement>('[role=menuitem]') ?? [])], i = all.indexOf(document.activeElement as HTMLElement)
    if (e.key === 'ArrowDown') { e.preventDefault(); all[(i + 1) % all.length]?.focus() }
    if (e.key === 'ArrowUp') { e.preventDefault(); all[(i - 1 + all.length) % all.length]?.focus() }
    if (e.key === 'Tab') setOpen(false)
  }
  return <>
    <button ref={btn} type="button" className={className} style={style} aria-haspopup="menu" aria-expanded={open} aria-label={label} title={label} onClick={() => setOpen(o => !o)}>{button}</button>
    {open && <Popover anchor={btn} onClose={() => setOpen(false)} width={width} align={align}>
      <div ref={list} role="menu" aria-label={label} className="menu" onKeyDown={key}>
        {items.filter((x): x is MenuItem => !!x).map(x => {
          const inner = <>{x.icon && <Icon name={x.icon} size={17} />}<span className="option-text">{x.label}{x.hint && <small>{x.hint}</small>}</span></>
          return x.to ? <Link key={x.label} role="menuitem" to={x.to} onClick={() => setOpen(false)}>{inner}</Link>
            : <button key={x.label} type="button" role="menuitem" className={x.danger ? 'danger' : ''} disabled={x.disabled} onClick={() => { setOpen(false); btn.current?.focus(); x.onClick?.() }}>{inner}</button>
        })}
      </div>
    </Popover>}
  </>
}

/** One choice out of a few, shown side by side (views, statuses, priorities). */
export function Segmented<T extends string>({ value, onChange, options, label, id }: { value: T; onChange: (v: T) => void; options: { value: T; label: ReactNode; icon?: string }[]; label: string; id?: string }) {
  return <div className="segmented" role="radiogroup" aria-label={label} id={id}>
    {options.map(o => <button key={o.value} type="button" role="radio" aria-checked={o.value === value} onClick={() => onChange(o.value)}>{o.icon && <Icon name={o.icon} size={15} />}{o.label}</button>)}
  </div>
}

export function Checkbox({ checked, onChange, children, label, disabled }: { checked: boolean; onChange: (v: boolean) => void; children?: ReactNode; label?: string; disabled?: boolean }) {
  return <label className="check"><input type="checkbox" checked={checked} disabled={disabled} aria-label={label} onChange={e => onChange(e.target.checked)} />{children && <span>{children}</span>}</label>
}

/* ---------------- "Are you sure?" ---------------- */
interface Ask { title: string; body?: ReactNode; confirm: string; cancel?: string; danger?: boolean }
const ConfirmCtx = createContext<(a: Ask) => Promise<boolean>>(async () => false)
/** const confirm = useConfirm(); if (await confirm({ title: 'Delete this task?', body: '…', confirm: 'Delete', danger: true })) … */
export const useConfirm = () => useContext(ConfirmCtx)
export function ConfirmProvider({ children }: { children: ReactNode }) {
  const [ask, setAsk] = useState<(Ask & { done: (v: boolean) => void }) | null>(null)
  const confirm = useCallback((a: Ask) => new Promise<boolean>(done => setAsk({ ...a, done })), [])
  const end = (v: boolean) => { ask?.done(v); setAsk(null) }
  return <ConfirmCtx.Provider value={confirm}>{children}
    {ask && <Modal title={ask.title} size="small" onClose={() => end(false)} footer={<>
      <button type="button" className="btn ghost" onClick={() => end(false)}>{ask.cancel ?? 'Cancel'}</button>
      <button type="button" className={'btn' + (ask.danger ? ' danger' : '')} autoFocus onClick={() => end(true)}>{ask.confirm}</button></>}>
      {ask.body && <p className="muted" style={{ margin: 0 }}>{ask.body}</p>}
    </Modal>}
  </ConfirmCtx.Provider>
}
