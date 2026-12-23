// The access token lives only in memory (never localStorage), so a malicious script can't read it from storage.
// The long-lived session is an HttpOnly, SameSite=Strict cookie the browser sends only to /api/auth.

let accessToken: string | null = null
let refreshing: Promise<boolean> | null = null
let lastSession: unknown = null
const listeners = new Set<() => void>()

export function setToken(token: string | null) { accessToken = token }
export function getToken() { return accessToken }
export function onSignedOut(fn: () => void) { listeners.add(fn); return () => { listeners.delete(fn) } }

export class ApiError extends Error {
  status: number
  fields: Record<string, string[]>
  code?: string
  constructor(status: number, message: string, fields: Record<string, string[]> = {}, code?: string) {
    super(message); this.status = status; this.fields = fields; this.code = code
  }
}

async function refresh(): Promise<boolean> {
  refreshing ??= (async () => {
    try {
      const res = await fetch('/api/auth/refresh', { method: 'POST', credentials: 'same-origin' })
      if (!res.ok) return false
      const body = await res.json()
      accessToken = body.accessToken
      lastSession = body
      return true
    } catch { return false } finally { setTimeout(() => { refreshing = null }, 0) }
  })()
  return refreshing
}

/** A pass that is still good for a while, for the live connection: it ends with its pass and connects again. */
export async function freshToken(): Promise<string> {
  try { if (accessToken && JSON.parse(atob(accessToken.split('.')[1].replace(/-/g, '+').replace(/_/g, '/'))).exp * 1000 < Date.now() + 30000) await refresh() } catch { /* the server decides */ }
  return accessToken ?? ''
}

/** Restores a session from the refresh cookie after a page reload. Returns the session or null. */
export async function tryRestoreSession<T>(): Promise<T | null> { return (await refresh()) ? (lastSession as T) : null }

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

export async function api<T = unknown>(path: string, init: RequestInit & { json?: unknown } = {}): Promise<T> {
  const { json, ...rest } = init
  const go = () => fetch('/api' + path, {
    ...rest,
    credentials: 'same-origin',
    headers: {
      ...(json !== undefined ? { 'Content-Type': 'application/json' } : {}),
      ...(accessToken ? { Authorization: `Bearer ${accessToken}` } : {}),
      ...rest.headers,
    },
    body: json !== undefined ? JSON.stringify(json) : rest.body,
  })
  let res = await go()
  if (res.status === 401 && !path.startsWith('/auth/')) {
    if (await refresh()) res = await go()
    else { accessToken = null; listeners.forEach(l => l()) }
  }
  if (!res.ok) {
    const e = await readError(res)
    if (e.code === 'WORKSPACE_PAUSED') dispatchEvent(new Event('pt:paused'))
    throw e
  }
  if (res.status === 202 || res.status === 204) return undefined as T
  const type = res.headers.get('content-type') ?? ''
  return (type.includes('json') ? res.json() : res.text()) as Promise<T>
}

export const get = <T>(path: string) => api<T>(path)
export const post = <T>(path: string, json?: unknown) => api<T>(path, { method: 'POST', json: json ?? {} })
export const put = <T>(path: string, json: unknown) => api<T>(path, { method: 'PUT', json })
export const patch = <T>(path: string, json: unknown) => api<T>(path, { method: 'PATCH', json })
export const del = <T>(path: string) => api<T>(path, { method: 'DELETE' })

/** Reads a file's bytes, renewing the session first if needed. */
export async function getBytes(path: string): Promise<ArrayBuffer> {
  const go = () => fetch('/api' + path, { credentials: 'same-origin', headers: accessToken ? { Authorization: `Bearer ${accessToken}` } : {} })
  let res = await go()
  if (res.status === 401 && await refresh()) res = await go()
  if (!res.ok) throw await readError(res)
  return res.arrayBuffer()
}

/** Downloads a file from the API with the current session (used for CSV and data exports). */
export async function download(path: string, fallbackName: string) {
  const res = await fetch('/api' + path, { headers: accessToken ? { Authorization: `Bearer ${accessToken}` } : {} })
  if (!res.ok) throw await readError(res)
  const name = /filename="?([^";]+)"?/.exec(res.headers.get('content-disposition') ?? '')?.[1] ?? fallbackName
  const url = URL.createObjectURL(await res.blob())
  const a = Object.assign(document.createElement('a'), { href: url, download: name })
  a.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}
