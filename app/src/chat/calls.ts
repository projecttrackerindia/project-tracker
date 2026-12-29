import { get } from '../api'

/** ready: one press starts a call. connected: through your own Google account. */
export interface MeetState { configured: boolean; connected: boolean; ready: boolean }

let ready = false
export const loadMeet = async () => { const s = await get<MeetState>('/meet'); ready = s.ready; return s }

/** Browsers only allow a new tab at the very moment of the press, so it opens first and gets its address once the meeting exists. */
export function openCallTab(): Window | null {
  const w = window.open('', '_blank')
  if (!w) return null
  try {
    w.opener = null
    w.document.title = 'Starting your call'
    w.document.body.textContent = 'Starting your call…'
    w.document.body.style.cssText = 'margin:0;height:100vh;display:grid;place-items:center;font:600 20px system-ui,sans-serif'
  } catch { /* only decoration */ }
  return w
}
/** False when there is no tab any more, so the caller has to offer the link instead. */
export function sendTab(tab: Window | null, url: string) {
  if (!tab || tab.closed) return false
  try { tab.location.replace(url); return true } catch { return false }
}

let waiting: { tab: Window | null; at: number } | null = null
/** For "Call" links on other pages: put this on the link's onClick, and Messages starts the call as it opens. */
export function callFromLink(e: { ctrlKey: boolean; metaKey: boolean; shiftKey: boolean }) {
  if (ready && !e.ctrlKey && !e.metaKey && !e.shiftKey) waiting = { tab: openCallTab(), at: Date.now() }
}
/** The press that led here, once. An address alone never starts a call: someone could send it to you. */
export function takePress() { const w = waiting; waiting = null; return w && Date.now() - w.at < 15_000 ? w : null }
export const callReady = () => ready

/** Stops the ringing for a call, in every tab. */
export const answered = (id: string) => dispatchEvent(new CustomEvent('pt:call-answered', { detail: id }))
