import { useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { Popover } from '../controls'
import { fmtDate, todayIso, useDirectory } from '../lib'
import type { Task } from '../types'
import { Avatar, Icon } from '../ui'
import { daysBetween } from './data'

/** Work that runs for weeks, as one count beside the month. The list says whose project it is, how far along it is in time, and when it ends. */
export function Running({ tasks, title }: { tasks: Task[]; title: string }) {
  const btn = useRef<HTMLButtonElement>(null)
  const [open, setOpen] = useState(false)
  const { byId } = useDirectory(), today = todayIso()
  if (!tasks.length) return null
  const name = `${tasks.length} long ${tasks.length === 1 ? 'task' : 'tasks'} running`
  return <>
    <button ref={btn} type="button" className="run-btn" aria-haspopup="dialog" aria-expanded={open} aria-label={`${name}, ${title}`} title="Tasks longer than two weeks" onClick={() => setOpen(o => !o)}>
      <span className="run-dots" aria-hidden="true">{[...new Set(tasks.map(t => t.projectColor))].slice(0, 3).map(c => <i key={c} style={{ background: c }} />)}</span>{tasks.length} running<Icon name="down" size={15} /></button>
    {open && <Popover anchor={btn} onClose={() => setOpen(false)} width={460}><div className="run-list" role="dialog" aria-label={name}>
      <h3>Running now<small>Longer than two weeks. The calendar shows the days they start and are due.</small></h3>
      <ul>{tasks.map(t => { const who = byId(t.assigneeMemberId), gone = Math.max(0, Math.min(100, (daysBetween(t.startDate!, today) / daysBetween(t.startDate!, t.dueDate!)) * 100)); return (
        <li key={t.id}><Link to={`/tasks/${t.id}`} style={{ ['--c' as string]: t.projectColor }}>
          <span className="run-name"><b>{t.projectName}</b><small>{t.title}</small></span>
          <span className="run-time"><span className="run-bar" aria-hidden="true"><i style={{ width: `${gone}%` }} /></span><small className={t.isLate ? 'late' : ''}>{t.isLate ? 'Was due' : 'Due'} {fmtDate(t.dueDate)}</small></span>
          {who ? <Avatar name={who.name} color={who.avatarColor} size={26} /> : <span className="run-none" />}</Link></li>) })}</ul>
    </div></Popover>}
  </>
}
