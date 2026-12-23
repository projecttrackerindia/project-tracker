import { useEffect, useLayoutEffect, useMemo, useRef, useState, type PointerEvent as RPointer } from 'react'
import { Link } from 'react-router-dom'
import { patch } from '../api'
import { Menu } from '../controls'
import { canIn, dueLabel, hrs, STATUS_LABEL, useAction, useAuth, useData, useDirectory } from '../lib'
import { useCreate } from '../popups'
import { ShowMore } from '../lists'
import { Page } from '../Shell'
import { repeats, TaskName } from '../taskname'
import type { Member, Project, Task, TaskStatus } from '../types'
import { Avatar, Empty, ErrorState, Icon, Pill } from '../ui'
import { LabelChips, useLabels, useSaveTask } from '../task-parts'
import { byOrder, MAX_EACH, putTask, type TaskGroups } from '../tasklist'
import { FilterBar, ProjectMissing, ProjectStrip, STATUSES, useSizes, useTaskFilters, useWorkHeader } from './Tasks'

/** Where the held card would land: `at` counts the other cards of that column above it. */
interface Drag { id: string; w: number; h: number; status: TaskStatus; at: number }
/** Cards of a column to begin with. */
const FIRST = 30

export default function Board() {
  const { query, on, set, params } = useTaskFilters('board')
  const { me } = useAuth()
  const { byId } = useDirectory()
  const { path, ask } = useSizes(`board=true&each=${FIRST}${query ? '&' + query : ''}`)
  const { data, setData, error, reload, loading } = useData<TaskGroups>(`/tasks/groups?${path}`)
  const tasks = useMemo(() => data?.groups.flatMap(g => g.items) ?? null, [data])
  const twice = useMemo(() => repeats(tasks ?? []), [tasks])
  const countOf = (s: TaskStatus) => data?.groups.find(g => g.key === s)?.count ?? 0
  const put = (t: Task, was: Task) => setData(l => l && putTask(l, t, 'status', was, undefined, byOrder))
  const { data: projects, reload: reloadProjects } = useData<Project[]>('/projects')
  const { run } = useAction()
  const save = useSaveTask(), labels = useLabels()
  const create = useCreate()
  const { id, project, missing, header } = useWorkHeader('board', projects, data)
  const [drag, setDrag] = useState<Drag | null>(null)
  const board = useRef<HTMLDivElement>(null), ghost = useRef<HTMLDivElement>(null)
  const point = useRef({ x: 0, y: 0, dx: 0, dy: 0 })
  const moved = useRef(false) // a drag just ended, so the click that follows doesn't open the task

  const move = (taskId: string, status: TaskStatus, at?: number) => {
    const list = tasks ?? [], t = list.find(x => x.id === taskId)
    if (!t) return
    const col = list.filter(x => x.status === status && x.id !== taskId).sort(byOrder)
    const i = Math.min(at ?? col.length, col.length), prev = col[i - 1]?.sortOrder, next = col[i]?.sortOrder
    if (t.status === status && list.filter(x => x.status === status).sort(byOrder).findIndex(x => x.id === taskId) === i) return
    const order = new Map<string, number>()
    if (prev !== undefined && next !== undefined && next <= prev) {
      // Cards that share one place (after an import, say) are spread out, so the moved card stays where it was dropped.
      const tied = col.slice(i).filter(x => x.sortOrder <= prev), after = col[i + tied.length]?.sortOrder ?? prev + 1
      ;[t, ...tied].forEach((x, n, all) => order.set(x.id, prev + ((after - prev) * (n + 1)) / (all.length + 1)))
    } else order.set(t.id, prev === undefined && next === undefined ? 1 : prev === undefined ? next! - 1 : next !== undefined ? (prev + next) / 2 : prev + (countOf(status) - +(t.status === status) > col.length ? .001 : 1)) // more cards below that aren't shown yet: stay right after the last one here
    const soon: Task = { ...t, status, sortOrder: order.get(taskId)! }
    setData(l => l && putTask({ ...l, groups: l.groups.map(g => ({ ...g, items: g.items.map(x => ({ ...x, sortOrder: order.get(x.id) ?? x.sortOrder })) })) }, soon, 'status', t, undefined, byOrder))
    run(async () => {
      try {
        const u = await save(taskId, { status, sortOrder: order.get(taskId) })
        put(u, soon)
      } catch (e) { put(t, soon); throw e }
      await Promise.all([...order].filter(([k]) => k !== taskId).map(([k, sortOrder]) => patch(`/tasks/${k}`, { sortOrder }).catch(() => {})))
      if (t.status !== status) reloadProjects()
    })
  }

  /** Mouse only: on touch screens a swipe scrolls, and the card's menu moves it. */
  const press = (e: RPointer<HTMLElement>, t: Task) => {
    if (e.button !== 0 || e.pointerType === 'touch' || (e.target as HTMLElement).closest('button')) return
    const card = e.currentTarget, box = card.getBoundingClientRect(), x0 = e.clientX, y0 = e.clientY
    let at: Drag | null = null, frame = 0
    moved.current = false
    const place = () => { if (ghost.current) ghost.current.style.transform = `translate(${point.current.x - point.current.dx}px, ${point.current.y - point.current.dy}px) rotate(1.5deg)` }
    const find = () => {
      const { x, y } = point.current, cols = [...(board.current?.querySelectorAll<HTMLElement>('[data-status]') ?? [])]
      const col = cols.find(c => { const b = c.getBoundingClientRect(); return x >= b.left - 7 && x < b.right + 7 })
      if (!col || !at) return
      const cards = [...col.querySelectorAll<HTMLElement>('[data-card]')]
      const n = cards.findIndex(c => { const b = c.getBoundingClientRect(); return y < b.top + b.height / 2 }), next = n < 0 ? cards.length : n
      if (col.dataset.status !== at.status || next !== at.at) { at = { ...at, status: col.dataset.status as TaskStatus, at: next }; setDrag(at) }
    }
    // Scrolls the column or the board while the card is held near an edge.
    const roll = () => {
      const { x, y } = point.current, b = board.current?.getBoundingClientRect()
      if (b) { if (x > b.right - 50) board.current!.scrollLeft += 12; else if (x < b.left + 50) board.current!.scrollLeft -= 12 }
      const list = at && board.current?.querySelector<HTMLElement>(`[data-status="${at.status}"] .column-list`), l = list?.getBoundingClientRect()
      if (list && l) { if (y > l.bottom - 40) list.scrollTop += 9; else if (y < l.top + 40) list.scrollTop -= 9 }
      find(); frame = requestAnimationFrame(roll)
    }
    const go = (ev: PointerEvent) => {
      if (!at) {
        if (Math.hypot(ev.clientX - x0, ev.clientY - y0) < 6) return
        moved.current = true
        const col = (tasks ?? []).filter(x => x.status === t.status).sort(byOrder)
        at = { id: t.id, w: box.width, h: box.height, status: t.status, at: col.findIndex(x => x.id === t.id) }
        point.current = { x: ev.clientX, y: ev.clientY, dx: x0 - box.left, dy: y0 - box.top }
        document.body.classList.add('dragging'); setDrag(at); frame = requestAnimationFrame(roll)
      }
      point.current.x = ev.clientX; point.current.y = ev.clientY; place()
    }
    const stop = (save: boolean) => {
      cancelAnimationFrame(frame); document.body.classList.remove('dragging')
      window.removeEventListener('pointermove', go); window.removeEventListener('pointerup', up); window.removeEventListener('pointercancel', no); window.removeEventListener('keydown', key, true)
      if (at) { if (save) { find(); move(t.id, at.status, at.at) } setDrag(null); setTimeout(() => { moved.current = false }, 0) }
    }
    const up = (ev: PointerEvent) => { if (at) { point.current.x = ev.clientX; point.current.y = ev.clientY } stop(true) }
    const no = () => stop(false)
    const key = (ev: KeyboardEvent) => { if (ev.key === 'Escape') { ev.stopPropagation(); stop(false) } }
    window.addEventListener('pointermove', go); window.addEventListener('pointerup', up); window.addEventListener('pointercancel', no); window.addEventListener('keydown', key, true)
  }
  useEffect(() => () => document.body.classList.remove('dragging'), [])
  useLayoutEffect(() => { if (drag && ghost.current) ghost.current.style.transform = `translate(${point.current.x - point.current.dx}px, ${point.current.y - point.current.dy}px) rotate(1.5deg)` }, [drag])

  const held = drag && tasks?.find(t => t.id === drag.id)
  const menu = (t: Task) => <Menu className="card-menu" button={<Icon name="more" size={17} />} label={`Move ${t.title}`} items={STATUSES.filter(s => s !== t.status).map(s => ({ label: STATUS_LABEL[s], icon: s === 'Done' ? 'check' : 'arrow', onClick: () => move(t.id, s) }))} />

  return (
    <Page {...header}>
      {missing ? <ProjectMissing /> : <>
        {id && <ProjectStrip project={project} />}
        <FilterBar projects={projects ?? []} view="board" />
        {!tasks && error ? <ErrorState error={error} retry={reload} />
          : tasks?.length === 0 && on.length > 0 ? <Empty title="No tasks match" action={<button type="button" className="btn" onClick={() => set(Object.fromEntries(on.map(k => [k, null])))}>Clear filters</button>}>Nothing here with these filters on.</Empty> : (
            <div ref={board} className={'board' + (id ? ' under-strip' : '')} aria-busy={!tasks || undefined} onClickCapture={e => { if (moved.current) { e.preventDefault(); e.stopPropagation() } }}>
              {STATUSES.map(s => {
                const all = (tasks ?? []).filter(t => t.status === s).sort(byOrder), items = drag ? all.filter(t => t.id !== drag.id) : all
                const gap = drag?.status === s ? <div key="gap" className="landing" style={{ height: drag.h }} /> : null
                const cards = items.map(t => <article key={t.id} data-card="" className={'task-card' + (t.canEdit ? '' : ' fixed')} onPointerDown={t.canEdit ? e => press(e, t) : undefined}><Card t={t} labels={<LabelChips labels={labels.of(t.labels)} />} who={byId(t.assigneeMemberId)} menu={t.canEdit ? menu(t) : <span className="card-menu" />} showProject={!id} twice={twice} /></article>)
                if (gap) cards.splice(Math.min(drag!.at, cards.length), 0, gap)
                return (
                  <section key={s} data-status={s} aria-label={STATUS_LABEL[s]} className={'column' + (gap ? ' over' : '')}>
                    <div className="column-head"><span className={`st-dot ${s}`} aria-hidden="true" /><h2>{STATUS_LABEL[s]}</h2><span className="group-n">{tasks ? countOf(s).toLocaleString('en-IN') : ''}</span></div>
                    <div className="column-list">
                      {!tasks ? [0, 1].map(i => <div key={i} className="task-card wait" />) : cards}
                      {tasks && !drag && all.length > 0 && all.length < MAX_EACH && <ShowMore what={`in ${STATUS_LABEL[s]}`} left={countOf(s) - all.length} step={50} busy={loading} onMore={() => ask(s, all.length + 50)} />}
                      {tasks && all.length === 0 && !gap && <p className="column-none">{s === 'Done' ? 'Finished tasks land here' : 'Nothing here'}</p>}
                    </div>
                    {canIn(me, projects?.find(p => p.id === id), 'tasks.create') && <button type="button" className="column-add" aria-label={`Add a task to ${STATUS_LABEL[s]}`} onClick={() => create.task({ projectId: id ?? undefined, status: s, assigneeMemberId: params.get('mine') ? me?.memberId : params.get('assignee') })}><Icon name="plus" size={16} />Add task</button>}
                  </section>
                )
              })}
            </div>)}
      </>}
      {drag && held && <div ref={ghost} className="task-card ghost" aria-hidden="true" style={{ width: drag.w }}><Card t={held} labels={<LabelChips labels={labels.of(held.labels)} />} who={byId(held.assigneeMemberId)} menu={<span className="card-menu" />} showProject={!id} twice={twice} /></div>}
    </Page>
  )
}

function Card({ t, who, menu, showProject, labels, twice }: { t: Task; twice: Set<string>; labels: React.ReactNode; who?: Member; menu: React.ReactNode; showProject: boolean }) {
  const due = dueLabel(t)
  return <>
    <div className="card-top"><span className="dot-sq" style={{ background: t.projectColor }} aria-hidden="true" /><span className="card-key" title={t.projectName}>{t.key}{showProject && !twice.has(t.title) && ` · ${t.projectName}`}</span>{menu}</div>
    <Link to={`/tasks/${t.id}`} className="card-title" draggable={false}><TaskName t={t} twice={twice} /></Link>
    {t.parentTitle && <span className="part-of"><Icon name="under" size={13} />{t.parentTitle}</span>}{labels}
    <div className="card-foot">
      {t.status !== 'Done' && t.dueDate && <Pill tone={due.tone}>{due.text}</Pill>}{t.priority === 'High' && t.status !== 'Done' && <Pill tone="outline">High</Pill>}
      <span className="card-end">{t.fileCount > 0 && <span className="small muted card-files" title={`${t.fileCount} file${t.fileCount === 1 ? '' : 's'}`}><Icon name="clip" size={14} /><span className="sr-only">Files: </span>{t.fileCount}</span>}{t.repeats && <span className="small muted sign" title="Repeats"><Icon name="repeat" size={14} /></span>}{t.subtasksTotal > 0 && <span className="small muted sign" title={`${t.subtasksDone} of ${t.subtasksTotal} sub-tasks done`}><Icon name="under" size={13} />{t.subtasksDone}/{t.subtasksTotal}</span>}{t.checklistTotal > 0 && <span className="small muted">{t.checklistDone}/{t.checklistTotal}</span>}{t.loggedHours > 0 && <span className="small muted hours">{hrs(t.loggedHours)}</span>}
        {who ? <Avatar name={who.name} color={who.avatarColor} size={28} /> : <span className="no-one" title="No one yet"><Icon name="user" size={13} /></span>}</span>
    </div>
  </>
}
