import { useState } from 'react'
import { Link } from 'react-router-dom'
import { patch } from '../api'
import { Page } from '../Shell'
import { dueLabel, hrs, STATUS_LABEL, useAction, useData, useDirectory } from '../lib'
import type { Project, Task, TaskStatus } from '../types'
import { Avatar, ErrorState, Icon, Loading, Pill } from '../ui'
import { FilterBar, STATUSES, useTaskFilters } from './Tasks'

export default function Board() {
  const { query, params } = useTaskFilters()
  const { byId } = useDirectory()
  const { data: tasks, setData, error, loading, reload } = useData<Task[]>(`/tasks?${query}`)
  const { data: projects } = useData<Project[]>('/projects')
  const [dragId, setDragId] = useState<string | null>(null)
  const [over, setOver] = useState<TaskStatus | null>(null)
  const { run } = useAction()
  const project = projects?.find(p => p.id === params.get('project'))

  const move = (taskId: string, status: TaskStatus, beforeId?: string) => {
    const list = tasks ?? []
    const t = list.find(x => x.id === taskId)
    if (!t) return
    const col = list.filter(x => x.status === status && x.id !== taskId).sort((a, b) => a.sortOrder - b.sortOrder)
    const idx = beforeId ? col.findIndex(x => x.id === beforeId) : col.length
    const prev = col[idx - 1]?.sortOrder, next = col[idx]?.sortOrder
    const sortOrder = prev === undefined && next === undefined ? 1 : prev === undefined ? next! - 1 : next === undefined ? prev + 1 : (prev + next) / 2
    if (t.status === status && t.sortOrder === sortOrder) return
    const before = list
    setData(list.map(x => (x.id === taskId ? { ...x, status, sortOrder } : x)))
    run(async () => {
      try { const u = await patch<Task>(`/tasks/${taskId}`, { status, sortOrder }); setData(l => l?.map(x => (x.id === taskId ? u : x)) ?? null) }
      catch (e) { setData(before); throw e }
    })
  }

  return (
    <Page eyebrow={project ? `${project.key} · Board` : 'Board'} title={project ? project.name : 'Board'} compact
      subtitle={<><span className="hide-phone">Drag cards between columns to update them.</span><span className="phone-only">Swipe sideways for more columns. Use the menu on a card to move it.</span></>}
      actions={<Link to={`/tasks/new${project ? `?project=${project.id}` : ''}`} className="btn light"><Icon name="plus" />New task</Link>}>
      <FilterBar projects={projects ?? []} view="board" />
      {loading && !tasks ? <Loading /> : error ? <ErrorState error={error} retry={reload} /> : (
        <div className="board">
          {STATUSES.map(s => {
            const items = (tasks ?? []).filter(t => t.status === s).sort((a, b) => a.sortOrder - b.sortOrder)
            return (
              <section key={s} aria-label={STATUS_LABEL[s]} className={'column' + (over === s ? ' drop' : '')}
                onDragOver={e => { e.preventDefault(); setOver(s) }} onDragLeave={() => setOver(o => (o === s ? null : o))}
                onDrop={e => { e.preventDefault(); setOver(null); if (dragId) move(dragId, s); setDragId(null) }}>
                <div className="spread" style={{ padding: '4px 6px' }}>
                  <h2 style={{ fontSize: 17 }}>{STATUS_LABEL[s]}</h2><span className="pill outline">{items.length}</span>
                </div>
                {items.length === 0 && <p className="small muted" style={{ margin: '8px 6px' }}>Drop tasks here</p>}
                {items.map(t => {
                  const due = dueLabel(t); const who = byId(t.assigneeMemberId)
                  return (
                    <article key={t.id} className="task-card" draggable style={{ borderLeftColor: t.projectColor, opacity: dragId === t.id ? 0.4 : 1 }}
                      onDragStart={e => { setDragId(t.id); e.dataTransfer.effectAllowed = 'move' }} onDragEnd={() => setDragId(null)}
                      onDragOver={e => e.preventDefault()}
                      onDrop={e => { e.preventDefault(); e.stopPropagation(); setOver(null); if (dragId && dragId !== t.id) move(dragId, s, t.id); setDragId(null) }}>
                      <div className="spread"><span className="small muted">{t.key}</span>{t.priority === 'High' && <Pill tone="coral">High</Pill>}</div>
                      <Link to={`/tasks/${t.id}`} style={{ fontWeight: 600, textDecoration: 'none' }}>{t.title}</Link>
                      <div className="spread">
                        <Pill tone={due.tone}>{due.text}</Pill>
                        <span style={{ display: 'flex', gap: 8, alignItems: 'center' }}>
                          {t.loggedHours > 0 && <span className="small muted">{hrs(t.loggedHours)}</span>}
                          {who && <Avatar name={who.name} color={who.avatarColor} size={28} />}
                        </span>
                      </div>
                      <select className="select phone-only" style={{ height: 34, fontSize: 13 }} aria-label={`Move ${t.title}`} value={t.status} onChange={e => move(t.id, e.target.value as TaskStatus)}>
                        {STATUSES.map(x => <option key={x} value={x}>{STATUS_LABEL[x]}</option>)}
                      </select>
                    </article>
                  )
                })}
              </section>
            )
          })}
        </div>
      )}
    </Page>
  )
}
