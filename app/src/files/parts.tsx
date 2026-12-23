import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { ApiError, getFile } from '../api'
import { Code } from '../chat/parts'
import { extOf, parseJson, saveFile, size, TEXT_EXT, unlock } from '../chat/secure'
import { Menu, useConfirm } from '../controls'
import { ago, firstName, useAction, useAuth, useData, useDirectory } from '../lib'
import type { Attachment, FileRow, FileSpace } from '../types'
import { Bar, Field, Icon, Modal } from '../ui'
import { lookInside, shownAs, type Programs } from './inspect'
import { cancel, pause, resume, retryPost, useUploads, type Up } from './store'

const PICTURES = new Set(['png', 'jpg', 'jpeg', 'gif', 'webp']), PLAYS = new Set(['mp4', 'm4v', 'mov', 'webm', 'mp3', 'm4a', 'wav', 'ogg', 'opus', 'flac'])
const TEXT_SHOWN = 512_000
const canShow = (a: Attachment) => { const e = extOf(a.name); return PICTURES.has(e) || PLAYS.has(e) || TEXT_EXT.has(e) || (e === 'pdf' && a.state !== 'Careful') }

/** What the workspace allows and how full it is. The server has the last word. */
export const useSpace = () => useData<FileSpace>('/files/space')
export const programsOf = (s: FileSpace | null): Programs => s?.programs ?? 'NotAllowed'

/* ---------------- State ---------------- */
export function StateBadge({ a, quiet }: { a: Attachment; /** Leaves out "Ready", where that goes without saying. */ quiet?: boolean }) {
  if (a.state === 'Checking' || a.state === 'Uploading') return <span className="f-badge checking"><i aria-hidden="true" />Checking</span>
  if (a.state === 'Careful') return <span className="f-badge careful"><Icon name="alert" size={13} />Be careful</span>
  if (a.state === 'Blocked') return <span className="f-badge blocked"><Icon name="x" size={13} />Blocked</span>
  if (a.protected) return <span className="f-badge locked" title="Locked by the sender, so it can't be checked"><Icon name="lock" size={12} />Not checked</span>
  return quiet ? null : <span className="f-badge ready"><Icon name="check" size={13} />Ready</span>
}

export const FileKind = ({ a, s = 44 }: { a: { name: string; protected?: boolean; state?: string }; s?: number }) => <span className={'file-kind' + (a.protected ? ' locked' : '') + (a.state === 'Blocked' ? ' bad' : '')} style={{ width: s, height: s }}>{a.protected ? <Icon name="lock" size={17} /> : extOf(a.name).slice(0, 5) || 'file'}</span>

/** The small preview, or the picture itself for older files without one. */
export function Thumb({ a, wait }: { a: Attachment; wait: ReactNode }) {
  const [src, setSrc] = useState<string | null>(null)
  useEffect(() => {
    let url = ''
    const stop = new AbortController()
    getFile(`/attachments/${a.id}${a.hasThumb ? '/thumb' : ''}`, { signal: stop.signal }).then(async b => {
      const real = a.hasThumb ? { kind: 'picture', type: 'image/jpeg' } : shownAs(new Uint8Array(await b.slice(0, 64).arrayBuffer()), extOf(a.name))
      if (real?.kind === 'picture' && !stop.signal.aborted) { url = URL.createObjectURL(new Blob([b], { type: real.type })); setSrc(url) }
    }).catch(() => {})
    return () => { stop.abort(); if (url) URL.revokeObjectURL(url) }
  }, [a.id, a.hasThumb, a.name])
  // One height before and after loading, so the chat never moves when a picture arrives. Tiny pictures aren't blown up.
  return src ? <img src={src} alt={a.name} onLoad={e => e.currentTarget.classList.toggle('tiny', e.currentTarget.naturalHeight < 120)} /> : wait
}

/* ---------------- Opening and downloading ---------------- */
/** One download at a time for each file, with how far it is. Asks first when the check said to be careful. */
export function useOpenFile(a: Attachment) {
  const { byId } = useDirectory()
  const { me } = useAuth()
  const confirm = useConfirm()
  const { run, busy } = useAction()
  const [done, setDone] = useState<number | null>(null)
  const stop = useRef<AbortController | null>(null)
  useEffect(() => () => stop.current?.abort(), [])
  const sender = a.uploaderMemberId === me?.memberId ? 'you' : byId(a.uploaderMemberId)?.name ?? 'someone who left'
  const mayOpen = (note = a.note) => confirm({ title: 'Be careful with this file', confirm: 'Download anyway', cancel: 'Not now', body: <span className="f-careful"><b>{a.name}</b><span>{note}</span><span className="muted">Sent by {sender}. If you weren’t expecting it, ask them first.</span></span> })
  const download = () => run(async () => {
    if (a.state === 'Careful' && !await mayOpen()) return
    stop.current = new AbortController(); setDone(0)
    try { saveFile(await getFile(`/attachments/${a.id}`, { signal: stop.current.signal, onProgress: n => setDone(n) }), safeName(a.name)) }
    catch (e) { if (!stop.current.signal.aborted) throw e } finally { setDone(null) }
  })
  return { download, busy, percent: done === null ? null : Math.floor(done / Math.max(1, a.size) * 100), mayOpen, sender }
}
/** A script that would run on a double-click is saved as text. */
const safeName = (n: string) => (/\.(js|jse|vbs|vbe|wsf|wsh|hta|bat|cmd|ps1|reg|sct)$/i.test(n) ? n + '.txt' : n)
const until = (a: Attachment) => (a.expiresAt ? `until ${new Date(a.expiresAt).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' })}` : '')

/** A file in a chat. */
export function FileCard({ a }: { a: Attachment }) {
  const [open, setOpen] = useState(false)
  const { me } = useAuth()
  const { download, busy, percent } = useOpenFile(a)
  const mine = a.uploaderMemberId === me?.memberId, waiting = a.state === 'Checking' && !mine
  if (a.state === 'Blocked') return <div className="file-card expired"><FileKind a={a} /><span><b>{a.name}</b><span className="small muted">{a.note || 'Blocked and erased'}</span><StateBadge a={a} /></span></div>
  if (a.expired) return <div className="file-card expired"><FileKind a={a} /><span><b>{a.name}</b><span className="small muted">Expired and erased</span></span></div>
  if (waiting) return <div className="file-card expired" aria-label={`${a.name}, being checked`}><FileKind a={a} /><span><b>{a.name}</b><span className="small muted">{size(a.size)} · opens after a quick safety check</span><StateBadge a={a} /></span></div>
  const picture = !a.protected && a.state !== 'Careful' && (a.hasThumb || (PICTURES.has(extOf(a.name)) && a.size < 10_485_760)), viewable = a.protected || canShow(a)
  return <>
    {picture ? <button type="button" className="file-picture" onClick={() => setOpen(true)} aria-label={`Open ${a.name}`}><Thumb a={a} wait={<span className="skeleton" />} /><StateBadge a={a} quiet /></button>
      : <button type="button" className="file-card" disabled={busy} aria-label={`${a.protected ? 'Unlock' : viewable ? 'Open' : 'Download'} ${a.name}`} onClick={() => (viewable ? setOpen(true) : download())}>
        <FileKind a={a} /><span><b>{a.name}</b><span className="small muted">{percent !== null ? `Downloading, ${percent}%` : [size(a.size), a.protected && 'Password needed', until(a)].filter(Boolean).join(' · ')}</span>{!a.protected && <StateBadge a={a} quiet />}</span></button>}
    {open && <FileViewer a={a} onClose={() => setOpen(false)} />}
  </>
}

/* ---------------- The viewer ---------------- */
export function FileViewer({ a, onClose }: { a: Attachment; onClose: () => void }) {
  const [data, setData] = useState<Blob | null>(null)
  const [password, setPassword] = useState('')
  const [error, setError] = useState('')
  const [done, setDone] = useState(0)
  const [warn, setWarn] = useState('')
  const { data: space } = useSpace()
  const { run, busy } = useAction()
  const open = useOpenFile(a)
  const ext = extOf(a.name), part = TEXT_EXT.has(ext) && !a.protected && a.size > TEXT_SHOWN, show = a.protected || canShow(a)
  useEffect(() => {
    if (a.protected || !show) return
    const stop = new AbortController()
    getFile(`/attachments/${a.id}`, { signal: stop.signal, first: part ? TEXT_SHOWN : undefined, onProgress: setDone }).then(setData).catch(e => { if (!stop.signal.aborted) setError(e instanceof ApiError ? e.message : 'We couldn’t open this file.') })
    return () => stop.abort()
  }, [a, part, show])
  const unlockIt = () => run(async () => {
    const box = await getFile(`/attachments/${a.id}`, { onProgress: setDone }), d = await unlock(box, password)
    if (!d) { setError('That password doesn’t open this file.'); return }
    // Nobody could look inside until now, so this browser does.
    const look = await lookInside(d, a.name, programsOf(space), true)
    if (look.verdict === 'blocked') { setError(look.note + ' It was locked, so it couldn’t be checked before. It won’t be opened here.'); return }
    setWarn(look.note); setData(d); setError(''); setPassword('')
  })
  const save = async () => { if (!data || part) return open.download(); const note = warn || (a.state === 'Careful' ? a.note : ''); if (!note || await open.mayOpen(note)) saveFile(data, safeName(a.name)) }
  const about = [size(a.size), `from ${open.sender}`, ago(a.createdAt), until(a)].filter(Boolean).join(' · ')
  return (
    <Modal title={a.name} size="wide" onClose={onClose} footer={(data || !show) && <button className="btn" disabled={open.busy} onClick={save}><Icon name="download" />{open.percent !== null ? `${open.percent}%` : 'Save'}</button>}>
      <div className="f-about"><StateBadge a={a} /><span className="small muted">{about}{!a.protected && a.rulesOnly && ' · checked by our own rules only'}</span></div>
      {(warn || (a.state === 'Careful' && a.note)) && <p className="f-warn"><Icon name="alert" size={17} />{warn || a.note}</p>}
      {!data && a.protected ? <form className="stack" onSubmit={e => { e.preventDefault(); if (password) unlockIt() }}>
        <p className="muted flat">This file is locked. Ask the sender for the password. We never receive it, so we can't recover it, and nobody could check what is inside.</p>
        <Field label="Password" error={error}>{id => <input id={id} className="input" type="password" autoComplete="off" value={password} onChange={e => setPassword(e.target.value)} />}</Field>
        <button className="btn" disabled={busy || !password}>{busy ? 'Unlocking…' : 'Unlock'}</button></form>
        : error ? <p className="flat">{error}</p> : !show ? <p className="muted flat">This kind of file can’t be shown here. Save it to open it on your device.</p>
          : !data ? <div className="f-stage"><Bar value={done / Math.max(1, part ? TEXT_SHOWN : a.size) * 100} label={`Opening ${a.name}`} /></div> : <Preview data={data} ext={ext} name={a.name} part={part} careful={!!warn || a.state === 'Careful'} />}
    </Modal>
  )
}

/** Drawn from bytes in memory, with a type we choose from the bytes themselves. Nothing here can run as part of our pages. */
function Preview({ data, ext, name, part, careful }: { data: Blob; ext: string; name: string; part: boolean; careful: boolean }) {
  const [what, setWhat] = useState<{ kind: string; url?: string; text?: string } | null>(null)
  useEffect(() => {
    let url = '', live = true
    void (async () => {
      const real = shownAs(new Uint8Array(await data.slice(0, 64).arrayBuffer()), ext)
      if (real && !(real.kind === 'pdf' && (careful || !navigator.pdfViewerEnabled))) { if (live) { url = URL.createObjectURL(new Blob([data], { type: real.type })); setWhat({ kind: real.kind, url }) } }
      else if (TEXT_EXT.has(ext)) { const t = await data.slice(0, TEXT_SHOWN).text(); if (live) setWhat({ kind: 'text', text: ext === 'json' ? parseJson(t) ?? t : t }) }
      else if (live) setWhat({ kind: real?.kind === 'pdf' ? 'none-pdf' : 'none' })
    })()
    return () => { live = false; if (url) URL.revokeObjectURL(url) }
  }, [data, ext, careful])
  if (!what) return <div className="f-stage" />
  switch (what.kind) {
    case 'picture': return <img className="f-full" src={what.url} alt={name} />
    case 'pdf': return <iframe className="f-pdf" src={what.url} title={name} referrerPolicy="no-referrer" />
    case 'video': return <video className="f-full" src={what.url} controls playsInline />
    case 'audio': return <audio className="f-audio" src={what.url} controls />
    case 'text': return <>{(part || data.size > TEXT_SHOWN) && <p className="small muted flat">Showing the start of a long file. Save it to see all of it.</p>}<Code text={what.text!} lang={ext} /></>
    default: return <p className="muted flat">{what.kind === 'none-pdf' ? 'This browser can’t show PDFs here. Save it to open it.' : 'Save it to open it on your device.'}</p>
  }
}

/* ---------------- Rows: a task's files and the Files page ---------------- */
export function FileLine({ row, onRemove, showPlace }: { row: FileRow; onRemove?: (r: FileRow) => void; showPlace?: boolean }) {
  const a = row.file, ext = extOf(a.name)
  const { byId } = useDirectory()
  const { me } = useAuth()
  const [open, setOpen] = useState(false)
  const { download, busy, percent } = useOpenFile(a)
  const off = a.state === 'Blocked' || a.expired || (a.state === 'Checking' && a.uploaderMemberId !== me?.memberId), viewable = a.protected || canShow(a)
  const thumb = a.hasThumb && !off && a.state !== 'Careful'
  const by = a.uploaderMemberId === me?.memberId ? 'You' : firstName(byId(a.uploaderMemberId)?.name) || 'Someone'
  return (
    <li className="f-line">
      <button type="button" className="f-open" disabled={off || busy} onClick={() => (viewable ? setOpen(true) : download())} aria-label={`${viewable ? 'Open' : 'Download'} ${a.name}`}>
        {thumb ? <span className="f-thumb"><Thumb a={a} wait={<span className="file-kind">{ext}</span>} /></span> : <FileKind a={a} />}
        <span className="f-text"><b>{a.name}</b><span className="small muted">{percent !== null ? `Downloading, ${percent}%` : a.state === 'Blocked' ? a.note : a.expired ? 'Expired and erased' : [size(a.size), by, ago(a.createdAt), until(a)].filter(Boolean).join(' · ')}</span></span></button>
      {showPlace && <Link to={row.link} className="f-place" title={row.place}>{row.place}</Link>}
      <StateBadge a={a} quiet={!showPlace} />
      {!off && !a.protected && <button type="button" className="tiny-btn" disabled={busy} aria-label={`Download ${a.name}`} title="Download" onClick={download}><Icon name="download" size={16} /></button>}
      {row.canRemove && onRemove && <button type="button" className="tiny-btn" aria-label={`Remove ${a.name}`} title="Remove" onClick={() => onRemove(row)}><Icon name="x" size={16} /></button>}
      {open && <FileViewer a={a} onClose={() => setOpen(false)} />}
    </li>
  )
}

/* ---------------- On the way up ---------------- */
const time = (s: number) => (s < 60 ? `${Math.max(1, Math.round(s))} s left` : `${Math.round(s / 60)} min left`)
/** One file on its way: how far, how fast, and what can be done about it. */
export function UpRow({ u }: { u: Up }) {
  const { batches } = useUploads(), b = batches.get(u.batch)
  const pct = Math.floor(u.sent / Math.max(1, u.size) * 100)
  const says = b?.note && u.stage === 'done' ? b.note : u.stage === 'locking' ? 'Locking on your device…' : u.stage === 'waiting' ? `${size(u.size)} · waiting its turn` : u.stage === 'offline' ? 'Waiting for the internet. It goes on by itself.'
    : u.stage === 'paused' ? (u.restored ? `Stopped at ${pct}% when the page closed` : `Paused at ${pct}%`) : u.stage === 'failed' || u.stage === 'blocked' ? u.note : u.stage === 'done' ? (u.restored ? 'Not sent yet' : 'Uploaded')
      : pct === 100 ? 'Checking it’s safe…' : [u.size >= 1048576 ? `${(u.sent / 1048576).toFixed(1)} of ${size(u.size)}` : `${size(u.sent)} of ${size(u.size)}`, u.speed > 0 && `${size(u.speed)}/s`, u.speed > 0 && time((u.size - u.sent) / u.speed)].filter(Boolean).join(' · ')
  const bad = u.stage === 'failed' || u.stage === 'blocked' || !!(b?.note && u.stage === 'done')
  return (
    <li className={'up-row' + (bad ? ' bad' : '')}>
      <FileKind a={{ name: u.name, state: u.stage === 'blocked' ? 'Blocked' : '' }} s={38} />
      <span className="up-text"><b title={u.name}>{u.name}</b><span className="small">{says}</span>
        <span className={'up-bar ' + u.stage} role="progressbar" aria-label={`Uploading ${u.name}`} aria-valuenow={pct} aria-valuemin={0} aria-valuemax={100}><i style={{ width: `${pct}%` }} /></span></span>
      {(u.stage === 'sending' || u.stage === 'waiting') && pct < 100 && <button type="button" className="tiny-btn" aria-label={`Pause ${u.name}`} title="Pause" onClick={() => pause(u.key)}><Icon name="pause" size={16} /></button>}
      {u.stage === 'paused' && <button type="button" className="tiny-btn" aria-label={`Continue ${u.name}`} title="Continue" onClick={() => resume(u.key)}><Icon name="play" size={16} /></button>}
      {u.stage === 'failed' && <button type="button" className="tiny-btn" aria-label={`Try ${u.name} again`} title="Try again" onClick={() => resume(u.key)}><Icon name="again" size={16} /></button>}
      {b?.note && u.stage === 'done' && <button type="button" className="tiny-btn" aria-label="Send again" title="Send again" onClick={() => retryPost(u.batch)}><Icon name="again" size={16} /></button>}
      <button type="button" className="tiny-btn" aria-label={`${u.stage === 'blocked' ? 'Remove' : 'Cancel'} ${u.name}`} title={u.stage === 'blocked' ? 'Remove it. The rest is sent.' : 'Cancel'} onClick={() => cancel(u.key)}><Icon name="x" size={16} /></button>
    </li>
  )
}
export const UpRows = ({ ups }: { ups: Up[] }) => (ups.length ? <ul className="up-rows" aria-label="Uploads">{ups.map(u => <UpRow key={u.key} u={u} />)}</ul> : null)

/* ---------------- Adding files ---------------- */
/** On a computer it opens the file window; on a phone it also offers the camera. */
export function PickFiles({ onPick, className, children, label = 'Attach files' }: { onPick: (f: File[]) => void; className: string; children: ReactNode; label?: string }) {
  const files = useRef<HTMLInputElement>(null), camera = useRef<HTMLInputElement>(null)
  const phone = matchMedia('(hover: none) and (pointer: coarse)').matches
  const take = (el: HTMLInputElement) => { onPick([...(el.files ?? [])]); el.value = '' }
  return <>
    <input ref={files} type="file" multiple hidden aria-label="Choose files" onChange={e => take(e.target)} />
    <input ref={camera} type="file" accept="image/*" capture="environment" hidden aria-label="Take a photo" onChange={e => take(e.target)} />
    {phone ? <Menu className={className} button={children} label={label} align="start" items={[{ label: 'Photos and files', icon: 'folder', onClick: () => files.current?.click() }, { label: 'Take a photo', icon: 'camera', onClick: () => camera.current?.click() }]} />
      : <button type="button" className={className} aria-label={label} title={label} onClick={() => files.current?.click()}>{children}</button>}
  </>
}

/** Files dropped anywhere on an element. */
export function useDrop(target: React.RefObject<HTMLElement | null> | undefined, add: (f: File[]) => void) {
  useEffect(() => {
    const el = target?.current
    if (!el) return
    const has = (e: DragEvent) => e.dataTransfer?.types.includes('Files')
    const over = (e: DragEvent) => { if (has(e)) { e.preventDefault(); el.classList.add('dropping') } }
    const out = (e: DragEvent) => { if (!el.contains(e.relatedTarget as Node)) el.classList.remove('dropping') }
    const drop = (e: DragEvent) => { el.classList.remove('dropping'); if (e.dataTransfer?.files.length) { e.preventDefault(); add([...e.dataTransfer.files]) } }
    el.addEventListener('dragover', over); el.addEventListener('dragleave', out); el.addEventListener('drop', drop)
    return () => { el.removeEventListener('dragover', over); el.removeEventListener('dragleave', out); el.removeEventListener('drop', drop) }
  }, [target, add])
}

export const useRemoveFile = (done: () => void, remove: (id: string) => Promise<unknown>) => {
  const confirm = useConfirm(), { run } = useAction()
  return useCallback(async (r: FileRow) => {
    if (await confirm({ title: `Remove ${r.file.name}?`, body: 'It is erased for everyone and can’t be brought back.', confirm: 'Remove', danger: true })) run(async () => { await remove(r.file.id); done() }, 'File removed.')
  }, [confirm, run, done, remove])
}
