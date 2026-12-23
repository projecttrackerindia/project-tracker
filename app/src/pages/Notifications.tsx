import { useSearchParams } from 'react-router-dom'
import { Link } from 'react-router-dom'
import { post } from '../api'
import { Segmented } from '../controls'
import { ago, fmtDay, iso, todayIso, addDays, useAction, useData } from '../lib'
import { Page } from '../Shell'
import type { Notification } from '../types'
import { Empty, ErrorState, Icon } from '../ui'

type Group = 'mentions' | 'tasks' | 'time' | 'leave' | 'messages' | 'other'
const LOOK: Record<Group, [string, string]> = { mentions: ['lavender', 'chat'], tasks: ['yellow', 'list'], time: ['mint', 'clock'], leave: ['pink', 'leave'], messages: ['lavender', 'send'], other: ['sand', 'bell'] }
/** Kinds come as "assigned", "approve-timesheet", "leave-declined" and so on; people think in these few groups. */
const groupOf = (kind: string): Group => kind.includes('timesheet') ? 'time' : kind.includes('leave') ? 'leave' : kind === 'message' ? 'messages'
  : kind === 'mention' || kind === 'comment' ? 'mentions' : ['assigned', 'done'].includes(kind) || kind.startsWith('task') ? 'tasks' : 'other'
const FILTERS = [{ value: 'all', label: 'All' }, { value: 'new', label: 'Unread' }, { value: 'mentions', label: 'Mentions' }, { value: 'tasks', label: 'Tasks' }, { value: 'time', label: 'Timesheets' }, { value: 'leave', label: 'Leave' }, { value: 'messages', label: 'Messages' }]
const NONE: Record<string, [string, string]> = {
  all: ['Nothing here yet', "You'll see mentions, new tasks, approvals and leave updates here."], new: ['All caught up', "You've read everything."],
  mentions: ['No mentions yet', 'When someone writes @ and your name, it shows up here.'], tasks: ['No task updates yet', 'New tasks for you and finished work show up here.'],
  time: ['No timesheet updates yet', 'Reminders and approvals show up here.'], leave: ['No leave updates yet', 'Requests and decisions show up here.'], messages: ['No message alerts yet', 'New direct messages and calls show up here.'],
}

export default function Notifications() {
  const [params, setParams] = useSearchParams()
  const asked = params.get('show') ?? 'all', show = FILTERS.some(f => f.value === asked) ? asked : 'all'
  const { data, setData, error, reload } = useData<{ unread: number; items: Notification[] }>('/notifications')
  const { run, busy } = useAction()
  const told = () => dispatchEvent(new Event('pt:unread'))
  const read = (n: Notification) => {
    if (n.readAt) return
    setData(d => d && { unread: Math.max(0, d.unread - 1), items: d.items.map(x => (x.id === n.id ? { ...x, readAt: new Date().toISOString() } : x)) })
    post(`/notifications/${n.id}/read`).then(told, reload)
  }
  const readAll = () => run(async () => { await post('/notifications/read-all'); setData(d => d && { unread: 0, items: d.items.map(x => ({ ...x, readAt: x.readAt ?? new Date().toISOString() })) }); told() }, 'All marked as read.')

  const items = (data?.items ?? []).filter(n => show === 'all' || (show === 'new' ? !n.readAt : groupOf(n.kind) === show))
  const today = todayIso(), byDay: [string, Notification[]][] = []
  for (const n of items) { const d = iso(new Date(n.createdAt)); if (byDay.at(-1)?.[0] === d) byDay.at(-1)![1].push(n); else byDay.push([d, [n]]) }

  return (
    <Page back={{ to: '/', label: 'Home' }} title={data ? (data.unread ? `${data.unread} new` : 'All caught up') : undefined} subtitle="Mentions, tasks given to you, approvals and leave."
      actions={data?.unread ? <button className="btn light" disabled={busy} onClick={readAll}><Icon name="check" />Mark all read</button> : undefined}>
      <div className="tm-tools"><Segmented label="Show" value={show} options={FILTERS} onChange={v => setParams(v === 'all' ? {} : { show: v }, { replace: true })} /></div>
      {!data ? error ? <ErrorState error={error} retry={reload} /> : <div className="skeleton" style={{ height: 420 }} role="group" aria-busy="true" aria-label="Loading" />
        : !items.length ? <Empty title={NONE[show][0]} action={show !== 'all' ? <button className="btn ghost" onClick={() => setParams({}, { replace: true })}>Show all</button> : <Link to="/my-work" className="btn">See my work</Link>}>{NONE[show][1]}</Empty>
          : <div className="panel tm-inbox">{byDay.map(([d, list]) => <section key={d} className="tm-group" aria-label={fmtDay(d)}><h3>{d === today ? 'Today' : d === addDays(today, -1) ? 'Yesterday' : fmtDay(d)}</h3>
            <div className="tm-list">{list.map(n => { const [tone, icon] = LOOK[groupOf(n.kind)]; return (
              <div key={n.id} className={'tm-alert' + (n.readAt ? '' : ' new')}>
                <span className={`tile-icon ${tone}`}><Icon name={icon} /></span>
                <span className="tm-name">{n.link ? <Link to={n.link} onClick={() => read(n)}><b>{n.title}</b></Link> : <b>{n.title}</b>}{n.body && <small><span>{n.body}</span></small>}</span>
                <span className="small muted tm-when">{d === today ? ago(n.createdAt) : new Date(n.createdAt).toLocaleTimeString('en-IN', { hour: 'numeric', minute: '2-digit' })}</span>
                <span className="tm-mark">{!n.readAt && <button type="button" aria-label={`Mark as read: ${n.title}`} title="Mark as read" onClick={() => read(n)}><i /></button>}</span>
              </div>) })}</div></section>)}</div>}
    </Page>
  )
}
