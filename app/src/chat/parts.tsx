import { useEffect, useRef, useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { getBytes, post } from '../api'
import { useAction, useAuth } from '../lib'
import { answered, loadMeet, type MeetState } from './calls'
import type { Attachment, Message } from '../types'
import { withNames } from '../mention'
import { Field, Icon, Loading, Modal } from '../ui'
import { allStickers, festivalStickers, Sticker, stickerLabel, todaysStickers } from './Stickers'
import { extOf, IMAGE_TYPES, parseJson, saveFile, size, suggestPassword, TEXT_EXT, unlock } from './secure'

/* ---------------- Emoji and stickers ---------------- */
export const QUICK = ['👍', '❤️', '😂', '🎉', '🙏', '👀']
const EMOJI: [string, string][] = [
  ['Smileys', '😀 😃 😄 😁 😆 😅 😂 🙂 😉 😊 😇 😍 🤩 😘 😋 😜 🤪 🤗 🤔 🤨 😐 🙄 😏 😌 😴 🤒 🤯 😎 🤓 🥳 😕 😟 😮 😳 🥺 😢 😭 😤 😱 🫡'],
  ['Hands and hearts', '👍 👎 👏 🙌 🙏 🤝 💪 👌 ✌️ 🤞 👋 👉 👆 ✋ 🫶 ❤️ 🧡 💛 💚 💙 💜 🖤 💯 💔'],
  ['Work', '✅ ☑️ ❌ ⚠️ 🚀 🔥 ⭐ 💡 🐛 🔧 🔒 🔑 📌 📎 📅 ⏰ ⏳ 📈 📉 📊 💻 📱 📞 📧 📝 📁 🧪 🎯 👀 🚧'],
  ['Celebrate', '🎉 🎊 🥳 🎂 🎁 🏆 🥇 🎈 🪔 🎆 🎇 ✨ 🌙 🎄 🪁 🥁 🌸 🌺 🌼 🇮🇳'],
  ['Food and breaks', '☕ 🍵 🥤 🍰 🍪 🍫 🍕 🍔 🌮 🍛 🍚 🥘 🍎 🥭 🍌 🌴 🏖️ 🏏 ⚽ 🎬 🎧 ☀️ 🌧️ 🌈'],
]
export const EmojiGrid = ({ onPick }: { onPick: (e: string) => void }) => <>{EMOJI.map(([title, set]) => <div key={title}><h3>{title}</h3><div className="emoji-grid">{set.split(' ').map(e => <button key={e} type="button" aria-label={e} onClick={() => onPick(e)}>{e}</button>)}</div></div>)}</>
export const SmileIcon = ({ s = 20 }: { s?: number }) => <svg width={s} height={s} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" aria-hidden="true"><circle cx="12" cy="12" r="9" /><path d="M8.5 14q3.5 4 7 0M9 9.5h.01M15 9.5h.01" /></svg>
/** A chat with several people that isn't tied to a project. */
export const GroupIcon = ({ s = 20 }: { s?: number }) => <svg width={s} height={s} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><circle cx="9" cy="8.5" r="3.5" /><path d="M2.5 19.5c1-3.6 3.5-5.3 6.500-5.300s5.500 1.700 6.500 5.300M15.500 5.300a3.500 3.500 0 0 1 0 6.400M17.500 14.600c2 .7 3.300 2.300 4 4.900" /></svg>

export function EmojiStickerPanel({ today, festival, onEmoji, onSticker, onClose }: { today: string; festival?: string | null; onEmoji: (e: string) => void; onSticker: (s: string) => void; onClose: () => void }) {
  const [tab, setTab] = useState<'emoji' | 'today' | 'all' | 'fest'>('emoji')
  const ref = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const away = (e: MouseEvent) => { if (!ref.current?.contains(e.target as Node) && !(e.target as HTMLElement).closest('[data-panel-button]')) onClose() }
    const key = (e: KeyboardEvent) => { if (e.key === 'Escape') onClose() }
    document.addEventListener('mousedown', away); document.addEventListener('keydown', key)
    return () => { document.removeEventListener('mousedown', away); document.removeEventListener('keydown', key) }
  }, [onClose])
  const list = tab === 'today' ? todaysStickers(today) : tab === 'fest' ? festivalStickers(festival) : allStickers()
  return (
    <div className="emoji-panel" ref={ref} role="dialog" aria-label="Emoji and stickers">
      <div className="chips">{([['emoji', 'Emoji'], ['today', "Today's stickers"], ['fest', 'Festivals'], ['all', 'All stickers']] as const).map(([k, l]) =>
        <button key={k} type="button" className={'chip' + (tab === k ? ' on' : '')} aria-pressed={tab === k} onClick={() => setTab(k)}>{l}</button>)}</div>
      <div className="emoji-scroll" tabIndex={0} role="region" aria-label="Choices">
        {tab === 'emoji' ? <EmojiGrid onPick={onEmoji} />
          : <><p className="small muted" style={{ margin: '4px 0 8px' }}>{tab === 'today' ? 'A new set every day, the same for your whole team.' : tab === 'fest' ? 'One for every festival. Point at one to see it move.' : 'Tap one to send it.'}</p>
            <div className={'sticker-grid' + (tab === 'fest' ? ' fest' : '')}>{list.map(s => <button key={s} type="button" aria-label={`Send sticker: ${stickerLabel(s)}`} onClick={() => onSticker(s)}><Sticker name={s} size={96} /></button>)}</div></>}
      </div>
    </div>
  )
}

/* ---------------- Text, links and code ---------------- */
type Names = Parameters<typeof withNames>[1]
export function Code({ text, lang }: { text: string; lang?: string }) {
  const [copied, setCopied] = useState(false)
  const ext = lang || (parseJson(text) ? 'json' : 'txt')
  return (
    <div className="code">
      <div className="code-bar"><span>{ext.toUpperCase()}</span>
        <button type="button" onClick={() => navigator.clipboard.writeText(text).then(() => { setCopied(true); setTimeout(() => setCopied(false), 1500) })}>{copied ? 'Copied' : 'Copy'}</button>
        <button type="button" onClick={() => saveFile(text, `snippet.${ext}`)}>Save as .{ext}</button></div>
      <pre tabIndex={0}>{text}</pre>
    </div>
  )
}
const linked = (s: string, names: Names = []): ReactNode[] => s.split(/(https?:\/\/[^\s<>"]+[^\s<>".,;:!?)\]])/g).map((x, i) => i % 2 ? <a key={i} href={x} target="_blank" rel="noopener noreferrer nofollow">{x}</a> : withNames(x, names, i))
export function MessageText({ body, names }: { body: string; names?: Names }) {
  const json = body.trim().length > 40 ? parseJson(body) : null
  if (json) return <Code text={json} lang="json" />
  if (/^\p{Extended_Pictographic}[\p{Extended_Pictographic}\u200d\ufe0f\u{1f3fb}-\u{1f3ff}\s]*$/u.test(body) && [...body].length <= 9) return <div className="msg-body jumbo">{body}</div>
  return <>{body.split(/```([a-z0-9]{0,10})\n?([\s\S]*?)```/g).map((x, i, all) => i % 3 === 1 ? null : i % 3 === 2 ? <Code key={i} text={x.replace(/\n$/, '')} lang={all[i - 1]} /> : x.trim() && <div key={i} className="msg-body">{linked(x.trim(), names)}</div>)}</>
}

/* ---------------- Files ---------------- */
function Picture({ a }: { a: Attachment }) {
  const [src, setSrc] = useState<string | null>(null)
  useEffect(() => {
    let url = '', live = true
    getBytes(`/attachments/${a.id}`).then(b => { if (live) { url = URL.createObjectURL(new Blob([b], { type: IMAGE_TYPES[extOf(a.name)] })); setSrc(url) } }).catch(() => {})
    return () => { live = false; if (url) URL.revokeObjectURL(url) }
  }, [a.id, a.name])
  // One height before and after loading, so the chat never moves when a picture arrives. Tiny pictures aren't blown up.
  return src ? <img src={src} alt={a.name} onLoad={e => e.currentTarget.classList.toggle('tiny', e.currentTarget.naturalHeight < 120)} /> : <span className="skeleton" />
}

export function FileCard({ a }: { a: Attachment }) {
  const [open, setOpen] = useState(false)
  const { run, busy } = useAction()
  const ext = extOf(a.name)
  const picture = !!IMAGE_TYPES[ext] && !a.protected && !a.expired && a.size < 10_485_760
  const viewable = a.protected || !!IMAGE_TYPES[ext] || (TEXT_EXT.has(ext) && a.size < 512_000)
  if (a.expired) return <div className="file-card expired"><span className="file-kind">{ext || 'file'}</span><span><b>{a.name}</b><span className="small muted">Expired and erased</span></span></div>
  return <>
    {picture ? <button type="button" className="file-picture" onClick={() => setOpen(true)} aria-label={`Open ${a.name}`}><Picture a={a} /></button>
      : <button type="button" className="file-card" disabled={busy} aria-label={`${a.protected ? 'Unlock' : viewable ? 'Open' : 'Download'} ${a.name}`}
          onClick={() => viewable ? setOpen(true) : run(async () => saveFile(await getBytes(`/attachments/${a.id}`), a.name))}>
          <span className={'file-kind' + (a.protected ? ' locked' : '')}>{a.protected ? <Icon name="lock" size={18} /> : ext || 'file'}</span>
          <span><b>{a.name}</b><span className="small muted">{size(a.size)}{a.protected && ' · Password needed'}{a.expiresAt && ` · until ${new Date(a.expiresAt).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' })}`}</span></span></button>}
    {open && <FileViewer a={a} onClose={() => setOpen(false)} />}
  </>
}

function FileViewer({ a, onClose }: { a: Attachment; onClose: () => void }) {
  const [data, setData] = useState<ArrayBuffer | null>(null)
  const [password, setPassword] = useState('')
  const [error, setError] = useState('')
  const { run, busy } = useAction()
  const ext = extOf(a.name)
  useEffect(() => { if (!a.protected) getBytes(`/attachments/${a.id}`).then(setData).catch(e => setError(e.message)) }, [a])
  const open = () => run(async () => { const d = await unlock(await getBytes(`/attachments/${a.id}`), password); if (d) { setData(d); setError(''); setPassword('') } else setError('That password doesn’t open this file.') })
  return (
    <Modal title={a.name} onClose={onClose} footer={data && <button className="btn" onClick={() => saveFile(data, a.name)}><Icon name="download" />Save</button>}>
      {!data && a.protected ? <form className="stack" onSubmit={e => { e.preventDefault(); if (password) open() }}>
        <p className="muted" style={{ margin: 0 }}>This file is locked. Ask the sender for the password. We never receive it, so we can't recover it.</p>
        <Field label="Password" error={error}>{id => <input id={id} className="input" type="password" autoComplete="off" value={password} onChange={e => setPassword(e.target.value)} />}</Field>
        <button className="btn" disabled={busy || !password}>{busy ? 'Unlocking…' : 'Unlock'}</button></form>
        : error ? <p>{error}</p> : !data ? <Loading rows={1} /> : <Preview data={data} ext={ext} name={a.name} />}
    </Modal>
  )
}
function Preview({ data, ext, name }: { data: ArrayBuffer; ext: string; name: string }) {
  const [url, setUrl] = useState('')
  useEffect(() => {
    if (!IMAGE_TYPES[ext]) return
    const u = URL.createObjectURL(new Blob([data], { type: IMAGE_TYPES[ext] })); setUrl(u)
    return () => URL.revokeObjectURL(u)
  }, [data, ext])
  if (url) return <img src={url} alt={name} style={{ maxWidth: '100%', borderRadius: 14 }} />
  if (TEXT_EXT.has(ext) && data.byteLength < 512_000) { const t = new TextDecoder().decode(data); return <Code text={ext === 'json' ? parseJson(t) ?? t : t} lang={ext} /> }
  return <p className="muted" style={{ margin: 0 }}>Unlocked. Save it to open it.</p>
}

/** Password and expiry for a file about to be sent. */
export function LockDialog({ name, password, days, onSave, onClose }: { name: string; password: string; days: number; onSave: (password: string, days: number) => void; onClose: () => void }) {
  const [p, setP] = useState(password || suggestPassword)
  const [d, setD] = useState(days)
  const [copied, setCopied] = useState(false)
  return (
    <Modal title="Protect this file" onClose={onClose} footer={<>{password && <button className="btn ghost" style={{ marginRight: 'auto' }} onClick={() => onSave('', d)}>Remove password</button>}<button className="btn" disabled={p.length < 8} onClick={() => onSave(p, d)}>Lock file</button></>}>
      <p className="muted" style={{ margin: 0 }}><b>{name}</b> is locked on your device before it's sent. Not even we can open it.</p>
      <Field label="Password" hint="At least 8 characters. Tell them on a call or in person, not in this chat.">{id => <div style={{ display: 'flex', gap: 8 }}>
        <input id={id} className="input" value={p} onChange={e => setP(e.target.value)} autoComplete="off" spellCheck={false} />
        <button type="button" className="btn ghost" onClick={() => navigator.clipboard.writeText(p).then(() => setCopied(true))}>{copied ? 'Copied' : 'Copy'}</button></div>}</Field>
      <Expiry days={d} onChange={setD} />
      <p className="small muted" style={{ margin: 0 }}>If the password is lost, the file can't be opened again by anyone.</p>
    </Modal>
  )
}
export const Expiry = ({ days, onChange }: { days: number; onChange: (d: number) => void }) => (
  <div className="field"><span className="label">Erase the file after</span><div className="chips">{([[0, 'Never'], [1, '1 day'], [7, '7 days'], [30, '30 days']] as const).map(([v, l]) =>
    <button key={v} type="button" className={'chip' + (days === v ? ' on' : '')} aria-pressed={days === v} onClick={() => onChange(v)}>{l}</button>)}</div></div>)

/* ---------------- Calls ---------------- */
export const VideoIcon = ({ s = 18 }: { s?: number }) => <svg width={s} height={s} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinejoin="round" strokeLinecap="round" aria-hidden="true"><rect x="3" y="6" width="12" height="12" rx="3" /><path d="m15 11 6-4v10l-6-4z" /></svg>

/** Fresh calls look alive. An older one can still be opened, as Meet links keep working. */
export function CallCard({ m, mine, name }: { m: Message; mine: boolean; name: string }) {
  const fresh = Date.now() - new Date(m.createdAt).getTime() < 3_600_000
  return <div className={'call-card' + (fresh ? ' fresh' : '')}><span className="tile-icon mint"><VideoIcon /></span><span><b>{fresh ? 'Call started' : 'Call'}</b><span className="small muted">{mine ? 'You' : name} · Google Meet</span></span>
    <a className={'btn small' + (fresh ? '' : ' ghost')} href={m.callUrl!} target="_blank" rel="noopener noreferrer" onClick={() => answered(m.id)}>Join</a></div>
}

/** Only seen when one press can't do it: Google isn't connected, or someone came here by an address. */
export function CallDialog({ title, conversationId, manual, note, onStart, onSent, onClose }: { title: string; conversationId: string; /** One press was tried and didn't work. */ manual?: boolean; note?: string; onStart: () => void; onSent: (m: Message) => void; onClose: () => void }) {
  const { me } = useAuth()
  const [state, setState] = useState<MeetState | null>(null)
  const [link, setLink] = useState('')
  const { run, busy } = useAction()
  useEffect(() => { loadMeet().then(setState).catch(() => setState({ configured: false, connected: false, ready: false })) }, [])
  const send = () => run(async () => { onSent(await post<Message>(`/conversations/${conversationId}/call`, { url: link.trim() })) }, 'Sent. Everyone can join now.')
  const connect = () => run(async () => { const { url } = await post<{ url: string }>('/meet/start'); try { sessionStorage.setItem('pt:after-meet', `/messages?c=${conversationId}&call=1`) } catch { /* returns to Messages instead */ } location.assign(url) })
  return (
    <Modal title={`Call ${title}`} size="small" onClose={onClose}>
      <div className="call-ask">{!state ? <Loading rows={1} /> : state.ready && !manual ? <>
        <p className="muted">Everyone in the chat gets a Join button.</p>
        <button className="btn" onClick={onStart}><VideoIcon />Start call</button></> : <>
        {note && <p>{note}</p>}
        <a className="btn" href="https://meet.new" target="_blank" rel="noopener noreferrer"><VideoIcon />Start in Google Meet</a>
        <form onSubmit={e => { e.preventDefault(); if (link.trim()) send() }}>
          <label htmlFor="meet-link">Then paste its link here to share it with everyone.</label>
          <span><input id="meet-link" className="input" value={link} onChange={e => setLink(e.target.value)} placeholder="meet.google.com/abc-defg-hij" aria-label="Google Meet link" autoComplete="off" /><button className="btn" disabled={busy || !link.trim()}>Send</button></span></form>
        {me?.isPlatformAdmin && !state.ready ? <Link className="call-more" to="/admin/controls">Set up one-press calls for everyone</Link>
          : state.configured && !state.ready && <button type="button" className="link-btn call-more" disabled={busy} onClick={connect}>Connect my Google account for one-press calls</button>}
      </>}</div>
    </Modal>
  )
}
