import type { Task } from './types'

type Named = Pick<Task, 'title' | 'projectId'>
/** Titles that more than one project uses ("Project stages") say little on their own. */
export function repeats(tasks: Named[]) {
  const seen = new Map<string, string>(), twice = new Set<string>()
  for (const t of tasks) { const p = seen.get(t.title); if (p && p !== t.projectId) twice.add(t.title); else seen.set(t.title, t.projectId) }
  return twice
}
/** A task's name in a list: when its title repeats, the project comes first and is as easy to see. */
export const TaskName = ({ t, twice }: { t: Pick<Task, 'title' | 'projectName'>; twice?: Set<string> }) => (twice?.has(t.title) ? <>{t.projectName}<i className="t-of">{t.title}</i></> : <>{t.title}</>)
