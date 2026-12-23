import { useSyncExternalStore } from 'react'
import { beforeSignOut } from '../lib'
import type { Quote } from '../types'
import { findSecret } from './secure'

/* What was typed and not sent, by chat. Only in this browser, by person and workspace, and gone when they sign out. */
export interface Saved { text: string; ids?: string[]; quote?: Quote }
type All = Record<string, Saved>
const PREFIX = 'pt:drafts:'
let owner = '', all: All = {}, late: ReturnType<typeof setTimeout> | undefined
const listeners = new Set<() => void>()

function write() {
  clearTimeout(late); late = undefined
  if (!owner) return
  // A password someone is about to lock into a file isn't left lying around: it stays for this visit only.
  const safe = Object.entries(all).filter(([, d]) => !findSecret(d.text)).slice(-100)
  try { if (safe.length) localStorage.setItem(PREFIX + owner, JSON.stringify(Object.fromEntries(safe))); else localStorage.removeItem(PREFIX + owner) } catch { /* private window: kept until a reload */ }
}
addEventListener('pagehide', () => { if (late) write() })
beforeSignOut.push(async () => {
  clearTimeout(late); late = undefined; owner = ''; all = {}
  try { Object.keys(localStorage).filter(k => k.startsWith(PREFIX)).forEach(k => localStorage.removeItem(k)) } catch { /* nothing stored */ }
})

/** Whose drafts these are: the membership, so each workspace has its own. */
export function draftsOf(member: string) {
  if (owner === member) return
  if (late) write()
  owner = member; all = {}
  try { all = JSON.parse(localStorage.getItem(PREFIX + member) ?? '{}') as All } catch { /* start empty */ }
}
export const threadKey = (id: string) => 't:' + id
export const draft = (key: string): Saved | undefined => all[key]
export function setDraft(key: string, d: Saved) {
  const had = all[key]
  if (had ? had.text === d.text && had.quote?.id === d.quote?.id && String(had.ids ?? '') === String(d.ids ?? '') : !d.text && !d.quote) return
  const rest = { ...all }; delete rest[key]
  all = d.text.trim() || d.quote ? { ...rest, [key]: d } : rest
  late ??= setTimeout(() => { write(); listeners.forEach(f => f()) }, 300)
}
const listen = (f: () => void) => { listeners.add(f); return () => { listeners.delete(f) } }
export const useDrafts = () => useSyncExternalStore(listen, () => all)
