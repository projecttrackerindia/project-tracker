import { useState, type ReactNode } from 'react'

/** The button under a list that goes on. Says how many are left, so nobody wonders whether that was all. */
export function ShowMore({ left, step, onMore, busy, what }: { left: number; step: number; onMore: () => void; busy?: boolean; /** What the list holds, for screen readers. */ what?: string }) {
  if (left <= 0) return null
  return <div className="show-more"><button type="button" className="btn ghost small" disabled={busy} aria-label={`Show ${Math.min(step, left)} more${what ? ' ' + what : ''}`} onClick={onMore}>Show {Math.min(step, left).toLocaleString('en-IN')} more</button>
    <span className="small muted">{left.toLocaleString('en-IN')} left</span></div>
}

/** Draws a long list in pieces. `key` starts again from the top when the search or the sorting changes. */
export function useShown<T>(list: T[], step = 50, key = '', what?: string): [T[], ReactNode] {
  const [at, setAt] = useState({ key, n: step })
  const n = at.key === key ? at.n : step
  return [list.length > n ? list.slice(0, n) : list, <ShowMore key="more" left={list.length - n} step={step} what={what} onMore={() => setAt({ key, n: n + step })} />]
}
