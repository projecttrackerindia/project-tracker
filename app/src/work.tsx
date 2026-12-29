import type { Option } from './controls'
import type { Priority, Project, Status, Task, TaskStatus, WorkStyle } from './types'
import { Pill } from './ui'

/* The words this workspace uses for its work. They arrive with the signed-in person, so no page shows the built-in names first.
   `status` on a task is its group, which is what late, done and progress go by. `statusKey` is the status people see. */
export const GROUPS: { key: TaskStatus; name: string; about: string }[] = [
  { key: 'ToDo', name: 'To do', about: 'Not started yet.' }, { key: 'InProgress', name: 'In progress', about: 'Someone is working on it. Suggested for hours.' },
  { key: 'InReview', name: 'In review', about: 'Work is done, someone is checking.' }, { key: 'Waiting', name: 'Waiting', about: 'Held up by someone else. Never late, no reminders.' },
  { key: 'Done', name: 'Done', about: 'Finished. Counts in reports.' }, { key: 'Cancelled', name: 'Cancelled', about: 'Closed, but not counted as done. Not on the board.' }]
const COLOR: Record<TaskStatus, string> = { ToDo: '#8F8F88', InProgress: '#7B5FE0', InReview: '#E0A800', Waiting: '#FF8A65', Done: '#1F8A5B', Cancelled: '#2B2B2B' }
export const PRIORITIES: Priority[] = ['Urgent', 'High', 'Normal', 'Low']
/** More columns than this, and the first and the finished ones start folded. */
const WIDE = 5

const builtIn: WorkStyle = { statuses: GROUPS.map(g => ({ key: g.key, name: g.name, color: COLOR[g.key], group: g.key })), priorities: { Urgent: 'Urgent', High: 'High', Normal: 'Normal', Low: 'Low' } }
let style = builtIn
export const setWork = (w: WorkStyle | undefined) => { style = w?.statuses?.length ? w : builtIn }
export const statuses = () => style.statuses

const generic = (group: string) => GROUPS.find(g => g.key === group)?.name ?? group
/** A status somebody added since this page was opened has no name here yet; the server's own name for it is used where there is one. */
export const statusOf = (key: string, name?: string | null): Status => style.statuses.find(s => s.key === key) ?? { key, name: name ?? (generic(key) === key ? 'Another status' : generic(key)), color: COLOR.ToDo, group: (COLOR[key as TaskStatus] ? key : 'ToDo') as TaskStatus }
/** Only the group is known: its one status, or the group's plain name when there are several. */
export const groupName = (group: string) => { const in_ = style.statuses.filter(s => s.group === group); return in_.length === 1 ? in_[0].name : generic(group) }
export const statusName = (t: { status: string; statusKey?: string }) => (t.statusKey ? statusOf(t.statusKey).name : groupName(t.status))
export const priorityName = (p: string) => style.priorities[p as Priority] ?? p
export const closed = (t: { status: string }) => t.status === 'Done' || t.status === 'Cancelled'

/** How a task looks right after it moved there, before the server has answered. */
export function moved(t: Task, key: string): Partial<Task> {
  const group = statusOf(key).group
  return { statusKey: key, status: group, ...(group === 'Done' ? { completedAt: t.completedAt ?? new Date().toISOString() } : { completedAt: null }), ...(['Done', 'Cancelled', 'Waiting'].includes(group) ? { isLate: false } : {}) }
}

export function StatusDot({ of, color }: { /** Key or group. */ of: string; color?: string }) {
  const s = statusOf(of)
  return <span aria-hidden="true" className={`st-dot ${s.group}`} style={{ '--c': color ?? s.color } as React.CSSProperties} />
}
export const statusOptions = (): Option[] => style.statuses.map(s => ({ value: s.key, label: s.name, icon: <StatusDot of={s.key} /> }))
export const priorityOptions = (): Option[] => PRIORITIES.map(p => ({ value: p, label: priorityName(p) }))
/** Only what should stand out is marked: Urgent and High. */
export const PriorityMark = ({ p }: { p: string }) => (p === 'Urgent' ? <Pill tone="urgent">{priorityName(p)}</Pill> : p === 'High' ? <Pill tone="outline">{priorityName(p)}</Pill> : null)

/** The columns of a board: without Cancelled, and without what this project hides unless something is still in it. */
export const columnsOf = (p: Project | undefined, has: (key: string) => boolean) => style.statuses.filter(s => s.group !== 'Cancelled' && (!p?.hiddenStatuses.includes(s.key) || has(s.key)))
export const foldedAtFirst = (list: Status[], s: Status) => list.length > WIDE && (s.group === 'Done' || s === list[0])
