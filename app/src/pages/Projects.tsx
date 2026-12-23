import { useEffect, useMemo, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { post } from '../api'
import { Segmented, Select } from '../controls'
import { changed, can, useAction, useAuth, useData, useDirectory } from '../lib'
import { useCreate } from '../popups'
import { useShown } from '../lists'
import { Page } from '../Shell'
import type { Project } from '../types'
import { Empty, ErrorState, Icon, Pill } from '../ui'
import { healthOf, Hours, mayManage, ProjectMenu, Team, Timeline } from './Tasks'

type Show = 'all' | 'mine' | 'late' | 'archived'
const SORTS: Record<string, { label: string; by: (a: Project, b: Project) => number }> = {
  name: { label: 'Name', by: (a, b) => a.name.localeCompare(b.name) },
  finish: { label: 'Finish date', by: (a, b) => (a.endDate ?? '9999').localeCompare(b.endDate ?? '9999') },
  open: { label: 'Most open tasks', by: (a, b) => b.openTasks - a.openTasks },
  done: { label: 'Most work done', by: (a, b) => b.progress - a.progress },
}
/** Black or white text, whichever reads better on the project's colour. */
const inkOn = (hex: string) => { const n = parseInt(hex.slice(1), 16) || 0xcccccc; return ((n >> 16) * 299 + ((n >> 8) & 255) * 587 + (n & 255) * 114) / 1000 > 140 ? '#111' : '#fff' }

export default function Projects() {
  const [params, setParams] = useSearchParams()
  const { me } = useAuth()
  const create = useCreate()
  const { data, error, reload } = useData<Project[]>('/projects')
  const show = (['mine', 'late', 'archived'].find(x => x === params.get('show')) ?? 'all') as Show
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
      .filter(p => show === 'mine' ? p.leadMemberId === me?.memberId || p.memberIds.includes(me?.memberId ?? '') : show === 'late' ? p.health === 'Late' : true)
      .sort((a, b) => SORTS[sort].by(a, b) || a.name.localeCompare(b.name))
  }, [list, q, show, sort, me?.memberId])
  const [shown, more] = useShown(found, 48, `${show} ${sort} ${q}`, 'projects')
  const late = data?.filter(p => p.health === 'Late').length ?? 0
  const failed = show === 'archived' ? archived.error : error

  return (
    <Page eyebrow="Workspace" title="Projects" subtitle={data ? `${data.length} active · ${late} late` : '\u00a0'}
      actions={can(me, 'projects.create') && <button type="button" className="btn light" onClick={create.project}><Icon name="plus" />New project</button>}>
      <div className="proj-bar">
        <label className="find"><Icon name="search" size={16} /><input value={q} onChange={e => search(e.target.value)} placeholder="Find a project" aria-label="Find a project" />
          {q && <button type="button" aria-label="Clear search" onClick={() => search('')}><Icon name="x" size={14} /></button>}</label>
        <Segmented<Show> label="Show" value={show} onChange={v => set('show', v === 'all' ? null : v)} options={[{ value: 'all', label: 'All' }, { value: 'mine', label: 'Mine' }, { value: 'late', label: 'Late' }, { value: 'archived', label: 'Archived' }]} />
        <span className="proj-bar-end">
          <Select small label="Sort by" align="end" className="sort-by" value={sort} onChange={v => set('sort', v === 'name' ? null : v)} options={Object.entries(SORTS).map(([value, s]) => ({ value, label: s.label }))} />
          <Segmented label="View" value={view} onChange={v => set('view', v === 'cards' ? null : v)} options={[{ value: 'cards', label: 'Cards', icon: 'board' }, { value: 'list', label: 'List', icon: 'list' }]} />
        </span>
      </div>
      {!list ? (failed ? <ErrorState error={failed} retry={show === 'archived' ? archived.reload : reload} /> : <div className={view === 'list' ? 'proj-list' : 'proj-grid'} aria-busy="true" aria-label="Loading">{[0, 1, 2, 3].map(i => <div key={i} className={`skeleton ${view === 'list' ? 'proj-row' : 'proj-card'}`} />)}</div>)
        : shown.length === 0 ? <None show={show} q={q} any={!!data?.length} onClear={() => { setQ(''); setParams({}, { replace: true }) }} />
          : view === 'list' ? <ul className="proj-list">{shown.map(p => <Item key={p.id} p={p} row archived={show === 'archived'} />)}</ul>
            : <ul className="proj-grid">{shown.map(p => <Item key={p.id} p={p} archived={show === 'archived'} />)}</ul>}
      {more}
    </Page>
  )
}

function Item({ p, row, archived }: { p: Project; row?: boolean; archived: boolean }) {
  const { byId } = useDirectory()
  const { me } = useAuth()
  const { run, busy } = useAction()
  const lead = byId(p.leadMemberId), health = archived ? { text: 'Archived', tone: 'sand' } : healthOf(p)
  const action = !archived ? <ProjectMenu project={p} /> : mayManage(p, me) && <button type="button" className="btn small ghost" disabled={busy}
    onClick={() => run(async () => { await post(`/projects/${p.id}/archive?restore=true`); changed() }, `${p.name} is back.`)}>Restore</button>
  const head = <div className="proj-name">
    <span className="proj-mark" aria-hidden="true" style={{ background: p.color, color: inkOn(p.color) }}>{p.name.trim().charAt(0).toUpperCase()}</span>
    <div><h2>{archived ? p.name : <Link to={`/tasks?project=${p.id}`} title={p.name}>{p.name}</Link>}</h2><span className="small muted">{p.key}{lead && ` · ${lead.name}`}{p.visibility === 'Team' && ' · Team only'}</span></div>
  </div>
  const pill = <Pill tone={health.tone}>{health.text}</Pill>
  const counts = <span className="proj-counts"><b>{p.openTasks}</b> open<i />  <b>{p.doneTasks}</b> done</span>
  return row
    ? <li className="proj-row">{head}<span className="proj-pill">{pill}</span><Timeline p={p} /><Hours p={p} />{counts}<Team p={p} max={4} /><span className="proj-act">{action}</span></li>
    : <li className="proj-card"><div className="proj-top">{head}<span className="proj-act">{action}</span></div>
      <p className="proj-goal">{p.goal || <span className="muted">No goal written yet</span>}</p>
      <Timeline p={p} /><Hours p={p} />
      <div className="proj-foot"><Team p={p} max={5} />{counts}{pill}</div></li>
}

function None({ show, q, any, onClear }: { show: Show; q: string; any: boolean; onClear: () => void }) {
  const { me } = useAuth()
  const create = useCreate()
  const all = <button type="button" className="btn" onClick={onClear}>Show all projects</button>
  if (q.trim()) return <Empty title="No project matches" action={all}>Nothing is called “{q.trim()}” here.</Empty>
  if (show === 'archived') return <Empty title="Nothing archived" action={all}>Archived projects keep their tasks and hours, and can be brought back from here.</Empty>
  if (show === 'late' && any) return <Empty title="Nothing is late" action={all}>Every project is inside its dates.</Empty>
  if (show === 'mine' && any) return <Empty title="You aren't in a project yet" action={all}>Ask a project's lead to add you to its team.</Empty>
  return can(me, 'projects.create')
    ? <Empty title="Create your first project" action={<div className="chips"><button type="button" className="btn" onClick={create.project}><Icon name="plus" />New project</button><Link to="/welcome" className="btn ghost">Set up with a sample</Link></div>}>A project holds its tasks, dates, hours and team chat in one place.</Empty>
    : <Empty title="No projects yet">Ask a lead or admin to create one and add you to it.</Empty>
}
