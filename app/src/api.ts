// The access token lives only in memory (never localStorage), so a malicious script can't read it from storage.
// The long-lived session is an HttpOnly, SameSite=Strict cookie the browser sends only to /api/auth.

let accessToken: string | null = null
let refreshing: Promise<boolean> | null = null
let lastSession: unknown = null
/** The server said that the session is over. A broken connection says nothing about it. */
let ended = false
const listeners = new Set<(ended: boolean) => void>()

export function setToken(token: string | null) { accessToken = token }
export function getToken() { return accessToken }
/** Ended is false when the server couldn't be asked: then the person may well still be signed in after a reload. */
export function onSignedOut(fn: (ended: boolean) => void) { listeners.add(fn); return () => { listeners.delete(fn) } }

export class ApiError extends Error {
  status: number
  fields: Record<string, string[]>
  code?: string
  constructor(status: number, message: string, fields: Record<string, string[]> = {}, code?: string) {
    super(message); this.status = status; this.fields = fields; this.code = code
  }
}

/** Who this page is showing, from its own pass. */
function memberOf(token: string | null): string | null {
  try { return token ? JSON.parse(atob(token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/'))).mid : null } catch { return null }
}

async function refresh(): Promise<boolean> {
  refreshing ??= (async () => {
    try {
      const memberId = memberOf(accessToken)
      const res = await fetch('/api/auth/refresh', { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ memberId }) })
      ended = res.status === 401
      // Another tab moved this browser to another workspace. Start again there; nothing may go on under the name of the old one.
      if (res.status === 409 && memberId) { location.reload(); return new Promise<boolean>(() => {}) }
      if (!res.ok) return false
      const body = await res.json()
      accessToken = body.accessToken
      lastSession = body
      return true
    } catch { ended = false; return false } finally { setTimeout(() => { refreshing = null }, 0) }
  })()
  return refreshing
}

/** A pass that is still good for a while, for the live connection: it ends with its pass and connects again. */
export async function freshToken(): Promise<string> {
  try { if (accessToken && JSON.parse(atob(accessToken.split('.')[1].replace(/-/g, '+').replace(/_/g, '/'))).exp * 1000 < Date.now() + 30000) await refresh() } catch { /* the server decides */ }
  return accessToken ?? ''
}

/** Restores a session from the refresh cookie after a page reload. Returns the session or null. */
export async function tryRestoreSession<T>(): Promise<T | null> {
  if (await refresh()) return lastSession as T
  if (ended) listeners.forEach(l => l(true)) // it ended while this browser was closed
  return null
}

async function readError(res: Response): Promise<ApiError> {
  let message = res.status === 429 ? 'Too many tries. Please wait a minute.' : 'Something went wrong. Please try again.'
  let fields: Record<string, string[]> = {}
  let code: string | undefined
  try {
    const p = await res.json()
    if (p.errors) { fields = p.errors; message = Object.values(fields).flat()[0] ?? message }
    else if (p.detail) message = p.detail
    else if (p.message) message = p.message
    else if (p.title && res.status < 500) message = p.title
    if (p.title && /^[A-Z_]+$/.test(p.title)) code = p.title
  } catch { /* not JSON */ }
  if (res.status === 403 && message.startsWith('Something')) message = "You don't have permission to do that."
  if (res.status === 404 && message.startsWith('Something')) message = "That isn't here any more."
  return new ApiError(res.status, message, fields, code)
}

/** The owner's console has a sign-in of its own (a cookie), and never sees a member's pass. */
const isOwner = (path: string) => path.startsWith('/platform')
const passFor = (path: string): Record<string, string> => isOwner(path) ? { 'X-Owner': '1' } : accessToken ? { Authorization: `Bearer ${accessToken}` } : {}
let confirmOwner: (() => Promise<void>) | null = null
/** What to do when the server wants to see the owner's passkey again before a change. */
export function onStepUp(fn: () => Promise<void>) { confirmOwner = fn; return () => { if (confirmOwner === fn) confirmOwner = null } }
async function ownerCall(path: string, go: () => Promise<Response>): Promise<Response> {
  let res = await go()
  if (!isOwner(path) || res.ok) return res
  if (res.status === 403 && confirmOwner && (await readError(res.clone())).code === 'STEP_UP') { await confirmOwner(); res = await go() }
  if (res.status === 401 && !path.startsWith('/platform/session')) dispatchEvent(new Event('pt:owner-out'))
  return res
}

export async function api<T = unknown>(path: string, init: RequestInit & { json?: unknown } = {}): Promise<T> {
  const { json, ...rest } = init
  const go = () => fetch('/api' + path, {
    ...rest,
    credentials: 'same-origin',
    headers: {
      ...(json !== undefined ? { 'Content-Type': 'application/json' } : {}),
      ...passFor(path),
      ...rest.headers,
    },
    body: json !== undefined ? JSON.stringify(json) : rest.body,
  })
  let res = await ownerCall(path, go)
  if (res.status === 401 && !path.startsWith('/auth/') && !isOwner(path)) {
    if (await refresh()) res = await go()
    else { accessToken = null; listeners.forEach(l => l(ended)) }
  }
  if (!res.ok) {
    const e = await readError(res)
    if (e.code === 'WORKSPACE_PAUSED') dispatchEvent(new Event('pt:paused'))
    if (e.code === 'SECOND_STEP') dispatchEvent(new Event('pt:second-step'))
    throw e
  }
  if (res.status === 204 || res.status === 202 && !res.headers.get('content-type')?.includes('json')) return undefined as T
  const type = res.headers.get('content-type') ?? ''
  return (type.includes('json') ? res.json() : res.text()) as Promise<T>
}

export const get = <T>(path: string) => api<T>(path)
export const post = <T>(path: string, json?: unknown) => api<T>(path, { method: 'POST', json: json ?? {} })
export const put = <T>(path: string, json: unknown) => api<T>(path, { method: 'PUT', json })
export const patch = <T>(path: string, json: unknown) => api<T>(path, { method: 'PATCH', json })
export const del = <T>(path: string) => api<T>(path, { method: 'DELETE' })

/** Sends bytes and says how many are on their way. fetch can't do that, so this is the older XMLHttpRequest. */
export async function putBytes(path: string, body: Blob | ArrayBuffer, headers: Record<string, string> = {}, onProgress?: (sent: number) => void, signal?: AbortSignal): Promise<void> {
  const go = () => new Promise<Response>((done, fail) => {
    const x = new XMLHttpRequest(), stop = () => x.abort()
    x.open('PUT', '/api' + path); x.timeout = 600_000
    x.setRequestHeader('Content-Type', 'application/octet-stream')
    if (accessToken) x.setRequestHeader('Authorization', `Bearer ${accessToken}`)
    for (const [k, v] of Object.entries(headers)) x.setRequestHeader(k, v)
    x.upload.onprogress = e => onProgress?.(e.loaded)
    x.onload = () => done(new Response(x.status === 204 ? null : x.responseText, { status: x.status, headers: { 'content-type': x.getResponseHeader('content-type') ?? '' } }))
    x.onerror = x.ontimeout = () => fail(new ApiError(0, 'Network problem. Check your connection.'))
    x.onabort = () => fail(new DOMException('Stopped', 'AbortError'))
    x.onloadend = () => signal?.removeEventListener('abort', stop)
    if (signal?.aborted) return fail(new DOMException('Stopped', 'AbortError'))
    signal?.addEventListener('abort', stop)
    x.send(body)
  })
  let res = await go()
  if (res.status === 401 && await refresh()) res = await go()
  if (!res.ok) throw await readError(res)
}

/** Reads a file, or its first bytes, and goes on where it stopped if the connection breaks. */
export async function getFile(path: string, opts: { onProgress?: (done: number, all: number) => void; signal?: AbortSignal; first?: number } = {}): Promise<Blob> {
  const parts: BlobPart[] = []
  let have = 0, all = -1
  for (let tries = 0; ;) {
    try {
      const range: Record<string, string> = have || opts.first ? { Range: `bytes=${have}-${opts.first ? opts.first - 1 : ''}` } : {}
      const go = () => fetch('/api' + path, { credentials: 'same-origin', signal: opts.signal, headers: { ...range, ...(accessToken ? { Authorization: `Bearer ${accessToken}` } : {}) } })
      let res = await go()
      if (res.status === 401 && await refresh()) res = await go()
      if (!res.ok) throw await readError(res)
      if (res.status !== 206 && have) { parts.length = 0; have = 0 }
      if (all < 0) all = Number(res.headers.get('content-length')) || 0
      const from = res.body!.getReader()
      for (;;) { const { done, value } = await from.read(); if (done) break; parts.push(value); have += value.length; tries = 0; opts.onProgress?.(have, all) }
      return new Blob(parts)
    } catch (e) {
      if (e instanceof ApiError || opts.signal?.aborted || ++tries > 5) throw e instanceof ApiError || opts.signal?.aborted ? e : new ApiError(0, 'Network problem. Check your connection.')
      await new Promise(r => setTimeout(r, 1000 * tries))
    }
  }
}

/** Downloads a file from the API with the current session (used for CSV and data exports). */
export async function download(path: string, fallbackName: string) {
  const res = await ownerCall(path, () => fetch('/api' + path, { credentials: 'same-origin', headers: passFor(path) }))
  if (!res.ok) throw await readError(res)
  const name = /filename="?([^";]+)"?/.exec(res.headers.get('content-disposition') ?? '')?.[1] ?? fallbackName
  const url = URL.createObjectURL(await res.blob())
  const a = Object.assign(document.createElement('a'), { href: url, download: name })
  a.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}
