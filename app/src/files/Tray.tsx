import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { useHub, useMedia } from '../chat/live'
import { useAuth } from '../lib'
import type { FileNews } from '../types'
import { Icon } from '../ui'
import { UpRows } from './parts'
import { cancelAll, close, openFor, placeOf, resumeAll, useUploads } from './store'

let leaving = 0
/** Uploads whose own page isn't open, in a corner of whatever page is. Also passes on news about files from the live connection. */
export default function Tray() {
  const { me } = useAuth()
  const { hub } = useHub()
  const { ups, batches, homes } = useUploads()
  const [folded, setFolded] = useState<boolean | null>(null)
  const phone = useMedia('(max-width: 760px)')
  const id = me?.memberId
  useEffect(() => {
    if (!id) return
    clearTimeout(leaving); void openFor(id)
    return () => { leaving = window.setTimeout(close, 0) }
  }, [id])
  useEffect(() => {
    if (!hub) return
    const tell = (n: FileNews) => { dispatchEvent(new CustomEvent('pt:file', { detail: n })) }
    hub.on('file', tell)
    return () => hub.off('file', tell)
  }, [hub])

  const back = ups.some(u => u.restored)
  const small = folded ?? (phone && !back) // on a phone it starts as one line
  // After a reload everything is offered here, wherever it belongs, because it needs an answer.
  const list = ups.filter(u => u.restored || !homes.has(placeOf(batches.get(u.batch)!.where)))
  if (!list.length) return null
  const all = list.reduce((n, u) => n + u.size, 0), done = list.reduce((n, u) => n + u.sent, 0), pct = Math.floor(done / Math.max(1, all) * 100)
  const stuck = list.filter(u => ['failed', 'blocked'].includes(u.stage)).length, n = `${list.length} file${list.length === 1 ? '' : 's'}`
  const groups = [...new Set(list.map(u => u.batch))].map(k => ({ b: batches.get(k)!, ups: list.filter(u => u.batch === k) }))
  return (
    <section className={'up-tray' + (small ? ' small' : '')} aria-label="Uploads">
      <header><button type="button" className="up-head" aria-expanded={!small} onClick={() => setFolded(!small)}><Icon name="upload" size={17} />
        <b aria-live="polite">{back ? `${n} not finished` : stuck ? `${stuck} need${stuck === 1 ? 's' : ''} a look` : `Uploading ${n}`}</b><span className="small muted">{pct}%</span><Icon name="down" size={16} /></button></header>
      {small ? <span className="up-bar sending"><i style={{ width: `${pct}%` }} /></span> : <div className="up-body">
        {back && <div className="up-ask"><span className="small">The page was closed before {list.length === 1 ? 'it was' : 'they were'} sent.</span><button type="button" className="btn small" onClick={resumeAll}>Continue</button><button type="button" className="btn small ghost" onClick={cancelAll}>Discard</button></div>}
        {groups.map(g => <div key={g.b.key}><Link className="up-to small" to={'task' in g.b.where ? `/tasks/${g.b.where.task}` : `/messages?c=${g.b.where.chat}${g.b.where.thread ? `&t=${g.b.where.thread}` : ''}`}>To {g.b.label}</Link><UpRows ups={g.ups} /></div>)}
      </div>}
    </section>
  )
}
