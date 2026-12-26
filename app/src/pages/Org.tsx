import { useEffect, useLayoutEffect, useMemo, useRef, useState, type MouseEvent as Drag } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { post, put } from '../api'
import { matches, Select } from '../controls'
import { useShown } from '../lists'
import { Page } from '../Shell'
import { can, isGuest, useAction, useAuth, useData, useDirectory } from '../lib'
import { below, managerOptions, peopleOptions, useParam } from '../settings-ui'
import { Face, PresenceLine } from '../presence'
import { above, AccessCard, ROLE_MEANS } from '../access'
import type { Member, Office, Team } from '../types'
import { Avatar, Empty, Field, Icon, Loading, Modal, Pill } from '../ui'

/** The chart with connecting lines on wide screens, an indented list on phones. Click someone for their details. */
export function OrgChart() {
  const { me } = useAuth()
  const { members, byId, reload } = useDirectory()
  const { data: teams } = useData<Team[]>('/teams')
  const [found, setFound] = useParam('person')
  const [open, setOpen] = useState<string | null>(null)
  const pane = useRef<HTMLDivElement>(null)
  const drag = useRef<{ x: number; left: number; moved: boolean } | null>(null)
  const admin = can(me, 'people.manage')

  const kids = useMemo(() => { const map = new Map<string, Member[]>(); for (const m of members) if (m.reportsToMemberId) map.set(m.reportsToMemberId, [...(map.get(m.reportsToMemberId) ?? []), m]); return map }, [members])
  const tops = members.filter(m => !m.reportsToMemberId || !byId(m.reportsToMemberId))
  // People with nobody above or below them sit under the chart, so it doesn't grow wide with loose cards.
  const inChart = tops.filter(m => kids.has(m.id)), loose = tops.filter(m => !kids.has(m.id))
  const ready = members.length > 0
  // In a big company only the top two rows are open at first.
  const [folds, setClosed] = useState<Set<string> | null>(null)
  const start = useMemo(() => new Set(members.length > 60 ? [...kids.keys()].filter(id => !inChart.some(t => t.id === id)) : []), [members, kids]) // eslint-disable-line react-hooks/exhaustive-deps
  const closed = folds ?? start
  const [q, setQ] = useParam('q')
  const people2 = useMemo(() => matches(members, q, m => `${m.name} ${m.title} ${m.email}`), [members, q])
  const [hits, moreHits] = useShown(people2, 48, q, 'people')
  const [looseShown, moreLoose] = useShown(loose, 48, '', 'people')

  // Start in the middle, where the top of the chart is.
  useLayoutEffect(() => { const p = pane.current; if (p && ready) p.scrollLeft = (p.scrollWidth - p.clientWidth) / 2 }, [ready])
  // Someone picked in the search box or linked from another page: open the branches above them and bring them into view.
  useEffect(() => {
    if (!found || !ready) return
    setClosed(was => { const old = was ?? start, next = new Set(old); let at = byId(found)?.reportsToMemberId, n = 0; while (at && n++ < 50) { next.delete(at); at = byId(at)?.reportsToMemberId ?? null } return next.size === old.size ? was : next })
    const t = setTimeout(() => document.getElementById('org-' + found)?.scrollIntoView({ block: 'center', inline: 'center', behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' }), 80)
    return () => clearTimeout(t)
  }, [found, ready, byId, start])

  const card = (m: Member) => {
    const under = kids.get(m.id)?.length ?? 0, shut = closed.has(m.id)
    return <div id={'org-' + m.id} className={'org-card' + (m.id === found ? ' found' : '')}>
      <button type="button" className="org-person" aria-label={`${m.name}, ${m.title || m.role}`} onClick={() => { if (!drag.current?.moved) setOpen(m.id) }}><Face id={m.id} name={m.name} color={m.avatarColor} size={40} />
        <span className="s-cut"><b className="s-cut" title={m.name}>{m.name}</b><small className="s-cut">{m.status === 'Invited' ? 'Invited' : [m.title || m.role, teams?.find(t => t.id === m.teamId)?.name].filter(Boolean).join(' · ')}</small></span></button>
      {under > 0 && <button type="button" className="org-fold" aria-expanded={!shut} aria-label={`${shut ? 'Show' : 'Hide'} ${under} ${under === 1 ? 'person' : 'people'} under ${m.name}`}
        onClick={() => setClosed(s => { const n = new Set(s ?? start); if (!n.delete(m.id)) n.add(m.id); return n })}>{under}<Icon name="down" size={12} stroke={3} /></button>}
    </div>
  }
  const branch = (m: Member, depth: number) => {
    const list = closed.has(m.id) || depth > 30 ? [] : kids.get(m.id) ?? []
    const stacked = list.length > 3 && list.every(k => !kids.has(k.id))
    return <li key={m.id}>{card(m)}{list.length > 0 && <ul className={stacked ? 'stacked' : ''}>{list.map(k => branch(k, depth + 1))}</ul>}</li>
  }

  const pan = {
    onMouseDown: (e: Drag) => { if (e.button === 0) drag.current = { x: e.clientX, left: pane.current!.scrollLeft, moved: false } },
    onMouseMove: (e: Drag) => { const d = drag.current; if (!d || !(e.buttons & 1)) return; if (Math.abs(e.clientX - d.x) > 5) d.moved = true; if (d.moved) pane.current!.scrollLeft = d.left - (e.clientX - d.x) },
  }
  const person = byId(open)
  if (isGuest(me)) return <Page back={{ to: '/', label: 'Home' }} title="Org chart"><Empty title="The org chart is for the company's own people">As a guest you see the projects you were added to, and the people on them.</Empty></Page>
  return (
    <Page back={admin ? { to: '/settings', label: 'Settings' } : { to: '/', label: 'Home' }} title="Org chart" subtitle="Timesheets and leave go to each person's manager, then their backup if the manager is away.">
      {!ready ? <Loading rows={3} /> : <>
        <div className="org-bar">
          <Select label="Find a person" placeholder="Find a person" search value={byId(found) ? found : ''} onChange={v => setFound(v)} options={peopleOptions(members)} />
          <span className="small muted org-count">{members.length} {members.length === 1 ? 'person' : 'people'}</span>
          {kids.size > 0 && <button type="button" className="btn ghost small" onClick={() => setClosed(closed.size ? new Set() : new Set([...kids.keys()].filter(id => !inChart.some(r => r.id === id))))}>{closed.size ? 'Open all' : 'Close all'}</button>}
        </div>
        {q.trim() ? <section className="org-loose"><div className="spread"><h2>{people2.length ? `${people2.length} ${people2.length === 1 ? 'person matches' : 'people match'} “${q.trim()}”` : `No one matches “${q.trim()}”`}</h2><button type="button" className="btn ghost small" onClick={() => setQ('')}>Back to the chart</button></div>
          <div className="org-grid">{hits.map(m => <div key={m.id}>{card(m)}</div>)}</div>{moreHits}</section> : <>
        {inChart.length > 0 && <div ref={pane} className="org-pane" tabIndex={0} role="region" aria-label="Org chart" {...pan}><ul className="org">{inChart.map(m => branch(m, 0))}</ul></div>}
        {loose.length > 0 && <section className="org-loose"><h2>{inChart.length ? 'Not in the chart yet' : members.length === 1 ? 'Just you so far' : 'Nobody reports to anyone yet'}</h2>
          {members.length === 1 ? <Empty title="Your chart starts here" action={admin && <Link to="/settings/team" className="btn">Invite people</Link>}>Invite your team and choose who each person reports to.</Empty>
            : <><p className="muted s-flat">{admin ? 'Choose someone to set who they report to.' : 'They have no manager and no one reports to them.'}</p><div className="org-grid">{looseShown.map(m => <div key={m.id}>{card(m)}</div>)}</div>{moreLoose}</>}</section>}</>}
      </>}
      {person && <PersonModal key={person.id} m={person} team={teams?.find(t => t.id === person.teamId)?.name} onClose={() => setOpen(null)} onOpen={id => { setOpen(id); setFound(id) }} onSaved={reload} />}
    </Page>
  )
}

function PersonModal({ m, team, onClose, onOpen, onSaved }: { m: Member; team?: string; onClose: () => void; onOpen: (id: string) => void; onSaved: () => void }) {
  const { me } = useAuth()
  const { members, byId } = useDirectory()
  const { data: offices } = useData<Office[]>('/offices')
  const [moving, setMoving] = useState(false)
  const [mgr, setMgr] = useState(m.reportsToMemberId ?? '')
  const [backup, setBackup] = useState(m.backupApproverMemberId ?? '')
  const { run, busy } = useAction()
  const nav = useNavigate()
  const boss = byId(m.reportsToMemberId), second = byId(m.backupApproverMemberId)
  const reports = members.filter(x => x.reportsToMemberId === m.id), all = below(members, m.id).size
  const who = (x?: Member) => x ? <button type="button" className="org-link" onClick={() => onOpen(x.id)}><Avatar name={x.name} color={x.avatarColor} size={24} />{x.name}</button> : <span className="muted">No one</span>

  if (moving) return <Modal title={`${m.name}'s manager`} size="small" onClose={onClose} footer={<><button className="btn ghost" onClick={() => setMoving(false)}>Back</button>
    <button className="btn" disabled={busy} onClick={() => run(async () => { await put(`/members/${m.id}`, { reportsToMemberId: mgr || null, clearManager: !mgr, backupApproverMemberId: backup || null, clearBackupApprover: !backup }); onSaved(); setMoving(false) }, 'Saved.')}>Save</button></>}>
    <Field label="Reports to" hint={all ? `The ${all} ${all === 1 ? 'person' : 'people'} below move along.` : 'Their timesheets and leave go to this person.'}>{id => <Select id={id} value={mgr} onChange={setMgr} options={managerOptions(members, m)} />}</Field>
    <Field label="Backup approver" hint="Approves for this person's team while they're away.">{id => <Select id={id} value={backup} onChange={setBackup} options={peopleOptions(members.filter(x => x.id !== m.id), 'None')} />}</Field>
  </Modal>
  return <Modal title={m.name} size="small" onClose={onClose} footer={<>
    <Link to={`/tasks?assignee=${m.id}`} className="btn ghost">See tasks</Link>
    {can(me, 'people.manage') && !above(m.role, me?.role) ? <button className="btn" onClick={() => setMoving(true)}>Change manager</button>
      : m.id !== me?.memberId && <button className="btn" disabled={busy} onClick={() => run(async () => { const c = await post<{ id: string }>('/conversations/direct', { memberId: m.id }); nav(`/messages?c=${c.id}`) })}>Message</button>}</>}>
    <div className="profile-head"><Face id={m.id} quiet name={m.name} color={m.avatarColor} size={60} /><span className="s-cut"><b className="s-cut">{m.title || m.role}</b><span className="small muted s-cut"><PresenceLine id={m.id} /></span>{m.name !== m.email && <a className="small s-cut" href={`mailto:${m.email}`}>{m.email}</a>}</span>{m.status === 'Invited' && <Pill tone="yellow">Invited</Pill>}</div>
    <dl className="facts">
      <dt>Reports to</dt><dd>{who(boss)}</dd>
      {reports.length > 0 && <><dt>Reports</dt><dd className="org-links">{reports.map(r => <span key={r.id}>{who(r)}</span>)}</dd></>}
      <dt>Backup</dt><dd>{who(second)}</dd>
      <dt>Role</dt><dd>{m.role}<small className="muted role-means">{ROLE_MEANS[m.role]}</small></dd>
      <dt>Team</dt><dd>{team ?? <span className="muted">None</span>}</dd>
      <dt>Office</dt><dd>{offices?.find(o => o.id === m.officeId)?.city ?? <span className="muted">None</span>}</dd>
      <dt>Hours a week</dt><dd>{m.weeklyHours}</dd>
    </dl>
    {(m.id === me?.memberId || can(me, 'people.manage') || below(members, me?.memberId ?? '').has(m.id)) && <AccessCard id={m.id} />}
  </Modal>
}
