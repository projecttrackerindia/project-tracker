import { useEffect, useMemo, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { post } from '../api'
import { Segmented, Select } from '../controls'
import { changed, can, useAction, useAuth, useData, useDirectory } from '../lib'
import { useCreate } from '../popups'
import { useShown } from '../lists'
import { Page } from '../Shell'
import type { Project } from '../types'
import { Bar, Empty, ErrorState, Icon } from '../ui'
import { h } from '../hours'
import { finished, When } from '../week'
import { mayManage, ProjectMenu, Team } from './Tasks'

type Show = 'all' | 'mine' | Part | 'archived'
const SORTS: Record<string, { label: string; by: (a: Project, b: Project) => number }> = {
  name: { label: 'Name', by: (a, b) => a.name.localeCompare(b.name) },
  finish: { label: 'Finish date', by: (a, b) => (a.endDate ?? '9999').localeCompare(b.endDate ?? '9999') },
  open: { label: 'Most open tasks', by: (a, b) => b.openTasks - a.openTasks },
  done: { label: 'Most work done', by: (a, b) => b.progress - a.progress },
}
type Part = 'late' | 'active' | 'finished'
const PARTS: [Part, string][] = [['late', 'Late'], ['active', 'Active'], ['finished', 'Finished']]
const ORDER = { late: 0, active: 1, finished: 2 }
const partOf = (p: Project): Part => finished(p) ? 'finished' : p.health === 'Late' ? 'late' : 'active'

export default function Projects() {
  const [params, setParams] = useSearchParams()
  const { me } = useAuth()
  const { data, error, reload } = useData<Project[]>('/projects')
  const show = (['mine', 'late', 'active', 'finished', 'archived'].find(x => x === params.get('show')) ?? 'all') as Show
  const archived = useData<Project[]>(show === 'archived' ? '/projects?archived=true' : null)
  const view = params.get('view') === 'list' ? 'list' : 'cards', sort = SORTS[params.get('sort') ?? ''] ? params.get('sort')! : 'name'
  const [q, setQ] = useState(params.get('q') ?? '')
  const asked = params.get('q') ?? ''
  useEffect(() => { setQ(old => (old.trim() === asked ? old : asked)) }, [asked]) // from the search in the header, or Back
  const set = (k: string, v: string | null) => setParams(o => { const p = new URLSearchParams(o); if (v) p.set(k, v); else p.delete(k); return p }, { replace: true })
  const search = (v: string) => { setQ(v); set('q', v.trim() || null) }
  const list = show === 'archived' ? archived.data : data
  const found = useMemo(() => {
    const s = q.trim().toLowerCase()
    return (list ?? []).filter(p => s.split(/\s+/).every(w => `${p.name} ${p.key} ${p.goal}`.toLowerCase().includes(w)))
      .filter(p => show === 'mine' ? p.leadMemberId === me?.memberId || p.memberIds.includes(me?.memberId ?? '') : show === 'late' || show === 'active' || show === 'finished' ? partOf(p) === show : true)
      // Late first, finished last; the chosen order counts inside each part.
      .sort((a, b) => (show === 'archived' ? 0 : ORDER[partOf(a)] - ORDER[partOf(b)]) || SORTS[sort].by(a, b) || a.name.localeCompare(b.name))
  }, [list, q, show, sort, me?.memberId])
  const [shown, more] = useShown(found, 48, `${show} ${sort} ${q}`, 'projects')
  const count = (part: Part, l = found) => l.filter(p => partOf(p) === part).length
  // The numbers in the header choose a group; pressing the chosen one again shows all.
  const facts = PARTS.map(([part, label]) => ({ label, value: data ? count(part, data) : undefined, on: show === part, alarm: part === 'late', onClick: () => set('show', show === part ? null : part) }))
  const only = PARTS.filter(([k]) => count(k)).length === 1
  // Finished projects stay folded until asked for, or until a search finds one.
  const unfolded = params.get('finished') === '1' || !!q.trim() || only
  const failed = show === 'archived' ? archived.error : error

  return (
    <Page title="Projects" facts={facts}>
      <div className="proj-bar">
        <label className="find"><Icon name="search" size={16} /><input value={q} onChange={e => search(e.target.value)} placeholder="Find a project" aria-label="Find a project" />
          {q && <button type="button" aria-label="Clear search" onClick={() => search('')}><Icon name="x" size={14} /></button>}</label>
        <Segmented<Show> label="Show" value={show} onChange={v => set('show', v === 'all' ? null : v)} options={[{ value: 'all', label: 'All' }, { value: 'mine', label: 'Mine' }, { value: 'archived', label: 'Archived' }]} />
        <span className="proj-bar-end">
          <Select small label="Sort by" align="end" className="sort-by" value={sort} onChange={v => set('sort', v === 'name' ? null : v)} options={Object.entries(SORTS).map(([value, s]) => ({ value, label: s.label }))} />
          <Segmented label="View" value={view} onChange={v => set('view', v === 'cards' ? null : v)} options={[{ value: 'cards', label: 'Cards', icon: 'board' }, { value: 'list', label: 'List', icon: 'list' }]} />
        </span>
      </div>
      {!list ? (failed ? <ErrorState error={failed} retry={show === 'archived' ? archived.reload : reload} /> : <div className={view === 'list' ? 'proj-list' : 'proj-grid'} aria-busy="true" aria-label="Loading">{[0, 1, 2, 3].map(i => <div key={i} className={`skeleton ${view === 'list' ? 'proj-row' : 'proj-card'}`} />)}</div>)
        : shown.length === 0 ? <None show={show} q={q} any={!!data?.length} onClear={() => { setQ(''); setParams({}, { replace: true }) }} />
          : show === 'archived' || only ? <Items list={shown} row={view === 'list'} archived={show === 'archived'} />
            : PARTS.map(([part, name]) => { const list = shown.filter(p => partOf(p) === part), folds = part === 'finished', open = !folds || unfolded; return count(part) > 0 && (folds || list.length > 0) && (
              <section key={part} className="proj-group" aria-label={`${name} projects`}>
                <h2>{folds && !q.trim() ? <button type="button" aria-expanded={open} onClick={() => set('finished', open ? null : '1')}><Icon name="right" size={16} />{name}<span>{count(part)}</span></button> : <>{name}<span>{count(part)}</span></>}</h2>
                {open && list.length > 0 && <Items list={list} row={view === 'list'} />}
              </section>) })}
      {(unfolded || shown.some(p => partOf(p) !== 'finished')) && more}
    </Page>
  )
}

const Items = ({ list, row, archived = false }: { list: Project[]; row: boolean; archived?: boolean }) => <ul className={row ? 'proj-list' : 'proj-grid'}>{list.map(p => <Item key={p.id} p={p} row={row} archived={archived} />)}</ul>

/** Only what exists is shown: no hours line without hours, no dates without dates. */
function Item({ p, row, archived }: { p: Project; row: boolean; archived: boolean }) {
  const { byId } = useDirectory()
  const { me } = useAuth()
  const { run, busy } = useAction()
  const lead = byId(p.leadMemberId), tasks = p.openTasks + p.doneTasks, over = !!p.hoursBudget && p.loggedHours !== null && p.loggedHours > p.hoursBudget
  const action = !archived ? <ProjectMenu project={p} /> : mayManage(p, me) && <button type="button" className="btn small ghost" disabled={busy}
    onClick={() => run(async () => { await post(`/projects/${p.id}/archive?restore=true`); changed() }, `${p.name} is back.`)}>Restore</button>
  const who = <span className="small muted">{lead ? lead.name : 'No lead yet'}{p.visibility === 'Team' && ' · Team only'}</span>
  const head = <div className="proj-name"><i aria-hidden="true" style={{ background: p.color }} />
    <div><h3 title={p.goal || p.name}>{archived ? p.name : <Link to={`/tasks?project=${p.id}`}>{p.name}</Link>}</h3>{row && who}</div>
  </div>
  const others = p.memberIds.some(m => m !== p.leadMemberId) // the lead alone is already named under the title
  const hours = p.loggedHours !== null && (p.loggedHours > 0 || !!p.hoursBudget) && <span className={over ? 'when-late' : p.budgetWarning ? 'when-soon' : ''}>{h(p.loggedHours)}{p.hoursBudget ? ` of ${h(p.hoursBudget)}` : ' logged'}</span>
  const when = archived ? <span>Archived</span> : <When p={p} />
  if (row) return <li className="proj-row">{head}
    <div className="proj-line">{tasks > 0 ? <><Bar value={p.progress} grey label={`${p.name}: work done`} /><b>{p.progress}%</b></> : <span>No tasks yet</span>}</div>
    <span className="proj-when">{when}</span><span className="proj-open">{p.openTasks > 0 ? `${p.openTasks} open` : hours}</span><span className="proj-people"><Team p={p} max={4} /></span><span className="proj-act">{action}</span></li>
  return <li className="proj-card"><div className="proj-top">{head}<span className="proj-act">{action}</span></div>
    <div className="proj-who">{who}{others && <Team p={p} max={5} />}</div>
    <div className="proj-line">{tasks > 0 && <Bar value={p.progress} grey label={`${p.name}: work done`} />}
      <div><span>{tasks > 0 ? <><b>{p.progress}%</b> · {p.openTasks ? `${p.openTasks} open` : `${p.doneTasks} done`}</> : 'No tasks yet'}{hours && <> · {hours}</>}</span>{when}</div></div></li>
}

function None({ show, q, any, onClear }: { show: Show; q: string; any: boolean; onClear: () => void }) {
  const { me } = useAuth()
  const create = useCreate()
  const all = <button type="button" className="btn" onClick={onClear}>Show all projects</button>
  if (q.trim()) return <Empty title="No project matches" action={all}>Nothing is called “{q.trim()}” here.</Empty>
  if (show === 'archived') return <Empty title="Nothing archived" action={all}>Archived projects keep their tasks and hours, and can be brought back from here.</Empty>
  if (show === 'late' && any) return <Empty title="Nothing is late" action={all}>Every project is inside its dates.</Empty>
  if ((show === 'active' || show === 'finished') && any) return <Empty title={show === 'active' ? 'Nothing is in progress' : 'Nothing is finished yet'} action={all}>{show === 'active' ? 'Every project is late or finished.' : 'A project moves here when its last task is done.'}</Empty>
  if (show === 'mine' && any) return <Empty title="You aren't in a project yet" action={all}>Ask a project's lead to add you to its team.</Empty>
  return can(me, 'projects.create')
    ? <Empty title="Create your first project" action={<div className="chips"><button type="button" className="btn" onClick={create.project}><Icon name="plus" />New project</button><Link to="/welcome" className="btn ghost">Set up with a sample</Link></div>}>A project holds its tasks, dates, hours and team chat in one place.</Empty>
    : <Empty title="No projects yet">Ask a lead or admin to create one and add you to it.</Empty>
}
