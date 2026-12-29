import { useEffect, useState, useSyncExternalStore } from 'react'
import { del, get, post, put } from './api'
import { Checkbox, useConfirm } from './controls'
import { ago, changed, firstName, useAction, useData, useDirectory, useToast } from './lib'
import type { Message } from './types'
import { Avatar, Empty, Field, Icon, Loading, Modal, Pill, Section } from './ui'

/* Reporting and blocking in chat. */

/* ---------------- Who I blocked ---------------- */
let blocked: ReadonlySet<string> = new Set()
const subs = new Set<() => void>()
const listen = (f: () => void) => { subs.add(f); return () => { subs.delete(f) } }
const keep = (ids: Iterable<string>) => { blocked = new Set(ids); subs.forEach(f => f()) }
export const useBlocked = () => useSyncExternalStore(listen, () => blocked)
export const isBlocked = (id: string) => blocked.has(id)
export const loadBlocked = () => get<string[]>('/blocks').then(keep, () => {})

export function useBlock() {
  const confirm = useConfirm()
  const { run, busy } = useAction()
  const block = async (id: string, name: string) => {
    if (!await confirm({ title: `Block ${name}?`, body: `You two can't send each other private messages or calls any more, and their messages in groups are folded away for you. Tasks and project work go on as before. We don't tell ${firstName(name)}.`, confirm: 'Block', danger: true })) return
    await run(async () => { await put(`/blocks/${id}`, {}); keep([...blocked, id]); changed() }, `${name} is blocked.`)
  }
  const unblock = (id: string, name: string) => run(async () => { await del(`/blocks/${id}`); keep([...blocked].filter(x => x !== id)); changed() }, `${name} is unblocked.`)
  return { block, unblock, busy }
}

export function BlockedLine({ id, name }: { id: string; name: string }) {
  const { unblock, busy } = useBlock()
  return <div className="blocked-line" role="status"><Icon name="shield" size={17} /><span>You blocked {name}. Private messages between you are off.</span><button type="button" className="btn small ghost" disabled={busy} onClick={() => { void unblock(id, name) }}>Unblock</button></div>
}

/** Settings, Privacy: only there when someone is blocked. */
export function BlockedPeople() {
  const { byId } = useDirectory()
  const { unblock, busy } = useBlock()
  const ids = [...useBlocked()]
  useEffect(() => { void loadBlocked() }, [])
  if (!ids.length) return null
  return <Section title="People you blocked" white><div className="set-rows">{ids.map(id => { const m = byId(id), name = m?.name ?? 'Someone who left'; return <div key={id} className="set-row act"><span className="blocked-who"><Avatar name={name} color={m?.avatarColor} size={32} /><b>{name}</b></span>
    <button type="button" className="btn small ghost" disabled={busy} aria-label={`Unblock ${name}`} onClick={() => { void unblock(id, name) }}>Unblock</button></div> })}</div></Section>
}

/* ---------------- Report ---------------- */
const REASONS: [string, string, string][] = [
  ['Harassment', 'Harassment or bullying', 'Insults, pressure, or not stopping when asked'], ['Hate', 'Hate', 'Against religion, caste, gender, origin or who someone is'],
  ['Sexual', 'Sexual content', 'Unwanted remarks, pictures or advances'], ['Threat', 'A threat', 'Someone could get hurt'],
  ['Spam', 'Spam or a scam', 'Adverts, tricks, dangerous links'], ['Private', 'Private information', 'Something about a person that should not be here'], ['Other', 'Something else', ''],
]
const REASON = Object.fromEntries(REASONS.map(([k, t]) => [k, t]))

export function ReportDialog({ m, memberId, onClose }: { /** the message, or only the person */ m?: Message; memberId: string; onClose: () => void }) {
  const { byId } = useDirectory()
  const { run, busy } = useAction()
  const toast = useToast()
  const mine = useBlocked()
  const name = byId(memberId)?.name ?? 'this person'
  const [reason, setReason] = useState('')
  const [note, setNote] = useState('')
  const [also, setAlso] = useState(false)
  const send = () => run(async () => {
    const r = await post<{ again: boolean; readers: number }>('/reports', { messageId: m?.id, memberId, reason, note })
    if (also) { await put(`/blocks/${memberId}`, {}); keep([...blocked, memberId]); changed() }
    onClose()
    toast(r.again ? 'You reported this already. It is being looked at.' : r.readers ? "Thank you. Your workspace's admins will look at it." : 'Saved. Nobody else here can look at it, so please also write to support@projecttracker.in.')
  })
  return <Modal title={m ? 'Report this message' : `Report ${name}`} size="small" guard onClose={onClose} footer={<><button type="button" className="btn ghost" onClick={onClose}>Cancel</button><button className="btn" form="report-form" disabled={busy || !reason}>Send report</button></>}>
    <form id="report-form" className="stack report" onSubmit={e => { e.preventDefault(); void send() }}>
      <div className="s-choices" role="radiogroup" aria-label="What is wrong?">{REASONS.map(([key, title, about]) => <label key={key} className={reason === key ? 'on' : ''}><input type="radio" name="reason" checked={reason === key} onChange={() => setReason(key)} /><span><b>{title}</b>{about && <small>{about}</small>}</span></label>)}</div>
      <Field label="Anything to add?" hint="Optional.">{id => <textarea id={id} className="textarea short" maxLength={1000} value={note} onChange={e => setNote(e.target.value)} />}</Field>
      {!mine.has(memberId) && <Checkbox checked={also} onChange={setAlso}>Also block {name}</Checkbox>}
      <p className="small muted s-flat">Owners and admins see {m ? 'this one message' : 'the report'} and your name. {firstName(name)} isn't told, and never sees the report. In danger? Call 112.</p>
    </form></Modal>
}

/* ---------------- For owners and admins ---------------- */
interface Report { id: string; reason: string; reporterMemberId: string; aboutMemberId: string; createdAt: string; closedAt: string | null; closedByMemberId: string | null; messageRemoved: boolean; canRemove: boolean; text: string | null; note: string }
export function ReportsSection() {
  const { data, reload } = useData<Report[]>('/reports')
  const { byId } = useDirectory()
  const { run, busy } = useAction()
  const confirm = useConfirm()
  if (!data) return <Loading rows={2} />
  const name = (id: string | null) => byId(id)?.name ?? 'Someone who left'
  const open = data.filter(r => !r.closedAt), past = data.filter(r => r.closedAt)
  const close = async (r: Report, removeMessage: boolean) => {
    if (removeMessage && !await confirm({ title: 'Remove this message?', body: "It goes away for everyone in the chat, with its files. This can't be undone.", confirm: 'Remove', danger: true })) return
    await run(async () => { await post(`/reports/${r.id}/close`, { removeMessage }); reload(); dispatchEvent(new Event('pt:unread')) }, removeMessage ? 'Message removed.' : 'Marked as looked at.')
  }
  const card = (r: Report) => <article key={r.id} className="report-card" aria-label={`${REASON[r.reason]}, about ${name(r.aboutMemberId)}`}>
    <header><Avatar name={name(r.aboutMemberId)} color={byId(r.aboutMemberId)?.avatarColor} size={36} /><span><b>{name(r.aboutMemberId)}</b><small>Reported by {name(r.reporterMemberId)}, {ago(r.createdAt)}</small></span><Pill tone={r.closedAt ? 'sand' : 'coral'}>{REASON[r.reason]}</Pill></header>
    {r.text !== null && <blockquote>{r.text || 'An empty message'}</blockquote>}
    {r.note && <p><b>{firstName(name(r.reporterMemberId))} says:</b> {r.note}</p>}
    {r.closedAt ? <small className="muted">{r.messageRemoved ? 'Message removed' : 'Looked at'} by {name(r.closedByMemberId)}, {ago(r.closedAt)}</small>
      : <footer>{r.canRemove && <button type="button" className="btn small ghost danger-text" disabled={busy} onClick={() => { void close(r, true) }}>Remove the message</button>}<button type="button" className="btn small" disabled={busy} onClick={() => { void close(r, false) }}>I've dealt with it</button></footer>}
  </article>
  return <>
    <Section title="To look at" white>{open.length ? <div className="report-list">{open.map(card)}</div> : <Empty title="Nothing to look at">When someone reports a message or a person, it shows up here.</Empty>}</Section>
    {past.length > 0 && <Section title="Earlier" white><div className="report-list">{past.map(card)}</div></Section>}
    <p className="small muted s-flat">You see only what was reported, never the rest of the chat. Whoever a report is about can't see it, also when they are an admin. Closed reports are deleted after 90 days.</p>
  </>
}
