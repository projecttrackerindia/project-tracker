import { useCallback, useEffect, useSyncExternalStore } from 'react'
import { ApiError, del, get, post, putBytes } from '../api'
import { extOf, lock } from '../chat/secure'
import type { Attachment, Message } from '../types'
import { makeThumb } from './show'

/* Everything on its way up, for the whole app. It lives outside the pages, so walking around doesn't stop it, and on this
   device's disk (IndexedDB), so a reload or a closed tab can go on where it stopped. */

export type Where = { chat: string; thread?: string } | { task: string }
export const placeOf = (w: Where) => ('task' in w ? `task:${w.task}` : `chat:${w.chat}${w.thread ? `:${w.thread}` : ''}`)

/** waiting: its turn comes. offline: goes on by itself. paused, failed: goes on when asked. done: here, waiting for the rest of its message. */
export type Stage = 'locking' | 'waiting' | 'sending' | 'offline' | 'paused' | 'failed' | 'done' | 'blocked'
export interface Up {
  key: string; batch: string; name: string; size: number; stage: Stage; sent: number
  /** Bytes a second over the last few seconds. */ speed: number; note: string; id?: string; restored?: boolean
}
/** What else the message carries, sent along with it. */
export interface Extra { mentionIds?: string[]; mentionAll?: boolean; quoteOf?: string }
/** What was sent together: one message with its files, or files for one task. */
export interface Batch { key: string; where: Where; label: string; body: string; extra?: Extra; posting: boolean; note: string }

interface Job extends Up { file: Blob | null; type: string; days: number; locked: boolean; stop: AbortController | null; unlock?: () => void; samples: [number, number][]; at: number }
interface Saved { key: string; member: string; batch: Omit<Batch, 'posting' | 'note'>; name: string; size: number; type: string; days: number; locked: boolean; id?: string; done: boolean; file: Blob | null; at: number }

const jobs = new Map<string, Job>(), batches = new Map<string, Batch>()
let member = ''
const FILES_AT_ONCE = 2, PARTS_AT_ONCE = 3, KEEP_DAYS = 7

/* ---------------- For the screens ---------------- */
export interface Snapshot { ups: Up[]; batches: Map<string, Batch>; homes: ReadonlySet<string> }
let shot: Snapshot = { ups: [], batches: new Map(), homes: new Set() }
const watchers = new Set<() => void>(), homes = new Map<string, number>()
let soon = 0
function show(now = true) {
  const go = () => {
    clearTimeout(soon); soon = 0
    shot = { ups: [...jobs.values()].map(({ key, batch, name, size, stage, sent, speed, note, id, restored }) => ({ key, batch, name, size, stage, sent, speed, note, id, restored })), batches: new Map(batches), homes: new Set(homes.keys()) }
    watchers.forEach(f => f())
  }
  if (now) go(); else if (!soon) soon = window.setTimeout(go, 150)
}
const watch = (f: () => void) => { watchers.add(f); return () => { watchers.delete(f) } }
export const useUploads = () => useSyncExternalStore(watch, () => shot)
/** The place shows its own uploads while it is open, so the tray leaves them out. */
export function useHome(place: string) {
  useEffect(() => {
    homes.set(place, (homes.get(place) ?? 0) + 1); show()
    return () => { const n = homes.get(place)! - 1; if (n) homes.set(place, n); else homes.delete(place); show() }
  }, [place])
  const { ups, batches: all } = useUploads()
  return ups.filter(u => { const b = all.get(u.batch); return b && placeOf(b.where) === place })
}

/** Words of a message whose files were all cancelled: they go back to the message box. */
const returned = new Map<string, string>()
export function useReturned(place: string, take: (text: string) => void) {
  const look = useCallback(() => { const t = returned.get(place); if (t) { returned.delete(place); take(t) } }, [place, take])
  useEffect(() => { look(); addEventListener('pt:returned', look); return () => removeEventListener('pt:returned', look) }, [look])
}

/* ---------------- On this device ---------------- */
let opened: Promise<IDBDatabase> | null = null
const disk = () => (opened ??= new Promise((ok, no) => { const r = indexedDB.open('pt-uploads', 1); r.onupgradeneeded = () => r.result.createObjectStore('files', { keyPath: 'key' }); r.onsuccess = () => ok(r.result); r.onerror = () => no(r.error) }))
async function onDisk<T>(mode: IDBTransactionMode, f: (s: IDBObjectStore) => IDBRequest<T>): Promise<T | undefined> {
  // Private windows and full disks: uploads still work, they just can't survive a reload.
  try { const db = await disk(); return await new Promise((ok, no) => { const r = f(db.transaction('files', mode).objectStore('files')); r.onsuccess = () => ok(r.result); r.onerror = () => no(r.error) }) } catch { return undefined }
}
function save(j: Job) {
  const b = batches.get(j.batch)
  if (!b || !jobs.has(j.key) || !member) return
  const { key, where, label, body, extra } = b
  void onDisk('readwrite', s => s.put({ key: j.key, member, batch: { key, where, label, body, extra }, name: j.name, size: j.size, type: j.type, days: j.days, locked: j.locked, id: j.id, done: j.stage === 'done', file: j.stage === 'done' ? null : j.file, at: j.at } satisfies Saved))
}
/** One tab works on a file. Others see that it is taken and leave it alone. */
function claim(j: Job) { navigator.locks?.request(`pt-up:${j.key}`, () => new Promise<void>(free => { j.unlock = free })).catch(() => {}) }
function drop(j: Job) { j.stop?.abort(); j.unlock?.(); jobs.delete(j.key); void onDisk('readwrite', s => s.delete(j.key)) }

/** Called with the signed-in person. Brings back what a reload interrupted; it waits until they say to go on. */
export async function openFor(id: string) {
  if (member === id) return
  close(); member = id
  const all = await onDisk('readonly', s => s.getAll() as IDBRequest<Saved[]>) ?? []
  const taken = new Set((await navigator.locks?.query().catch(() => null))?.held?.map(l => l.name) ?? [])
  if (member !== id) return
  for (const x of all.sort((a, b) => a.at - b.at)) {
    if (Date.now() - x.at > KEEP_DAYS * 86400000) { void onDisk('readwrite', s => s.delete(x.key)); continue }
    if (x.member !== id || jobs.has(x.key) || taken.has(`pt-up:${x.key}`)) continue
    if (!batches.has(x.batch.key)) batches.set(x.batch.key, { ...x.batch, posting: false, note: '' })
    const j: Job = { key: x.key, batch: x.batch.key, name: x.name, size: x.size, type: x.type, days: x.days, locked: x.locked, id: x.id, file: x.file, at: x.at, stage: x.done ? 'done' : x.file ? 'paused' : 'failed', note: x.done || x.file ? '' : 'Please add this file again.', sent: x.done ? x.size : 0, speed: 0, restored: true, stop: null, samples: [] }
    jobs.set(j.key, j); claim(j)
    // How far it had come is known by the server.
    if (!x.done && x.id) get<Started>(`/uploads/${x.id}`).then(up => { if (jobs.get(j.key) === j && j.stage === 'paused') { j.sent = Math.min(j.size, Object.keys(up.have).length * up.partBytes); show() } }).catch(() => {})
  }
  show()
}
/** Stops everything here. What is on disk stays for the same person's next visit, unless they signed out. */
export function close(forget = false) {
  for (const j of jobs.values()) { j.stop?.abort(); j.unlock?.(); if (forget) void onDisk('readwrite', s => s.delete(j.key)) }
  jobs.clear(); batches.clear(); returned.clear(); member = ''; show()
}
addEventListener('pt:signed-out', () => close(true))
addEventListener('online', () => { for (const j of jobs.values()) if (j.stage === 'offline') { j.stage = 'waiting'; j.note = '' } show(); pump() })

/* ---------------- What people do ---------------- */
export interface Chosen { file: File; password?: string; days?: number }
export function send(where: Where, label: string, body: string, files: Chosen[], extra?: Extra) {
  const b: Batch = { key: crypto.randomUUID(), where, label, body, extra, posting: false, note: '' }
  batches.set(b.key, b)
  for (const { file, password, days } of files) {
    const j: Job = { key: crypto.randomUUID(), batch: b.key, name: file.name, size: file.size, type: file.type || 'application/octet-stream', days: days ?? 0, locked: !!password, file, stage: 'waiting', sent: 0, speed: 0, note: '', stop: null, samples: [], at: Date.now() + jobs.size / 1000 }
    jobs.set(j.key, j); claim(j)
    if (!password) { save(j); continue }
    // Locked before anything touches the disk or the network. The password itself is never kept.
    j.stage = 'locking'; j.file = null
    lock(file, password).then(box => { if (!jobs.has(j.key)) return; j.file = box; j.size = box.size; j.stage = 'waiting'; save(j); show(); pump() }, () => { j.stage = 'failed'; j.note = 'This file couldn\u2019t be locked. Please add it again.'; show() })
  }
  show(); pump()
}
export function pause(key: string) { const j = jobs.get(key); if (!j || !['sending', 'waiting', 'offline'].includes(j.stage)) return; j.stage = 'paused'; j.speed = 0; j.stop?.abort(); show(); pump() }
export function resume(key: string) { const j = jobs.get(key); if (!j?.file || !['paused', 'failed'].includes(j.stage)) return; j.stage = 'waiting'; j.note = ''; for (const x of jobs.values()) if (x.batch === j.batch) x.restored = false; show(); pump() }
export function resumeAll() {
  for (const j of [...jobs.values()]) { j.restored = false; if (j.stage === 'paused') resume(j.key) }
  for (const b of [...batches.values()]) void settle(b.key)
  show()
}
export function cancel(key: string) {
  const j = jobs.get(key)
  if (!j) return
  drop(j)
  if (j.id) (j.stage === 'done' || j.stage === 'blocked' ? del(`/attachments/${j.id}`) : del(`/uploads/${j.id}`)).catch(() => {}) // the server clears it itself within a day
  const b = batches.get(j.batch)
  if (b && ![...jobs.values()].some(x => x.batch === b.key)) {
    batches.delete(b.key)
    if (b.body) { const p = placeOf(b.where); returned.set(p, [returned.get(p), b.body].filter(Boolean).join('\n')); dispatchEvent(new Event('pt:returned')) }
  } else void settle(j.batch)
  show(); pump()
}
export const cancelAll = () => { for (const k of [...jobs.keys()]) cancel(k) }
export function retryPost(batch: string) { const b = batches.get(batch); if (b) { b.note = ''; void settle(batch) } }

/* ---------------- The work ---------------- */
function pump() {
  for (const j of jobs.values()) {
    if ([...jobs.values()].filter(x => x.stage === 'sending').length >= FILES_AT_ONCE) return
    if (j.stage === 'waiting' && j.file && !j.stop) void run(j)
  }
}
const wait = (ms: number, signal: AbortSignal) => new Promise<void>((ok, no) => { const t = setTimeout(ok, ms); signal.addEventListener('abort', () => { clearTimeout(t); no(new DOMException('Stopped', 'AbortError')) }, { once: true }) })
const hex = (b: ArrayBuffer) => [...new Uint8Array(b)].map(x => x.toString(16).padStart(2, '0')).join('')
const sha = (b: BufferSource) => crypto.subtle.digest('SHA-256', b)

/** Tries again after a broken connection or "slow down", waiting longer each time. Anything else is a real answer. */
async function stubborn<T>(f: () => Promise<T>, signal: AbortSignal): Promise<T> {
  for (let n = 0; ; n++) {
    try { return await f() } catch (e) {
      const again = e instanceof ApiError ? e.status === 0 || e.status === 429 || e.status >= 500 : e instanceof TypeError
      if (!again || n >= 6 || signal.aborted || !navigator.onLine) throw e
      await wait(e instanceof ApiError && e.status === 429 ? 8000 : Math.min(1000 * 2 ** n, 15000), signal)
    }
  }
}

interface Started { id: string; partBytes: number; parts: number; have: Record<string, string>; state: string }
async function run(j: Job) {
  const stop = (j.stop = new AbortController()), { signal } = stop, where = batches.get(j.batch)!.where, file = j.file!
  j.stage = 'sending'; j.samples = []; show()
  try {
    let up: Started | null = null
    if (j.id) up = await stubborn(() => get<Started>(`/uploads/${j.id}`), signal).catch(e => { if (e instanceof ApiError && e.status === 404) return null; throw e })
    if (!up) {
      const target = 'task' in where ? { taskId: where.task } : { conversationId: where.chat }
      up = await stubborn(() => post<Started>('/uploads', { ...target, name: j.name, size: file.size, type: j.type, locked: j.locked, expiresInDays: j.days || null }), signal)
      if (!jobs.has(j.key)) { del(`/uploads/${up.id}`).catch(() => {}); return } // cancelled in that very moment
      j.id = up.id; save(j)
      if (!j.locked && ['png', 'jpg', 'jpeg', 'gif', 'webp', 'heic', 'heif', 'avif', 'bmp'].includes(extOf(j.name))) {
        const t = await makeThumb(file)
        if (t) await putBytes(`/uploads/${up.id}/thumb`, t, {}, undefined, signal).catch(() => { signal.throwIfAborted() })
      }
    }
    if (up.state === 'Uploading') {
      const { partBytes, parts, have, id } = up, done = Array.from<number>({ length: parts }).fill(0), marks: ArrayBuffer[] = []
      const tell = () => {
        j.sent = done.reduce((a, b) => a + b, 0)
        const now = Date.now(); j.samples.push([now, j.sent]); while (j.samples.length > 2 && now - j.samples[0][0] > 5000) j.samples.shift()
        const [t0, s0] = j.samples[0]; j.speed = now - t0 > 400 ? Math.max(0, (j.sent - s0) / (now - t0) * 1000) : j.speed
        show(false)
      }
      for (const n of Object.keys(have)) done[+n] = Math.min(partBytes, file.size - +n * partBytes) // shown at once, checked below
      tell(); j.samples = []
      const pulse = setInterval(tell, 1000) // so a stalled line shows as slow, not as its last good moment
      let next = 0
      const worker = async () => {
        while (next < parts) {
          const n = next++
          signal.throwIfAborted()
          const piece = file.slice(n * partBytes, (n + 1) * partBytes)
          const bytes = await piece.arrayBuffer().catch(() => { throw new ApiError(400, 'This file can\u2019t be read any more. Please add it again.') })
          const mark = hex(marks[n] = await sha(bytes))
          if (have[n] === mark) continue
          await stubborn(() => { done[n] = 0; return putBytes(`/uploads/${id}/parts/${n}`, piece, { 'X-Part-Sha256': mark }, x => { done[n] = Math.min(x, piece.size); tell() }, signal) }, signal)
          done[n] = piece.size; tell()
        }
      }
      // If one stops, all stop.
      await Promise.all(Array.from({ length: Math.min(PARTS_AT_ONCE, parts) }, worker)).catch(e => { if (!signal.aborted) stop.abort(); throw e }).finally(() => clearInterval(pulse))
      const all = new Uint8Array(marks.length * 32); marks.forEach((m, i) => all.set(new Uint8Array(m), i * 32))
      j.id = id; j.sent = file.size; j.speed = 0; show()
      finished(j, await stubborn(async () => post<Attachment>(`/uploads/${id}/finish`, { sha256: hex(await sha(all)) }), new AbortController().signal), where)
    } else finished(j, await stubborn(() => post<Attachment>(`/uploads/${j.id}/finish`, {}), signal), where)
  } catch (e) {
    if (!jobs.has(j.key) || (j.stage as Stage) === 'paused') return // asked for
    j.speed = 0
    const net = !(e instanceof ApiError) || e.status === 0 || e.status >= 500 || e.status === 429
    if (net && !navigator.onLine) { j.stage = 'offline'; j.note = '' } else { j.stage = 'failed'; j.note = net ? 'The connection broke.' : (e as ApiError).message }
    if (e instanceof ApiError && e.code === 'FILE_CHANGED') { del(`/uploads/${j.id}`).catch(() => {}); j.id = undefined; save(j) }
  } finally { if (j.stop === stop) j.stop = null; show(); pump() }
}

function finished(j: Job, file: Attachment, where: Where) {
  if (!jobs.has(j.key)) return
  if (file.state === 'Blocked') { j.stage = 'blocked'; j.note = file.note || 'This file was blocked and erased.'; j.file = null; void onDisk('readwrite', s => s.delete(j.key)); return }
  j.stage = 'done'
  if ('task' in where) { drop(j); if (![...jobs.values()].some(x => x.batch === j.batch)) batches.delete(j.batch); dispatchEvent(new CustomEvent('pt:file-added', { detail: where.task })); return }
  j.file = null; save(j)
  void settle(j.batch)
}

/** Sends the message once all of its files are here. */
async function settle(key: string) {
  const b = batches.get(key), mine = [...jobs.values()].filter(j => j.batch === key)
  if (!b || !('chat' in b.where) || b.posting || !mine.length || mine.some(j => j.stage !== 'done' || j.restored)) return
  b.posting = true; b.note = ''; show()
  try {
    const m = await stubborn(() => post<Message>(`/conversations/${(b.where as { chat: string }).chat}/messages`, { body: b.body, attachmentIds: mine.map(j => j.id), parentMessageId: (b.where as { thread?: string }).thread, clientId: b.key, ...b.extra }), new AbortController().signal)
    mine.forEach(drop); batches.delete(key)
    dispatchEvent(new CustomEvent('pt:sent', { detail: m }))
  } catch (e) { b.posting = false; b.note = e instanceof ApiError ? e.message : 'Network problem. Check your connection.' }
  show()
}
