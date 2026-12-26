import { useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { Link } from 'react-router-dom'
import { post } from '../api'
import { Segmented } from '../controls'
import { ago, fmtDay, iso, todayIso, addDays, useAction, useData } from '../lib'
import { useClearNotes } from '../notify'
import { Page } from '../Shell'
import type { Notification } from '../types'
import { Empty, ErrorState, Icon } from '../ui'

type Group = 'mentions' | 'tasks' | 'time' | 'leave' | 'messages' | 'other'
const LOOK: Record<Group, [string, string]> = { mentions: ['lavender', 'chat'], tasks: ['yellow', 'list'], time: ['mint', 'clock'], leave: ['pink', 'leave'], messages: ['lavender', 'send'], other: ['sand', 'bell'] }
/** Kinds come as "assigned", "approve-timesheet", "leave-declined" and so on; people think in these few groups. */
const groupOf = (kind: string): Group => kind.includes('timesheet') || kind === 'hours' ? 'time' : kind.includes('leave') ? 'leave' : kind === 'message' ? 'messages'
  : kind === 'mention' || kind === 'comment' ? 'mentions' : ['assigned', 'done', 'project'].includes(kind) || kind.startsWith('task') ? 'tasks' : 'other'
const FILTERS = [{ value: 'all', label: 'All' }, { value: 'new', label: 'Unread' }, { value: 'mentions', label: 'Mentions' }, { value: 'tasks', label: 'Tasks' }, { value: 'time', label: 'Timesheets' }, { value: 'leave', label: 'Leave' }, { value: 'messages', label: 'Messages' }]
const NONE: Record<string, [string, string]> = {
  all: ['Nothing here yet', "You'll see mentions, new tasks, approvals and leave updates here."], new: ['All caught up', "You've read everything."],
  mentions: ['No mentions yet', 'When someone writes @ and your name, it shows up here.'], tasks: ['No task updates yet', 'New tasks for you and finished work show up here.'],
  time: ['No timesheet updates yet', 'Reminders and approvals show up here.'], leave: ['No leave updates yet', 'Requests and decisions show up here.'], messages: ['No message alerts yet', 'New direct messages and calls show up here.'],
}

export default function Notifications() {
  const [params, setParams] = useSearchParams()
  const asked = params.get('show') ?? 'all', show = FILTERS.some(f => f.value === asked) ? asked : 'all'
  // Longer lists ask for more of the same, so a refresh never drops what was already shown.
  const [size, setSize] = useState({ show, n: 100 })
  const n = size.show === show ? size.n : 100, ask = new URLSearchParams({ ...(show !== 'all' ? { group: show } : {}), ...(n > 100 ? { take: String(n) } : {}) })
  const { data, setData, error, reload, loading } = useData<{ unread: number; items: Notification[]; more?: boolean }>('/notifications' + (ask.size ? `?${ask}` : ''))
  const { run, busy } = useAction()
  const told = () => dispatchEvent(new Event('pt:unread'))
  const read = (n: Notification) => {
    if (n.readAt) return
    setData(d => d && { ...d, unread: Math.max(0, d.unread - 1), items: d.items.map(x => (x.id === n.id ? { ...x, readAt: new Date().toISOString() } : x)) })
    post(`/notifications/${n.id}/read`).then(told, () => {}).finally(reload) // a list still on its way may not know about it yet
  }
  const readAll = () => run(async () => { await post('/notifications/read-all'); setData(d => d && { ...d, unread: 0, items: d.items.map(x => ({ ...x, readAt: x.readAt ?? new Date().toISOString() })) }); told() }, 'All marked as read.')

  const wipe = useClearNotes()
  const clear = (n: Notification) => { setData(d => d && { ...d, unread: Math.max(0, d.unread - (n.readAt ? 0 : 1)), items: d.items.filter(x => x.id !== n.id) }); void wipe({ id: n.id }, reload) }
  const clearAll = () => { setData(d => d && { ...d, items: [], unread: show === 'all' || show === 'new' ? 0 : d.unread }); void wipe(show === 'all' ? {} : { group: show }, reload) }
  const items = (data?.items ?? []).filter(n => show === 'all' || (show === 'new' ? !n.readAt : groupOf(n.kind) === show))
  const today = todayIso(), byDay: [string, Notification[]][] = []
  for (const n of items) { const d = iso(new Date(n.createdAt)); if (byDay.at(-1)?.[0] === d) byDay.at(-1)![1].push(n); else byDay.push([d, [n]]) }

  return (
    <Page back={{ to: '/', label: 'Home' }} title={data ? (data.unread ? `${data.unread} new` : 'All caught up') : undefined} subtitle="Mentions, new tasks, approvals and leave."
      actions={<><button className="btn light" disabled={busy || !data?.unread} onClick={readAll}><Icon name="check" />Mark all read</button>
        <button className="btn light" disabled={!items.length} onClick={clearAll}><Icon name="x" />{show === 'all' ? 'Clear all' : 'Clear these'}</button></>}>
      <div className="tm-tools"><Segmented label="Show" value={show} options={FILTERS} onChange={v => setParams(v === 'all' ? {} : { show: v }, { replace: true })} /></div>
      {!data ? error ? <ErrorState error={error} retry={reload} /> : <div className="skeleton" style={{ height: 420 }} role="group" aria-busy="true" aria-label="Loading" />
        : !items.length ? <Empty title={NONE[show][0]} action={show !== 'all' ? <button className="btn ghost" onClick={() => setParams({}, { replace: true })}>Show all</button> : <Link to="/my-work" className="btn">See my work</Link>}>{NONE[show][1]}</Empty>
          : <div className="panel tm-inbox">{byDay.map(([d, list]) => <section key={d} className="tm-group" aria-label={fmtDay(d)}><h3>{d === today ? 'Today' : d === addDays(today, -1) ? 'Yesterday' : fmtDay(d)}</h3>
            <div className="tm-list">{list.map(n => { const [tone, icon] = LOOK[groupOf(n.kind)]; return (
              <div key={n.id} className={'tm-alert' + (n.readAt ? '' : ' new')}>
                <span className={`tile-icon ${tone}`}><Icon name={icon} /></span>
                <span className="tm-name">{n.link ? <Link to={n.link} onClick={() => read(n)}><b>{n.title}</b></Link> : <b>{n.title}</b>}{n.body && <small><span>{n.body}</span></small>}</span>
                <span className="small muted tm-when">{d === today ? ago(n.createdAt) : new Date(n.createdAt).toLocaleTimeString('en-IN', { hour: 'numeric', minute: '2-digit' })}</span>
                <span className="tm-mark">{!n.readAt && <button type="button" aria-label={`Mark as read: ${n.title}`} title="Mark as read" onClick={() => read(n)}><i /></button>}<button type="button" className="bell-x" aria-label={`Clear: ${n.title}`} title="Clear" onClick={() => clear(n)}><Icon name="x" size={16} /></button></span>
              </div>) })}</div></section>)}
            {data.more && (n < 500 ? <div className="show-more"><button type="button" className="btn ghost small" disabled={loading} onClick={() => setSize({ show, n: n + 100 })}>Show older</button></div> : <p className="small muted show-more">Older ones aren't shown here. Pick a kind above to look further back.</p>)}</div>}
    </Page>
  )
}
