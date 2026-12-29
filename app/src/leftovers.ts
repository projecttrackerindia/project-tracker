/* What this browser keeps for someone who is signed in: messages being written, messages and files on their way, and recent choices.
   All of it goes when the session ends, however it ends: the button, another device, or time. Settings of the device itself stay. */

const DRAFTS = 'pt:drafts:', RECENT = 'pt:recent:', OUTBOX = 'pt:outbox'

let opened: Promise<IDBDatabase> | null = null
/** Files on their way (files/store.ts). Opened here, so they can be cleared without loading the rest. */
export const disk = () => (opened ??= new Promise((ok, no) => { const r = indexedDB.open('pt-uploads', 1); r.onupgradeneeded = () => r.result.createObjectStore('files', { keyPath: 'key' }); r.onsuccess = () => ok(r.result); r.onerror = () => no(r.error) }))

/** Call when nobody is signed in any more. The parts that are loaded hear it first and let go of what they hold in memory. */
export function forgetPerson() {
  dispatchEvent(new Event('pt:signed-out'))
  try { Object.keys(localStorage).filter(k => k.startsWith(DRAFTS) || k.startsWith(RECENT)).forEach(k => localStorage.removeItem(k)) } catch { /* nothing stored */ }
  try { sessionStorage.removeItem(OUTBOX) } catch { /* nothing stored */ }
  disk().then(db => db.transaction('files', 'readwrite').objectStore('files').clear()).catch(() => { /* private window: nothing stored */ })
  // The server lets go of this browser with the session; this stops the browser's side.
  navigator.serviceWorker?.getRegistration().then(r => r?.pushManager?.getSubscription()).then(s => s?.unsubscribe()).catch(() => {})
}
