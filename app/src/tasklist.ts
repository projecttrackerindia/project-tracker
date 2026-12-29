import { addDays, todayIso } from './lib'
import type { Task } from './types'
import { closed, statuses } from './work'

/* The task list and the board arrive in groups: how many there are in each, and the first of them. */
export interface TaskGroup { key: string; name: string | null; color: string | null; count: number; items: Task[] }
export interface TaskGroups { total: number; open: number; late: number; groups: TaskGroup[] }
/** The most rows the server sends of one group. */
export const MAX_EACH = 500

/** Soonest first, undated last; finished work with the newest on top. */
export const inOrder = (a: Task, b: Task) => a.status === 'Done' && b.status === 'Done'
  ? (b.completedAt ?? '').localeCompare(a.completedAt ?? '')
  : +closed(a) - +closed(b) || (a.dueDate ?? '9999').localeCompare(b.dueDate ?? '9999') || a.sortOrder - b.sortOrder
export const byOrder = (a: Task, b: Task) => a.sortOrder - b.sortOrder

const DUE = ['late', 'today', 'week', 'later', 'undated', 'waiting', 'Done']
export function keyOf(t: Task, by: string) {
  if (by === 'person') return t.assigneeMemberId ?? 'none'
  if (by === 'project') return t.projectId
  if (by === 'phase') return t.phaseId ?? 'none'
  if (by !== 'due') return t.statusKey
  if (closed(t)) return 'Done'
  if (t.status === 'Waiting') return 'waiting'
  const today = todayIso()
  return !t.dueDate ? 'undated' : t.dueDate < today ? 'late' : t.dueDate === today ? 'today' : t.dueDate <= addDays(today, 7) ? 'week' : 'later'
}

/** Puts a new or changed task where it belongs, so the page is right before the server is asked again. `was` is the task before the change. */
export function putTask(data: TaskGroups, t: Task, by: string, was?: Task, name?: (id: string) => string, order = inOrder): TaskGroups {
  const key = keyOf(t, by), from = was && keyOf(was, by)
  const groups = data.groups.map(g => {
    const had = g.items.some(x => x.id === t.id), items = had ? g.items.filter(x => x.id !== t.id) : g.items
    const count = g.count - +(g.key === from) + +(g.key === key)
    return g.key !== key ? (had || count !== g.count ? { ...g, items, count } : g)
      : { ...g, count, items: g.items.length || g.count === 0 ? [...items, t].sort(order) : items } // a folded group only counts it
  })
  if (!groups.some(g => g.key === key)) {
    groups.push({ key, count: 1, items: [t], name: by === 'project' ? t.projectName : by === 'person' ? (t.assigneeMemberId ? name?.(t.assigneeMemberId) ?? '' : 'No one yet') : null, color: by === 'project' ? t.projectColor : null })
    const rank = by === 'due' ? DUE : statuses().map(s => s.key)
    groups.sort((a, b) => by === 'project' || by === 'person' ? +(a.key === 'none') - +(b.key === 'none') || (a.name ?? '').localeCompare(b.name ?? '') : rank.indexOf(a.key) - rank.indexOf(b.key))
  }
  const open = (x?: Task) => +(!!x && !closed(x)), late = (x?: Task) => +(!!x && !closed(x) && x.isLate)
  return { groups: groups.filter(g => g.count > 0 || g.key === key), total: data.total + +!was, open: data.open + open(t) - open(was), late: data.late + late(t) - late(was) }
}
