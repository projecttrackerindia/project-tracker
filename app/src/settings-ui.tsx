import { useEffect, useMemo, useRef, useState, useSyncExternalStore, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { useConfirm, type Option } from './controls'
import { backButton } from './lib'
import { Face } from './presence'
import type { Member } from './types'
import { Avatar, Field, Icon } from './ui'

/* Pieces shared by Settings, Plan & billing, the org chart and the owner admin panel. */

const phone = matchMedia('(max-width: 760px)')
export const usePhone = () => useSyncExternalStore(on => { phone.addEventListener('change', on); return () => phone.removeEventListener('change', on) }, () => phone.matches)

/** A filter kept in the address, so going back or sharing the link brings it along. */
export function useParam(key: string): [string, (v: string) => void] {
  const [params, setParams] = useSearchParams()
  return [params.get(key) ?? '', v => setParams(p => { const n = new URLSearchParams(p); if (v) n.set(key, v); else n.delete(key); if (key !== 'page') n.delete('page'); return n }, { replace: true })]
}

export function SearchBox({ label, value, onChange, placeholder = 'Search' }: { label: string; value: string; onChange: (v: string) => void; placeholder?: string }) {
  return <label className="s-find"><Icon name="search" size={17} /><input value={value} aria-label={label} placeholder={placeholder} autoComplete="off" onChange={e => onChange(e.target.value)} />
    {value && <button type="button" aria-label="Clear search" onClick={() => onChange('')}><Icon name="x" size={14} /></button>}</label>
}

/** One setting: what it is on the left, the control on the right. */
export function SetRow({ label, hint, error, children, wide }: { label: string; hint?: ReactNode; error?: string; children: (id: string) => ReactNode; wide?: boolean }) {
  return <div className={'set-row' + (wide ? ' wide' : '')}><Field label={label}>{id => <>
    <span className={error ? 'err' : 'hint'} role={error ? 'alert' : undefined}>{error ?? hint}</span><div className="set-ctl">{children(id)}</div></>}</Field></div>
}

export function PersonCell({ name, color, sub, tag, children }: { name: string; color?: string; sub?: ReactNode; tag?: ReactNode; children?: ReactNode }) {
  return <span className="person-cell"><Avatar name={name} color={color} size={36} /><span className="s-cut"><span className="person-name">{children ?? <b className="s-cut">{name}</b>}{tag}</span>{sub && <span className="small muted s-cut">{sub}</span>}</span></span>
}

/* ---------------- Tables ---------------- */
/** Columns line up on wide screens; where there's little room each row becomes a small card, so nothing scrolls sideways. A column without a label holds the row's buttons. */
export function Table({ label, cols, rows }: { label: string; cols: { label: string; width?: string; num?: boolean }[]; rows: { key: string; cells: ReactNode[] }[] }) {
  return <div className="tbl-wrap"><table className="tbl" aria-label={label}>
    <colgroup>{cols.map((c, i) => <col key={i} style={{ width: c.width }} />)}</colgroup>
    <thead><tr>{cols.map((c, i) => <th key={i} className={c.num ? 'num' : ''}>{c.label || <span className="sr-only">Actions</span>}</th>)}</tr></thead>
    <tbody>{rows.map(r => <tr key={r.key}>{r.cells.map((x, i) => <td key={i} data-label={i ? cols[i].label : undefined} className={(cols[i].num ? 'num' : '') + (cols[i].label ? '' : ' acts')}>{x}</td>)}</tr>)}</tbody>
  </table></div>
}

/* ---------------- Unsaved changes ---------------- */
/** What was typed on top of what is saved. A background refresh never overwrites it. */
export function useDraft<T extends object>(saved: T | null) {
  const [patch, setPatch] = useState<Partial<T>>({})
  const form = useMemo(() => saved && { ...saved, ...patch }, [saved, patch])
  const dirty = !!saved && (Object.keys(patch) as (keyof T)[]).some(k => String(patch[k]) !== String(saved[k]))
  return { form, patch, dirty, set: (p: Partial<T>) => setPatch(o => ({ ...o, ...p })), reset: () => setPatch({}) }
}

/** Asks before leaving the page while something isn't saved: links, search results, the back button and closing the tab. */
function useLeaveGuard(dirty: boolean) {
  const confirm = useConfirm(), nav = useNavigate()
  const tools = useRef({ confirm, nav })
  useEffect(() => { tools.current = { confirm, nav } })
  useEffect(() => {
    if (!dirty) return
    let free = false, ignore = false
    const at: number = history.state?.idx ?? 0
    const sure = (go: () => void) => tools.current.confirm({ title: 'Leave without saving?', body: 'What you changed on this page will be lost.', confirm: 'Leave', cancel: 'Keep editing', danger: true }).then(ok => { if (ok) { free = true; go() } })
    const click = (e: MouseEvent) => {
      const a = (e.target as Element).closest?.<HTMLAnchorElement>('a[href]')
      if (free || !a || e.button || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey || a.target === '_blank' || a.origin !== location.origin || a.pathname === location.pathname) return
      e.preventDefault() // the router leaves prevented clicks alone, and menus still close
      if (a.closest('.search-results')) e.stopPropagation()
      sure(() => tools.current.nav(a.pathname + a.search + a.hash))
    }
    const pop = (e: PopStateEvent) => {
      if (free) return
      if (ignore) { ignore = false; e.stopImmediatePropagation(); return }
      const by = at - (history.state?.idx ?? 0)
      if (!by) return
      e.stopImmediatePropagation(); ignore = true; history.go(by)
      sure(() => history.go(-by))
    }
    const unload = (e: BeforeUnloadEvent) => { if (!free) e.preventDefault() }
    document.addEventListener('click', click, true); backButton.hold = pop; window.addEventListener('beforeunload', unload)
    return () => { document.removeEventListener('click', click, true); backButton.hold = null; window.removeEventListener('beforeunload', unload) }
  }, [dirty])
}

/** Floats over the bottom of the page only while something changed, so nothing moves when it comes and goes. */
export function SaveBar({ dirty, busy, onSave, onReset, blocked }: { dirty: boolean; busy: boolean; onSave: () => void; onReset: () => void; blocked?: boolean }) {
  useLeaveGuard(dirty)
  if (!dirty) return null
  return createPortal(<div className="save-bar" role="region" aria-label="Unsaved changes"><span>You have unsaved changes</span>
    <button type="button" className="btn small on-dark-ghost" disabled={busy} onClick={onReset}>Discard</button>
    <button type="button" className="btn small light" disabled={busy || blocked} onClick={onSave}>Save changes</button></div>, document.body)
}

/* ---------------- People ---------------- */
/** Everyone below a person in the org chart. */
export function below(members: Member[], id: string) {
  const out = new Set<string>(), todo = [id]
  while (todo.length) { const at = todo.pop()!; for (const m of members) if (m.reportsToMemberId === at && !out.has(m.id) && m.id !== id) { out.add(m.id); todo.push(m.id) } }
  return out
}
const face = (m: Member) => ({ value: m.id, label: m.name, kind: 'person' as const, icon: <Face id={m.id} name={m.name} color={m.avatarColor} size={24} /> })
/** Who can be this person's manager. People below them are shown but can't be chosen: that would make a loop. */
export function managerOptions(members: Member[], m: Member): Option[] {
  const under = below(members, m.id)
  return [{ value: '', label: 'No one', hint: 'Top of the chart' }, ...members.filter(x => x.id !== m.id).map(x => ({ ...face(x), hint: under.has(x.id) ? `Already below ${m.name.split(' ')[0]}` : x.title || x.role, disabled: under.has(x.id) }))]
}
export const peopleOptions = (members: Member[], none?: string): Option[] => [...(none ? [{ value: '', label: none }] : []), ...members.map(x => ({ ...face(x), hint: x.title || x.role }))]
