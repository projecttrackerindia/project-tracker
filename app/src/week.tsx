import { useRef, useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { MonthGrid, Popover } from './controls'
import { h, weekLabel } from './hours'
import { addDays, fmtDate, parseDate, todayIso, weekStartOf } from './lib'
import type { Project, Task } from './types'
import { Bar, Icon } from './ui'

/** Move between weeks: arrows for one week, or open the month and pick any day in the week you want. */
export function WeekPicker({ weekStart, onChange }: { weekStart: string; onChange: (w: string) => void }) {
  const btn = useRef<HTMLButtonElement>(null)
  const [open, setOpen] = useState(false)
  const now = weekStartOf(todayIso()), last = addDays(now, -7)
  const pick = (d: string) => { setOpen(false); btn.current?.focus(); onChange(weekStartOf(d)) }
  return (
    <div className="week-pick" role="group" aria-label="Week">
      <button type="button" className="round-btn" aria-label="Previous week" onClick={() => onChange(addDays(weekStart, -7))}><Icon name="left" size={16} /></button>
      <button ref={btn} type="button" className="week-now" aria-haspopup="dialog" aria-expanded={open} aria-label={`Choose a week, now ${weekLabel(weekStart)}`} onClick={() => setOpen(o => !o)}>
        <Icon name="calendar" size={16} /><span>{weekStart === now ? 'This week' : weekStart === last ? 'Last week' : 'Week of'}<b>{weekLabel(weekStart)}</b></span><Icon name="down" size={14} /></button>
      <button type="button" className="round-btn" aria-label="Next week" disabled={weekStart >= now} onClick={() => onChange(addDays(weekStart, 7))}><Icon name="right" size={16} /></button>
      {open && <Popover anchor={btn} onClose={() => setOpen(false)} width={312} align="end" label="Choose a week">
        <MonthGrid value={addDays(weekStart, 6)} from={weekStart} max={addDays(now, 6)} onPick={pick} />
        <div className="mini-quick"><button type="button" className="chip small" onClick={() => pick(now)}>This week</button><button type="button" className="chip small" onClick={() => pick(last)}>Last week</button></div>
      </Popover>}
    </div>
  )
}

/** One number people look for first. All tiles in a row have the same shape, and a zero has no colour: colour is for what needs a look. */
export function Stat({ tone, to, label, value, note, bar }: { tone: string; to: string; label: string; value: ReactNode; note: ReactNode; bar?: number }) {
  return <Link to={to} className={`tm-stat ${value === 0 || value === '0h' ? 'zero' : tone}`}><span className="tm-stat-label">{label}<Icon name="arrow" size={15} /></span>
    <span className="big-num">{value}</span>
    <span className="tm-stat-note">{bar !== undefined && <Bar value={bar} label={label} />}<span>{note}</span></span></Link>
}

/* ---------------- Projects in lists ---------------- */
export const finished = (p: Project) => p.openTasks === 0 && p.doneTasks > 0
/** When a project ends, in the words that matter now. Nothing when it has no finish date. */
export function When({ p }: { p: Project }) {
  if (finished(p)) return <span>All done</span>
  if (!p.endDate) return null
  const days = Math.round((parseDate(p.endDate).getTime() - parseDate(todayIso()).getTime()) / 864e5)
  if (days < 0) return <span className="when-late" title={`Was to finish on ${fmtDate(p.endDate)}`}>{-days} day{days === -1 ? '' : 's'} late</span>
  if (days <= 7 && p.health === 'AtRisk') return <span className="when-soon">{days === 0 ? 'Ends today' : `Ends in ${days} day${days === 1 ? '' : 's'}`}</span>
  return <span>Ends {fmtDate(p.endDate)}</span>
}
/** Titles that repeat ("Project stages" in ten projects) say nothing alone, so their project's name comes first. */
export function clearTitles(...lists: (Task[] | null | undefined)[]) {
  const seen = new Map<string, Set<string>>()
  for (const t of lists.flatMap(l => l ?? [])) { const k = t.title.trim().toLowerCase(); seen.set(k, (seen.get(k) ?? new Set()).add(t.id)) }
  return (t: Task) => ((seen.get(t.title.trim().toLowerCase())?.size ?? 0) > 1 ? { title: t.projectName, small: t.title } : { title: t.title, small: t.projectName })
}

/** Where the hours went, as one bar with names under it. */
export function Split({ parts }: { parts: { name: string; color: string; hours: number }[] }) {
  return <div className="tm-split"><div className="tm-split-bar" aria-hidden="true">{parts.map(p => <span key={p.name + p.color} style={{ flexGrow: p.hours, background: p.color }} />)}</div>
    <ul>{parts.map(p => <li key={p.name + p.color}><span className="dot-sq" style={{ background: p.color }} /><span>{p.name}</span><b>{h(p.hours)}</b></li>)}</ul></div>
}
