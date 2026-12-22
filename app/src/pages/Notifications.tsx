import { useState } from 'react'
import { Link } from 'react-router-dom'
import { post } from '../api'
import { Page } from '../Shell'
import { ago, useAction, useData } from '../lib'
import type { Notification } from '../types'
import { Empty, Icon, Loading } from '../ui'

const FILTERS = [['', 'All'], ['mention', 'Mentions'], ['task', 'Tasks'], ['timesheet', 'Timesheets'], ['leave', 'Leave'], ['message', 'Messages']] as const
const TONE: Record<string, string> = { mention: 'lavender', task: 'yellow', timesheet: 'mint', leave: 'pink', message: 'lavender', comment: 'lavender' }

export default function Notifications() {
  const [kind, setKind] = useState('')
  const { data, setData, loading, reload } = useData<{ unread: number; items: Notification[] }>(`/notifications${kind ? `?kind=${kind}` : ''}`)
  const { run } = useAction()
  const markRead = (n: Notification) => { if (!n.readAt) { post(`/notifications/${n.id}/read`).then(() => dispatchEvent(new Event('pt:unread'))).catch(() => {}); setData(d => d && { unread: Math.max(0, d.unread - 1), items: d.items.map(x => (x.id === n.id ? { ...x, readAt: new Date().toISOString() } : x)) }) } }

  return (
    <Page compact eyebrow="Notifications" title={data?.unread ? `${data.unread} new` : 'All caught up'} subtitle="Mentions, tasks given to you, approvals and leave."
      actions={data?.unread ? <button className="btn light" onClick={() => run(async () => { await post('/notifications/read-all'); reload(); dispatchEvent(new Event('pt:unread')) })}><Icon name="check" />Mark all read</button> : undefined}>
      <div className="chips">{FILTERS.map(([k, l]) => <button key={k} className={'chip' + (kind === k ? ' on' : '')} onClick={() => setKind(k)}>{l}</button>)}</div>
      {loading && !data ? <Loading /> : !data?.items.length ? <Empty title="Nothing here">You'll see mentions, new tasks, approvals and leave updates here.</Empty> : (
        <section className="panel">
          {data.items.map(n => (
            <Link key={n.id} to={n.link || '#'} onClick={() => markRead(n)} className="card" style={{ display: 'flex', gap: 14, alignItems: 'center', opacity: n.readAt ? 0.7 : 1 }}>
              <span className={`tile-icon ${TONE[n.kind.split('.')[0]] ?? 'sand'}`} style={{ flex: 'none' }}><Icon name={n.kind.startsWith('timesheet') ? 'clock' : n.kind.startsWith('leave') ? 'calendar' : n.kind.startsWith('task') ? 'list' : 'chat'} /></span>
              <span style={{ flex: 1, minWidth: 0 }}><b>{n.title}</b>{n.body && <div className="small muted" style={{ overflow: 'hidden', textOverflow: 'ellipsis' }}>{n.body}</div>}</span>
              <span className="small muted" style={{ whiteSpace: 'nowrap' }}>{ago(n.createdAt)}</span>
              {!n.readAt && <span style={{ width: 10, height: 10, borderRadius: '50%', background: 'var(--coral)' }} aria-label="New" />}
            </Link>
          ))}
        </section>
      )}
    </Page>
  )
}
