import { useEffect, useLayoutEffect, useMemo, useRef, useState, type PointerEvent as RPointer } from 'react'
import { Link } from 'react-router-dom'
import { patch } from '../api'
import { Menu, Segmented } from '../controls'
import { canIn, dueLabel, hrs, useAction, useAuth, useData, useDirectory } from '../lib'
import { useCreate } from '../popups'
import { ShowMore } from '../lists'
import { Page } from '../Shell'
import { repeats, TaskName } from '../taskname'
import type { Member, Project, Task } from '../types'
import { closed, columnsOf, foldedAtFirst, moved as look, PriorityMark, StatusDot, statusName } from '../work'
import { usePhone } from '../settings-ui'
import { Avatar, Empty, ErrorState, Icon, Pill } from '../ui'
import { LabelChips, useLabels, useSaveTask } from '../task-parts'
import { byOrder, keyOf, MAX_EACH, putTask, type TaskGroups } from '../tasklist'
import { FilterBar, ProjectMissing, ProjectStrip, useSizes, useTaskFilters, useWorkHeader } from './Tasks'

/** Where the held card would land: `at` counts the other cards of that column above it. */
interface Drag { id: string; w: number; h: number; col: string; at: number }
interface Col { key: string; name: string; group: string; dot?: boolean }
/** Cards of a column to begin with. */
const FIRST = 30

export default function Board() {
  const { query, on, set, params } = useTaskFilters('board')
  const { me } = useAuth()
  const { byId } = useDirectory()
  // Columns are statuses, or the phases of one project. Both work the same way: a card moves by changing that one thing.
  const by = params.get('cols') === 'phase' && params.get('project') ? 'phase' : 'status'
  const { path, ask } = useSizes(`board=true&each=${FIRST}${by === 'phase' ? '&by=phase' : ''}${query ? '&' + query : ''}`)
  const { data, setData, error, reload, loading } = useData<TaskGroups>(`/tasks/groups?${path}`)
  const tasks = useMemo(() => data?.groups.flatMap(g => g.items) ?? null, [data])
  const twice = useMemo(() => repeats(tasks ?? []), [tasks])
  const countOf = (s: string) => data?.groups.find(g => g.key === s)?.count ?? 0
  const put = (t: Task, was: Task) => setData(l => l && putTask(l, t, by, was, undefined, byOrder))
  const { data: projects, reload: reloadProjects } = useData<Project[]>('/projects')
  const { run } = useAction()
  const save = useSaveTask(), labels = useLabels()
  const create = useCreate()
  const { id, project, missing, header } = useWorkHeader('board', projects, data)
  const [drag, setDrag] = useState<Drag | null>(null)
  const board = useRef<HTMLDivElement>(null), ghost = useRef<HTMLDivElement>(null)
  const point = useRef({ x: 0, y: 0, dx: 0, dy: 0 })
  const moved = useRef(false) // a drag just ended, so the click that follows doesn't open the task

  const phases = project?.phases ?? []
  const cols: Col[] = by === 'phase' ? [...phases.map(p => ({ key: p.id, name: p.name, group: '' })), ...(countOf('none') || !phases.length ? [{ key: 'none', name: 'No phase', group: '' }] : [])]
    : columnsOf(project, k => countOf(k) > 0).map((s, _, all) => ({ ...s, dot: true, first: foldedAtFirst(all, s) }))
  const small = usePhone(), kept = `pt:folded:${by === 'phase' ? id : 'status'}`
  const [folds, setFolds] = useState<Record<string, boolean>>(() => { try { return JSON.parse(localStorage.getItem(kept) ?? '{}') } catch { return {} } })
  const isFolded = (c: Col) => !small && (folds[c.key] ?? !!(c as { first?: boolean }).first)
  const fold = (c: Col) => { const n = { ...folds, [c.key]: !isFolded(c) }; setFolds(n); try { localStorage.setItem(kept, JSON.stringify(n)) } catch { /* private window: until the page closes */ } }

  const move = (taskId: string, to: string, at?: number) => {
    const list = tasks ?? [], t = list.find(x => x.id === taskId)
    if (!t) return
    const col = list.filter(x => keyOf(x, by) === to && x.id !== taskId).sort(byOrder)
    const i = Math.min(at ?? col.length, col.length), prev = col[i - 1]?.sortOrder, next = col[i]?.sortOrder
    if (keyOf(t, by) === to && list.filter(x => keyOf(x, by) === to).sort(byOrder).findIndex(x => x.id === taskId) === i) return
    const order = new Map<string, number>()
    if (prev !== undefined && next !== undefined && next <= prev) {
      // Cards that share one place (after an import, say) are spread out, so the moved card stays where it was dropped.
      const tied = col.slice(i).filter(x => x.sortOrder <= prev), after = col[i + tied.length]?.sortOrder ?? prev + 1
      ;[t, ...tied].forEach((x, n, all) => order.set(x.id, prev + ((after - prev) * (n + 1)) / (all.length + 1)))
    } else order.set(t.id, prev === undefined && next === undefined ? 1 : prev === undefined ? next! - 1 : next !== undefined ? (prev + next) / 2 : prev + (countOf(to) - +(keyOf(t, by) === to) > col.length ? .001 : 1)) // more cards below that aren't shown yet: stay right after the last one here
    const same = keyOf(t, by) === to, body = same ? {} : by === 'phase' ? (to === 'none' ? { clearPhase: true } : { phaseId: to }) : { status: to }
    const soon: Task = { ...t, ...(same ? {} : by === 'phase' ? { phaseId: to === 'none' ? null : to } : look(t, to)), sortOrder: order.get(taskId)! }
    setData(l => l && putTask({ ...l, groups: l.groups.map(g => ({ ...g, items: g.items.map(x => ({ ...x, sortOrder: order.get(x.id) ?? x.sortOrder })) })) }, soon, by, t, undefined, byOrder))
    run(async () => {
      try {
        const u = await save(taskId, { ...body, sortOrder: order.get(taskId) })
        put(u, soon)
      } catch (e) { put(t, soon); throw e }
      await Promise.all([...order].filter(([k]) => k !== taskId).map(([k, sortOrder]) => patch(`/tasks/${k}`, { sortOrder }).catch(() => {})))
      if (!same) reloadProjects()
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
      if (col.dataset.status !== at.col || next !== at.at) { at = { ...at, col: col.dataset.status!, at: next }; setDrag(at) }
    }
    // Scrolls the column or the board while the card is held near an edge.
    const roll = () => {
      const { x, y } = point.current, b = board.current?.getBoundingClientRect()
      if (b) { if (x > b.right - 50) board.current!.scrollLeft += 12; else if (x < b.left + 50) board.current!.scrollLeft -= 12 }
      const list = at && board.current?.querySelector<HTMLElement>(`[data-status="${at.col}"] .column-list`), l = list?.getBoundingClientRect()
      if (list && l) { if (y > l.bottom - 40) list.scrollTop += 9; else if (y < l.top + 40) list.scrollTop -= 9 }
      find(); frame = requestAnimationFrame(roll)
    }
    const go = (ev: PointerEvent) => {
      if (!at) {
        if (Math.hypot(ev.clientX - x0, ev.clientY - y0) < 6) return
        moved.current = true
        const col = (tasks ?? []).filter(x => keyOf(x, by) === keyOf(t, by)).sort(byOrder)
        at = { id: t.id, w: box.width, h: box.height, col: keyOf(t, by), at: col.findIndex(x => x.id === t.id) }
        point.current = { x: ev.clientX, y: ev.clientY, dx: x0 - box.left, dy: y0 - box.top }
        document.body.classList.add('dragging'); setDrag(at); frame = requestAnimationFrame(roll)
      }
      point.current.x = ev.clientX; point.current.y = ev.clientY; place()
    }
    const stop = (save: boolean) => {
      cancelAnimationFrame(frame); document.body.classList.remove('dragging')
      window.removeEventListener('pointermove', go); window.removeEventListener('pointerup', up); window.removeEventListener('pointercancel', no); window.removeEventListener('keydown', key, true)
      if (at) { if (save) { find(); move(t.id, at.col, at.at) } setDrag(null); setTimeout(() => { moved.current = false }, 0) }
    }
    const up = (ev: PointerEvent) => { if (at) { point.current.x = ev.clientX; point.current.y = ev.clientY } stop(true) }
    const no = () => stop(false)
    const key = (ev: KeyboardEvent) => { if (ev.key === 'Escape') { ev.stopPropagation(); stop(false) } }
    window.addEventListener('pointermove', go); window.addEventListener('pointerup', up); window.addEventListener('pointercancel', no); window.addEventListener('keydown', key, true)
  }
  useEffect(() => () => document.body.classList.remove('dragging'), [])
  useLayoutEffect(() => { if (drag && ghost.current) ghost.current.style.transform = `translate(${point.current.x - point.current.dx}px, ${point.current.y - point.current.dy}px) rotate(1.5deg)` }, [drag])

  const held = drag && tasks?.find(t => t.id === drag.id)
  const menu = (t: Task) => <Menu className="card-menu" button={<Icon name="more" size={17} />} label={`Move ${t.title}`} items={cols.filter(c => c.key !== keyOf(t, by)).map(c => ({ label: c.name, icon: c.group === 'Done' ? 'check' : 'arrow', onClick: () => move(t.id, c.key) }))} />

  return (
    <Page {...header}>
      {missing ? <ProjectMissing /> : <>
        {id && <ProjectStrip project={project} />}
        <FilterBar projects={projects ?? []} view="board">{phases.length > 0 && <div className="cols-by"><Segmented label="Columns" value={by} onChange={v => set({ cols: v === 'phase' ? v : null })} options={[{ value: 'status', label: 'Status' }, { value: 'phase', label: 'Phase' }]} /></div>}</FilterBar>
        {!tasks && error ? <ErrorState error={error} retry={reload} />
          : tasks?.length === 0 && on.length > 0 ? <Empty title="No tasks match" action={<button type="button" className="btn" onClick={() => set(Object.fromEntries(on.map(k => [k, null])))}>Clear filters</button>}>Nothing here with these filters on.</Empty> : (
            <div ref={board} className={'board' + (id ? ' under-strip' : '')} aria-busy={!tasks || undefined} style={{ '--cols': cols.map(c => (isFolded(c) ? '52px' : 'minmax(216px, 1fr)')).join(' ') } as React.CSSProperties} onClickCapture={e => { if (moved.current) { e.preventDefault(); e.stopPropagation() } }}>
              {cols.map(c => {
                const s = c.key, folded = isFolded(c)
                const all = (tasks ?? []).filter(t => keyOf(t, by) === s).sort(byOrder), items = drag ? all.filter(t => t.id !== drag.id) : all
                const gap = drag?.col === s ? <div key="gap" className="landing" style={{ height: drag.h }} /> : null
                const cards = items.map(t => <article key={t.id} data-card="" className={'task-card' + (t.canEdit ? '' : ' fixed')} onPointerDown={t.canEdit ? e => press(e, t) : undefined}><Card t={t} labels={<LabelChips labels={labels.of(t.labels)} />} who={byId(t.assigneeMemberId)} menu={t.canEdit ? menu(t) : <span className="card-menu" />} showProject={!id} twice={twice} state={by === 'phase'} /></article>)
                if (gap) cards.splice(Math.min(drag!.at, cards.length), 0, gap)
                if (folded) return <section key={s} data-status={s} aria-label={c.name} className={'column folded' + (gap ? ' over' : '')}>
                  <button type="button" aria-expanded={false} aria-label={`Open ${c.name}, ${countOf(s)}`} onClick={() => fold(c)}>{c.dot && <StatusDot of={s} />}<span>{tasks ? countOf(s).toLocaleString('en-IN') : ''}</span><b>{c.name}</b></button></section>
                return (
                  <section key={s} data-status={s} aria-label={c.name} className={'column' + (gap ? ' over' : '')}>
                    <div className="column-head">{c.dot && <StatusDot of={s} />}<h2 title={c.name}>{c.name}</h2><span className="group-n">{tasks ? countOf(s).toLocaleString('en-IN') : ''}</span><button type="button" className="fold-btn" aria-label={`Fold ${c.name}`} title="Fold" onClick={() => fold(c)}><Icon name="left" size={15} /></button></div>
                    <div className="column-list">
                      {!tasks ? [0, 1].map(i => <div key={i} className="task-card wait" />) : cards}
                      {tasks && !drag && all.length > 0 && all.length < MAX_EACH && <ShowMore what={`in ${c.name}`} left={countOf(s) - all.length} step={50} busy={loading} onMore={() => ask(s, all.length + 50)} />}
                      {tasks && all.length === 0 && !gap && <p className="column-none">{c.group === 'Done' ? 'Finished tasks land here' : 'Nothing here'}</p>}
                    </div>
                    {canIn(me, projects?.find(p => p.id === id), 'tasks.create') && <button type="button" className="column-add" aria-label={`Add a task to ${c.name}`} onClick={() => create.task({ projectId: id ?? undefined, ...(by === 'phase' ? { phaseId: s === 'none' ? null : s } : { statusKey: s }), assigneeMemberId: params.get('mine') ? me?.memberId : params.get('assignee') })}><Icon name="plus" size={16} />Add task</button>}
                  </section>
                )
              })}
            </div>)}
      </>}
      {drag && held && <div ref={ghost} className="task-card ghost" aria-hidden="true" style={{ width: drag.w }}><Card t={held} labels={<LabelChips labels={labels.of(held.labels)} />} who={byId(held.assigneeMemberId)} menu={<span className="card-menu" />} showProject={!id} twice={twice} state={by === 'phase'} /></div>}
    </Page>
  )
}

function Card({ t, who, menu, showProject, labels, twice, state }: { t: Task; /** Says its status, where the columns don't. */ state: boolean; twice: Set<string>; labels: React.ReactNode; who?: Member; menu: React.ReactNode; showProject: boolean }) {
  const due = dueLabel(t)
  return <>
    <div className="card-top"><span className="dot-sq" style={{ background: t.projectColor }} aria-hidden="true" /><span className="card-key" title={t.projectName}>{t.key}{showProject && !twice.has(t.title) && ` · ${t.projectName}`}</span>{menu}</div>
    <Link to={`/tasks/${t.id}`} className="card-title" draggable={false}><TaskName t={t} twice={twice} /></Link>
    {t.parentTitle && <span className="part-of"><Icon name="under" size={13} />{t.parentTitle}</span>}{labels}
    <div className="card-foot">
      {!closed(t) && t.dueDate && <Pill tone={due.tone}>{due.text}</Pill>}{!closed(t) && <PriorityMark p={t.priority} />}{state && <span className="card-state"><StatusDot of={t.statusKey} />{statusName(t)}</span>}
      <span className="card-end">{t.fileCount > 0 && <span className="small muted card-files" title={`${t.fileCount} file${t.fileCount === 1 ? '' : 's'}`}><Icon name="clip" size={14} /><span className="sr-only">Files: </span>{t.fileCount}</span>}{t.repeats && <span className="small muted sign" title="Repeats"><Icon name="repeat" size={14} /></span>}{t.subtasksTotal > 0 && <span className="small muted sign" title={`${t.subtasksDone} of ${t.subtasksTotal} sub-tasks done`}><Icon name="under" size={13} />{t.subtasksDone}/{t.subtasksTotal}</span>}{t.checklistTotal > 0 && <span className="small muted">{t.checklistDone}/{t.checklistTotal}</span>}{!!t.loggedHours && <span className="small muted hours">{hrs(t.loggedHours)}</span>}
        {who ? <Avatar name={who.name} color={who.avatarColor} size={28} /> : <span className="no-one" title="No one yet"><Icon name="user" size={13} /></span>}</span>
    </div>
  </>
}
