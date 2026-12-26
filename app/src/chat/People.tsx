import { useEffect, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { del, patch, post, put } from '../api'
import { matches, Menu, Segmented, useConfirm } from '../controls'
import { can, isAdmin, isGuest, useAction, useAuth, useData, useDirectory } from '../lib'
import { useShown } from '../lists'
import { Face, untilWord } from '../presence'
import type { Conversation, Member } from '../types'
import { Field, Icon, Modal } from '../ui'
import { loadMeet, type MeetState } from './calls'
import { useBlock, useBlocked } from '../safety'

/* Who a chat is with: starting one, making a group, and everything about it. */

/** People to tick, with a search box on top. The ones ticked stay in sight above it. */
function PickPeople({ people, picked, onChange }: { people: Member[]; picked: string[]; onChange: (ids: string[]) => void }) {
  const [q, setQ] = useState('')
  const found = matches(people, q, m => `${m.name} ${m.title}`), shown = found.slice(0, 60)
  const flip = (id: string) => onChange(picked.includes(id) ? picked.filter(x => x !== id) : [...picked, id])
  return <>
    <div className="picked" aria-label="Picked">{picked.length ? picked.map(id => { const m = people.find(p => p.id === id); return m && <button key={id} type="button" className="chip small" aria-label={`Remove ${m.name}`} onClick={() => flip(id)}>{m.name}<Icon name="x" size={13} /></button> }) : <span className="small muted">No one picked yet.</span>}</div>
    <label className="chat-find"><Icon name="search" size={17} /><input value={q} placeholder="Search people" aria-label="Search people" onChange={e => setQ(e.target.value)} onKeyDown={e => { if (e.key === 'Enter') { e.preventDefault(); if (q.trim() && shown[0]) { flip(shown[0].id); setQ('') } } }} /></label>
    <div className="people-list">
      {shown.map(m => { const on = picked.includes(m.id); return <button key={m.id} type="button" role="checkbox" aria-checked={on} aria-label={m.name} className={'person-line' + (on ? ' at' : '')} onClick={() => flip(m.id)}><Face id={m.id} name={m.name} color={m.avatarColor} size={38} /><span><b>{m.name}</b><small>{m.title || m.role}</small></span><span className={'pick-dot' + (on ? ' on' : '')} aria-hidden="true">{on && <Icon name="check" size={14} stroke={3} />}</span></button> })}
      {found.length > shown.length && <p className="muted small">{found.length - shown.length} more. Keep typing to narrow them down.</p>}
      {!shown.length && <p className="muted small">{q.trim() ? `No one matches “${q.trim()}”.` : 'Everyone is here already.'}</p>}</div></>
}

/** One person: the chat opens at once. Several: they get a group with a name. */
export function NewMessage({ people, onClose, onPick, onGroup }: { people: Member[]; onClose: () => void; onPick: (id: string) => void; onGroup: (id: string) => void }) {
  const { me } = useAuth()
  const { run, busy } = useAction()
  const [q, setQ] = useState('')
  const [at, setAt] = useState(0)
  const [group, setGroup] = useState<{ title: string; ids: string[] } | null>(null)
  const list = useRef<HTMLDivElement>(null)
  const found = matches(people, q, m => `${m.name} ${m.title}`), shown = found.slice(0, 60)
  useEffect(() => { list.current?.children[at]?.scrollIntoView({ block: 'nearest' }) }, [at])
  if (group) return <Modal title="New group" size="small" guard onClose={onClose} footer={<><button type="button" className="btn ghost" onClick={() => setGroup(null)}>Back</button><button className="btn" form="group-form" disabled={busy || !group.title.trim() || !group.ids.length}>Create group</button></>}>
    <form id="group-form" onSubmit={e => { e.preventDefault(); void run(async () => { onGroup((await post<{ id: string }>('/conversations/group', { title: group.title.trim(), memberIds: group.ids })).id) }) }}>
      <Field label="Group name">{id => <input id={id} className="input" autoFocus maxLength={80} value={group.title} onChange={e => setGroup({ ...group, title: e.target.value })} placeholder="e.g. Diwali launch" />}</Field></form>
    <PickPeople people={people} picked={group.ids} onChange={ids => setGroup({ ...group, ids })} />
  </Modal>
  return (
    <Modal title="New message" size="small" onClose={onClose}>
      {!people.length ? <p className="muted" style={{ margin: 0 }}>No one else has joined yet. <Link to="/settings/team">Invite your team</Link>.</p> : <>
        <label className="chat-find"><Icon name="search" size={17} /><input autoFocus value={q} placeholder="Search people" aria-label="Search people" onChange={e => { setQ(e.target.value); setAt(0) }} onKeyDown={e => {
          if (e.key === 'ArrowDown') { e.preventDefault(); setAt(i => Math.min(i + 1, shown.length - 1)) }
          if (e.key === 'ArrowUp') { e.preventDefault(); setAt(i => Math.max(i - 1, 0)) }
          if (e.key === 'Enter' && shown[at]) { e.preventDefault(); onPick(shown[at].id) }
        }} /></label>
        {can(me, 'calls.start') && <button type="button" className="btn ghost" onClick={() => setGroup({ title: '', ids: [] })}><Icon name="plus" />New group</button>}
        <div ref={list} className="people-list">
          {shown.map((m, i) => <button key={m.id} type="button" className={'person-line' + (i === at ? ' at' : '')} onMouseMove={() => setAt(i)} onClick={() => onPick(m.id)}><Face id={m.id} name={m.name} color={m.avatarColor} size={38} /><span><b>{m.name}</b><small>{m.title || m.role}</small></span></button>)}
          {found.length > shown.length && <p className="muted small">{found.length - shown.length} more. Keep typing to narrow them down.</p>}
          {!shown.length && <p className="muted small">No one matches “{q.trim()}”.</p>}
        </div></>}
    </Modal>
  )
}

type Alerts = Conversation['alerts']
export function Details({ c, name, onClose, onDirect, onUnread, onChange, onLeft, onReport }: { onReport: (memberId: string) => void; onUnread?: () => void; c: Conversation; name: string; onClose: () => void; onDirect: (memberId: string) => void; /** Shown at once; without a change the list is read again. */ onChange: (p?: Partial<Conversation>) => void; onLeft: () => void }) {
  const { me } = useAuth()
  const { members, byId } = useDirectory()
  const confirm = useConfirm()
  const [adding, setAdding] = useState<string[] | null>(null)
  const [title, setTitle] = useState<string | null>(null)
  const [q, setQ] = useState('')
  const people = c.memberIds.map(byId).filter((m): m is Member => !!m).sort((a, b) => a.name.localeCompare(b.name))
  const [shown, more] = useShown(matches(people, q, m => m.name), 50, q, 'people')
  const other = byId(c.otherMemberId), group = c.kind !== 'Direct' && !c.projectId, staff = group && !isGuest(me)
  const { data: meet, reload } = useData<MeetState>('/meet')
  const { run, busy } = useAction()
  const here = members.filter(m => c.memberIds.includes(m.id))
  const { block, unblock, busy: blocking } = useBlock(), blocked = useBlocked()

  const alerts = (p: { alerts?: Alerts; mute?: string }) => run(async () => { if (p.alerts) onChange({ alerts: p.alerts }); onChange(await put<Pick<Conversation, 'alerts' | 'mutedUntil'>>(`/conversations/${c.id}/alerts`, p)); dispatchEvent(new Event('pt:unread')) })
  const change = (work: () => Promise<unknown>, done?: string) => run(async () => { await work(); onChange() }, done)
  const remove = async (m: Member) => { if (await confirm({ title: `Remove ${m.name}?`, body: 'They stop seeing this chat at once, including what was written before.', confirm: 'Remove', danger: true })) await change(() => del(`/conversations/${c.id}/members/${m.id}`), `${m.name} is out of the group.`) }
  const leave = async () => {
    const last = here.length <= 1
    if (!await confirm(last ? { title: 'Leave and delete this group?', body: "You are the last one here, so its messages and files are erased. This can't be undone.", confirm: 'Leave and delete', danger: true }
      : { title: `Leave ${name}?`, body: 'You stop seeing this chat. Someone in it can add you again.', confirm: 'Leave', danger: true })) return
    void run(async () => { await del(`/conversations/${c.id}/members/${me!.memberId}`); onLeft() }, last ? 'Group deleted.' : 'You left the group.')
  }

  if (adding) return <Modal title="Add people" size="small" onClose={() => setAdding(null)} footer={<><button type="button" className="btn ghost" onClick={() => setAdding(null)}>Back</button>
    <button type="button" className="btn" disabled={busy || !adding.length} onClick={async () => { const n = adding.length; await run(async () => { await post(`/conversations/${c.id}/members`, { memberIds: adding }); onChange(); setAdding(null) }, n > 1 ? `${n} people added.` : 'Added.') }}>Add</button></>}>
    <p className="small muted s-flat">They will see earlier messages.</p>
    <PickPeople people={members.filter(m => !c.memberIds.includes(m.id))} picked={adding} onChange={setAdding} /></Modal>

  const row = (m: Member) => {
    const mine = m.id === me?.memberId, admin = c.adminIds.includes(m.id), gone = m.status === 'Removed'
    const items = [!mine && m.status === 'Active' && { label: 'Message', icon: 'chat', onClick: () => onDirect(m.id) }, c.canManage && !gone && m.role !== 'Guest' && { label: admin ? 'Stop being an admin' : 'Make admin of the group', icon: 'shield', onClick: () => { void change(() => put(`/conversations/${c.id}/members/${m.id}/admin`, { on: !admin })) } },
      c.canManage && !mine && { label: 'Remove from the group', icon: 'x', danger: true, onClick: () => { void remove(m) } }].filter(x => !!x)
    return <div key={m.id} className="person-line"><Face id={m.id} name={m.name} color={m.avatarColor} size={38} /><span><b>{m.name}{mine && ' (you)'}</b><small>{gone ? 'Left the team' : [admin && 'Admin of the group', m.title || m.role].filter(Boolean).join(' · ')}</small></span>
      {group && c.canManage ? items.length > 0 && <Menu className="round-btn" label={`More for ${m.name}`} button={<Icon name="more" size={17} />} items={items} />
        : !mine && m.status === 'Active' && c.kind !== 'Direct' && <button type="button" className="round-btn" aria-label={`Message ${m.name}`} title={`Message ${m.name}`} onClick={() => onDirect(m.id)}><Icon name="chat" size={17} /></button>}</div>
  }
  const choices: { value: Alerts; label: string }[] = [{ value: 'All', label: 'All' }, ...(c.kind === 'Direct' ? [] : [{ value: 'Mentions' as const, label: 'Mentions' }]), { value: 'Off', label: 'Nothing' }]
  return (
    <Modal title={name} size="small" onClose={onClose}>
      {title !== null ? <form className="rename" onSubmit={e => { e.preventDefault(); if (title.trim()) void change(() => patch(`/conversations/${c.id}`, { title: title.trim() })).then(() => setTitle(null)) }}>
        <input className="input" autoFocus aria-label="Group name" maxLength={80} value={title} onChange={e => setTitle(e.target.value)} onKeyDown={e => { if (e.key === 'Escape') { e.stopPropagation(); setTitle(null) } }} /><button className="btn small" disabled={busy || !title.trim()}>Save</button><button type="button" className="btn small ghost" onClick={() => setTitle(null)}>Cancel</button></form>
        : c.projectId ? <Link className="btn ghost" to={`/tasks?project=${c.projectId}`}><Icon name="folder" />Open the project</Link>
          : group ? staff && <div className="two-btns"><button type="button" className="btn ghost" onClick={() => setAdding([])}><Icon name="plus" />Add people</button><button type="button" className="btn ghost" onClick={() => setTitle(c.title)}><Icon name="edit" />Rename</button></div>
            : <>{other && row(other)}{other && <Link className="btn ghost" to={`/tasks?assignee=${other.id}`}>See their tasks</Link>}</>}
      <div className="alert-box"><h3 className="details-h">Alerts from this chat</h3>
        <Segmented label="Alerts from this chat" value={c.alerts} onChange={v => { void alerts({ alerts: v }) }} options={choices} />
        <div className="mute-line"><small className="muted">{c.mutedUntil ? `Muted until ${untilWord(c.mutedUntil)}` : c.alerts === 'All' ? 'Every message and call.' : c.alerts === 'Mentions' ? 'Only when someone mentions you, and calls.' : 'No alerts, also not for calls. The chat stays in your list.'}</small>
          {c.mutedUntil ? <button type="button" className="btn small ghost" disabled={busy} onClick={() => { void alerts({ mute: 'none' }) }}>Unmute</button>
            : c.alerts !== 'Off' && <Menu label="Mute for a while" button={<><Icon name="mute" size={16} />Mute</>} items={[['1h', 'For 1 hour'], ['8h', 'For 8 hours'], ['tomorrow', 'Until tomorrow, 9 am'], ['week', 'For a week']].map(([mute, label]) => ({ label, onClick: () => { void alerts({ mute }) } }))} />}</div></div>
      {c.kind !== 'Direct' && <div><h3 className="details-h">{people.length} member{people.length === 1 ? '' : 's'}</h3>
        {people.length > 5 && <label className="chat-find"><Icon name="search" size={17} /><input value={q} placeholder="Search members" aria-label="Search members" onChange={e => setQ(e.target.value)} /></label>}
        {shown.map(row)}{more}{!shown.length && <p className="muted small">No one matches “{q.trim()}”.</p>}</div>}
      <Link className="btn ghost" to={`/files?chat=${c.id}`}><Icon name="clip" />Files in this chat</Link>
      {onUnread && <button type="button" className="btn ghost" onClick={onUnread}><Icon name="chat" />Mark as unread</button>}
      {group && <button type="button" className="btn ghost danger-text" disabled={busy} onClick={() => { void leave() }}><Icon name="signout" />Leave group</button>}
      {c.kind === 'Direct' && c.otherMemberId && <div className="two-btns">
        {blocked.has(c.otherMemberId) ? <button type="button" className="btn ghost" disabled={blocking} onClick={() => { void unblock(c.otherMemberId!, name) }}><Icon name="check" />Unblock</button>
          : <button type="button" className="btn ghost" disabled={blocking} onClick={() => { void block(c.otherMemberId!, name) }}><Icon name="x" />Block</button>}
        <button type="button" className="btn ghost danger-text" onClick={() => onReport(c.otherMemberId!)}><Icon name="shield" />Report</button></div>}
      {meet?.connected && <p className="small muted s-flat">Your calls use your own Google account. <button type="button" className="link-btn" disabled={busy} onClick={() => run(async () => { await del('/meet'); await loadMeet(); reload() }, 'Google disconnected.')}>Disconnect</button></p>}
      <p className="small muted details-note"><Icon name="lock" size={15} />Messages and files are encrypted when stored.{group && isAdmin(me) && ' Workspace admins only see groups they are in.'}</p>
    </Modal>
  )
}
