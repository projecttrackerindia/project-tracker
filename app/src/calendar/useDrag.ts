import { useCallback, useEffect, useRef, useState, type PointerEvent as RPointer } from 'react'
import { addDays } from '../lib'
import { daysBetween, type Ev } from './data'

const dayAt = (x: number, y: number) => document.elementsFromPoint(x, y).map(e => (e as HTMLElement).dataset?.day).find(Boolean)
export interface Drag { ev: Ev; start: string; due: string; x: number; y: number }
/** Drag a task to another day, or its right edge to change only the due date. Mouse and pen; on touch screens a drag scrolls, so dates change in the task's card. */
export function useDrag(onDrop: (ev: Ev, start: string | null, due: string) => void) {
  const [drag, setDrag] = useState<Drag | null>(null)
  const stop = useRef<() => void>(() => {})
  const drop = useRef(onDrop)
  useEffect(() => { drop.current = onDrop })
  useEffect(() => () => stop.current(), [])
  const begin = useCallback((e: RPointer, ev: Ev, edge = false) => {
    const t = ev.task
    if (!t?.dueDate || !ev.canMove || e.button !== 0 || e.pointerType === 'touch') return
    const grabbed = dayAt(e.clientX, e.clientY), due0 = t.dueDate, x0 = e.clientX, y0 = e.clientY
    if (!grabbed) return
    let now: Drag | null = null
    const move = (m: PointerEvent) => {
      if (!now && Math.hypot(m.clientX - x0, m.clientY - y0) < 5) return
      document.documentElement.classList.add(edge ? 'cal-sizing' : 'cal-dragging')
      const over = dayAt(m.clientX, m.clientY), by = over ? daysBetween(grabbed, over) : now ? daysBetween(due0, now.due) : 0
      let due = addDays(due0, by)
      if (edge && t.startDate && due < t.startDate) due = t.startDate
      now = { ev, due, start: edge ? ev.start : addDays(ev.start, by), x: m.clientX, y: m.clientY }
      setDrag(now)
    }
    const end = () => {
      removeEventListener('pointermove', move); removeEventListener('pointerup', up); removeEventListener('pointercancel', end); removeEventListener('keydown', key, true)
      document.documentElement.classList.remove('cal-sizing', 'cal-dragging')
      setDrag(null); stop.current = () => {}
    }
    const up = () => {
      const last = now; end()
      if (!last) return
      // The click that follows a drag must not open the task.
      const eat = (c: MouseEvent) => { c.stopPropagation(); c.preventDefault() }
      addEventListener('click', eat, { capture: true, once: true }); setTimeout(() => removeEventListener('click', eat, true), 0)
      if (last.due !== due0) drop.current(ev, edge || !t.startDate ? null : addDays(t.startDate, daysBetween(due0, last.due)), last.due)
    }
    const key = (k: KeyboardEvent) => { if (k.key === 'Escape') { k.stopPropagation(); end() } }
    addEventListener('pointermove', move); addEventListener('pointerup', up); addEventListener('pointercancel', end); addEventListener('keydown', key, true)
    stop.current = end
  }, [])
  return { drag, begin }
}
