import { useCallback, useEffect, useRef, useState, type RefObject } from 'react'
import { flushSync } from 'react-dom'
import { inspectFile } from '../files/inspect'
import { PickFiles, programsOf, UpRows, useDrop, useSpace } from '../files/parts'
import { useHome, useReturned } from '../files/store'
import { todayIso, useFestival, useToast } from '../lib'
import { EVERYONE, MentionBox } from '../mention'
import type { Member, Quote } from '../types'
import { Icon } from '../ui'
import { QuoteBox } from './Quote'
import { EmojiStickerPanel, LockDialog, SmileIcon } from './parts'
import { detect, extOf, findSecret, MAX_FILE, size } from './secure'
import { MAX_TEXT } from './text'

export interface Draft { key: number; file: File; password: string; days: number; /** Why everyone will be asked to be careful with it. */ note?: string }
export interface Outgoing { body: string; sticker?: string; files: Draft[]; mentionIds?: string[]; mentionAll?: boolean; quote?: Quote }
let draftKey = 0

export interface Unsent { text: string; files: Draft[]; ids?: string[] }

/** The message box. `keep` holds what was typed but not sent, so switching chats doesn't lose it. */
export function Composer({ onSend, onTyping, placeholder, place, dropRef, keep, focus, people, everyone, quote, onQuote }: { /** Where its files go, as in placeOf: they are shown here while they are sent. */ place: string; people: Member[]; /** Offers "everyone" among the mentions, with these words. */ everyone?: string; quote?: Quote; onQuote: (q?: Quote) => void; onSend: (m: Outgoing) => Promise<boolean>; onTyping?: () => void; placeholder: string; dropRef?: RefObject<HTMLElement | null>; keep?: { get: () => Unsent | undefined; set: (x: Unsent) => void }; focus?: boolean }) {
  const [text, setText] = useState(() => keep?.get()?.text ?? '')
  const [files, setFiles] = useState<Draft[]>(() => keep?.get()?.files ?? [])
  const [ids, setIds] = useState<string[]>(() => keep?.get()?.ids ?? [])
  const store = useRef(keep)
  useEffect(() => { store.current?.set({ text, files, ids }) }, [text, files, ids])
  const [busy, setBusy] = useState(false)
  const [panel, setPanel] = useState(false)
  const [locking, setLocking] = useState<Draft | null>(null)
  const [dismissed, setDismissed] = useState('')
  const box = useRef<HTMLTextAreaElement>(null)
  // On touch screens this would throw the keyboard over the chat, so only where there is a mouse.
  const wants = useRef(focus)
  useEffect(() => { if (wants.current && !matchMedia('(hover: none)').matches) box.current?.focus({ preventScroll: true }) }, [])
  // Answering a message: straight on to typing, also on a phone.
  const answers = useRef(quote?.id)
  useEffect(() => { if (quote && quote.id !== answers.current) box.current?.focus({ preventScroll: true }); answers.current = quote?.id }, [quote])
  const typed = useRef(0)
  const toast = useToast()
  const festival = useFestival()
  const ups = useHome(place)
  useReturned(place, useCallback(words => setText(t => (t ? `${words}\n${t}` : words)), []))
  const { data: space } = useSpace()
  const rules = useRef(space)
  useEffect(() => { rules.current = space })

  const add = useCallback((list: File[]) => {
    const ok = list.filter(f => f.size > 0 && f.size <= MAX_FILE)
    if (ok.length < list.length) toast('Files can be up to 99 MB, and not empty.', true)
    void Promise.all(ok.map(async file => ({ file, look: await inspectFile(file, file.name, programsOf(rules.current)) }))).then(all => {
      const no = all.find(x => x.look.verdict === 'Blocked')
      if (no) toast(`${no.file.name}: ${no.look.message}`, true)
      const good = all.filter(x => x.look.verdict !== 'Blocked').map(({ file, look }) => ({ key: ++draftKey, file, password: '', days: 0, note: look.verdict === 'Careful' ? look.message : undefined }))
      setFiles(old => { const next = [...old, ...good]; if (next.length > 10) toast('Send up to 10 files at a time.', true); return next.slice(0, 10) })
    })
  }, [toast])
  const asFile = (content: string, ext: string, protect = false) => {
    const d: Draft = { key: ++draftKey, file: new File([content], ext === 'json' ? 'data.json' : `snippet.${ext}`, { type: ext === 'json' ? 'application/json' : 'text/plain' }), password: '', days: protect ? 1 : 0 }
    setFiles(f => [...f, d].slice(0, 10)); setText('')
    if (protect) setLocking(d)
  }
  useDrop(dropRef, add)

  const send = async (sticker?: string) => {
    if (busy || (!sticker && !text.trim() && !files.length)) return
    setBusy(true)
    const words = text
    // The box empties at once, so the next message can be typed while this one is on its way. It comes back if sending fails.
    if (!sticker) setText('')
    try {
      const ok = await onSend(sticker ? { body: '', sticker, files: [], quote } : { body: words.trim(), files, quote, mentionIds: ids.filter(x => x !== EVERYONE), mentionAll: ids.includes(EVERYONE) })
      if (ok) onQuote()
      if (sticker) { if (ok) setPanel(false) } else if (ok) { setFiles([]); setIds([]); setDismissed('') } else setText(t => (t ? `${words}\n${t}` : words))
    } finally { setBusy(false) }
  }
  const insert = (e: string) => {
    const at = box.current?.selectionStart ?? text.length
    flushSync(() => setText(t => (t.slice(0, at) + e + t.slice(at)).slice(0, MAX_TEXT))) // so that the caret is right before the next letter
    box.current?.setSelectionRange(at + e.length, at + e.length)
  }
  const secret = findSecret(text), found = detect(text)
  const hint = dismissed === text ? null : secret ? 'secret' : found ? 'code' : null
  const close = useCallback(() => setPanel(false), [])
  return (
    <div className="composer-wrap" onKeyDown={e => { if (e.key !== 'Escape' || e.defaultPrevented) return; if (panel) { e.stopPropagation(); setPanel(false) } else if (quote) { e.stopPropagation(); onQuote() } }}>
      {panel && <EmojiStickerPanel today={todayIso()} festival={festival?.key} onEmoji={insert} onSticker={send} onClose={close} />}
      {hint === 'secret' && <div className="hint-bar warn" role="status"><Icon name="lock" size={16} /><span>This looks like it contains {secret}. Everyone in this chat could copy it.</span>
        <button type="button" className="btn small" onClick={() => asFile(found?.content ?? text, found?.ext ?? 'txt', true)}>Lock with a password</button><button type="button" className="btn small ghost" onClick={() => setDismissed(text)}>Send anyway</button></div>}
      {hint === 'code' && found && <div className="hint-bar" role="status"><Icon name="list" size={16} /><span>This looks like {found.label}.</span>
        <button type="button" className="btn small" onClick={() => asFile(found.content, found.ext)}>Send as .{found.ext} file</button><button type="button" className="btn small ghost" onClick={() => setDismissed(text)}>Keep as text</button></div>}
      {quote && <div className="quote-bar"><QuoteBox q={quote} /><button type="button" className="icon-btn plain" aria-label="Don't quote" title="Don't quote" onClick={() => onQuote()}><Icon name="x" size={16} /></button></div>}
      <UpRows ups={ups} />
      {files.length > 0 && <div className="drafts">{files.map(d => <div key={d.key} className="draft">
        <span className={'file-kind' + (d.password ? ' locked' : '')}>{d.password ? <Icon name="lock" size={16} /> : extOf(d.file.name) || 'file'}</span>
        <span className="draft-name"><b>{d.file.name}</b><span className="small muted">{size(d.file.size)}{d.note && <span className="draft-note" title={d.note}> · be careful</span>}{d.password && ' · locked'}{d.days > 0 && ` · erased after ${d.days} day${d.days > 1 ? 's' : ''}`}</span></span>
        <button type="button" className="btn small ghost" onClick={() => setLocking(d)}>{d.password ? 'Change' : 'Protect'}</button>
        <button type="button" className="icon-btn plain" aria-label={`Remove ${d.file.name}`} onClick={() => setFiles(f => f.filter(x => x.key !== d.key))}><Icon name="x" size={16} /></button></div>)}</div>}
      <form className="composer" onMouseDown={e => { if ((e.target as HTMLElement).closest('button') && document.activeElement === box.current) e.preventDefault() /* keeps a phone's keyboard open */ }} onSubmit={e => { e.preventDefault(); send() }}>
        <PickFiles className="icon-btn plain" onPick={add}><Icon name="plus" /></PickFiles>
        <MentionBox boxRef={box} value={text} mentionIds={ids} people={people} everyone={everyone} placeholder={placeholder} aria-label={placeholder} rows={1}
          onChange={(t, who) => { setText(t.slice(0, MAX_TEXT)); setIds(who); if (Date.now() - typed.current > 2500) { typed.current = Date.now(); onTyping?.() } }}
          onPaste={e => {
            const f = [...e.clipboardData.files]; if (f.length) { e.preventDefault(); add(f); return }
            const t = e.clipboardData.getData('text')
            if (t.length + text.length > MAX_TEXT) { e.preventDefault(); const k = detect(t); if (findSecret(t)) asFile(k?.content ?? t, k?.ext ?? 'txt', true); else asFile(k?.content ?? t, k?.ext ?? 'txt'); toast('That was long, so it became a file.') }
          }}
          onKeyDown={e => { if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing && !matchMedia('(hover: none)').matches) { e.preventDefault(); if (hint !== 'secret') send() } }} />
        <button type="button" data-panel-button className="icon-btn plain" aria-label="Emoji and stickers" title="Emoji and stickers" aria-expanded={panel} onClick={() => setPanel(p => !p)}><SmileIcon /></button>
        <button className="send-btn" disabled={(!text.trim() && !files.length) || busy || hint === 'secret'} aria-label="Send" title="Send"><Icon name="send" size={18} /></button>
      </form>
      {locking && <LockDialog name={locking.file.name} password={locking.password} days={locking.days} onClose={() => setLocking(null)}
        onSave={(password, days) => { setFiles(f => f.map(x => x.key === locking.key ? { ...x, password, days } : x)); setLocking(null) }} />}
    </div>
  )
}
