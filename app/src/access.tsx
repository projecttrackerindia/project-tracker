import { Link } from 'react-router-dom'
import { firstName, useData, useDirectory } from './lib'
import type { Role } from './types'
import { Icon } from './ui'

/* What roles mean, in the words used everywhere, and what one person can do. */

const RANK: Record<Role, number> = { Guest: 0, Member: 1, Lead: 2, Admin: 3, Owner: 4 }
/** Is the first role higher than the second? Nobody can change someone above them. */
export const above = (a: Role, b: Role | undefined) => RANK[a] > (b ? RANK[b] : -1)
export const ROLE_MEANS: Record<Role, string> = {
  Owner: 'Can do everything, and decides what admins can do', Admin: 'Runs the workspace: people, settings and every project', Lead: "Creates projects and looks after everyone's tasks",
  Member: 'Works on tasks, logs time and asks for time off', Guest: 'From outside. Sees only the projects they are added to',
}
/** The roles this person may give: up to their own, and ownership only by handing over. */
export const roleOptions = (mine: Role | undefined) => (['Guest', 'Member', 'Lead', 'Admin'] as Role[]).filter(r => !above(r, mine)).map(r => ({ value: r as string, label: r as string, hint: ROLE_MEANS[r] }))

interface Access {
  role: Role; meaning: string; manages: string[]; direct: number; standsInFor: string[]; leads: { id: string; name: string }[]
  can: { key: string; label: string; on: boolean }[]; managersSeeHours: boolean; managersEditTeam: boolean
}
/** Whom someone manages and what they can do, with the reason. For the person's card and the edit popup. */
export function AccessCard({ id }: { id: string }) {
  const { data: a } = useData<Access>(`/members/${id}/access`)
  const { byId } = useDirectory()
  if (!a) return <div className="access skeleton" aria-busy="true" aria-label="Loading" />
  const names = (ids: string[]) => ids.map(x => firstName(byId(x)?.name)).filter(Boolean).sort()
  const list = (n: string[]) => (n.length > 4 ? `${n.slice(0, 3).join(', ')} and ${n.length - 3} more` : n.join(', ').replace(/, ([^,]*)$/, ' and $1'))
  const on = a.can.filter(c => c.on), off = a.can.filter(c => !c.on)
  return <section className="access" aria-label="What they can do">
    {a.manages.length > 0 && <p><Icon name="org" size={16} /><span><b>Manages {list(names(a.manages))}.</b> Approves their timesheets and time off{a.managersSeeHours && ', and sees their hours'}{a.managersEditTeam && '. Can change their title and weekly hours'}.</span></p>}
    {a.standsInFor.length > 0 && <p><Icon name="user" size={16} /><span>Stands in for {list(names(a.standsInFor))} while they are away.</span></p>}
    {a.leads.length > 0 && <p><Icon name="folder" size={16} /><span>Leads {a.leads.slice(0, 3).map((p, i) => <span key={p.id}>{i > 0 && ', '}<Link to={`/tasks?project=${p.id}`}>{p.name}</Link></span>)}{a.leads.length > 3 && ` and ${a.leads.length - 3} more`}, and can always run {a.leads.length === 1 ? 'it' : 'them'}.</span></p>}
    <p><Icon name="check" size={16} /><span>{on.length === a.can.length ? <b>Can do everything.</b> : on.length ? <><b>Can:</b> {on.map(c => c.label.toLowerCase()).join(', ')}.</> : 'Works on their own tasks and hours.'}</span></p>
    {off.length > 0 && <p className="muted"><Icon name="lock" size={16} /><span><b>Can't:</b> {off.map(c => c.label.toLowerCase()).join(', ')}.</span></p>}
  </section>
}
