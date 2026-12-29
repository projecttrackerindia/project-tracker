import { daysBetween } from './calendar/data'
import { fmtDate, iso, todayIso } from './lib'

interface Stage { name: string; from: string; to: string; person: string }
/** Imported plans write a step as "Design (1 Oct 2026 to 24 Oct 2026), Name". */
const SHAPE = /^(.+?) \((\d{1,2} [A-Z][a-z]{2} \d{4}) to (\d{1,2} [A-Z][a-z]{2} \d{4})\)(?:, (.+))?$/
function read(text: string): Stage | null {
  const m = SHAPE.exec(text); if (!m) return null
  const [from, to] = [m[2], m[3]].map(d => new Date(d))
  return Number.isNaN(+from) || Number.isNaN(+to) || to < from ? null : { name: m[1], from: iso(from), to: iso(to), person: m[4] ?? '' }
}
/** The steps of a checklist as a plan over time, when most of them carry dates. */
export function planOf(steps: { id: string; text: string }[]) {
  const by = new Map(steps.flatMap(s => { const x = read(s.text); return x ? [[s.id, x] as const] : [] }))
  if (by.size < 2 || by.size * 2 < steps.length) return null
  const all = [...by.values()]
  return { by, from: all.reduce((a, s) => (s.from < a ? s.from : a), all[0].from), to: all.reduce((a, s) => (s.to > a ? s.to : a), all[0].to) }
}
/** One step: its name, who and when, and where it sits in the whole plan. The thin mark is today. */
export function StageLine({ id, text, done, plan }: { id: string; text: string; done: boolean; plan: ReturnType<typeof planOf> }) {
  const s = plan?.by.get(id)
  if (!plan || !s) return <span>{text}</span>
  const today = todayIso(), all = daysBetween(plan.from, plan.to) + 1, at = (d: string) => (daysBetween(plan.from, d) / all) * 100
  const state = done ? 'done' : s.to < today ? 'late' : s.from <= today ? 'now' : ''
  return <span className={`stage ${state}`}>
    <span className="stage-text"><b>{s.name}</b><small>{fmtDate(s.from)} – {fmtDate(s.to)}{s.person && ` · ${s.person}`}</small></span>
    <span className="stage-track" aria-hidden="true"><i style={{ left: `${at(s.from)}%`, width: `${Math.max(2, ((daysBetween(s.from, s.to) + 1) / all) * 100)}%` }} />
      {today >= plan.from && today <= plan.to && <u style={{ left: `${at(today)}%` }} />}</span>
    <em>{state === 'late' ? 'Late' : state === 'now' ? 'Now' : ''}</em>
  </span>
}
