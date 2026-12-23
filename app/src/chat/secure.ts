// Password-locked files and "what did you just paste?" helpers. All of this runs in the browser.

/* ---------------- Password lock ----------------
   First layout: "PTLOCK1" | salt (16) | iv (12) | AES-256-GCM ciphertext. The key comes from the password (PBKDF2, 600,000 rounds),
   so the file can only be opened with the password. We never receive the password and cannot recover it. */
const MAGIC = new TextEncoder().encode('PTLOCK1')
const ROUNDS = 600_000

async function keyFrom(password: string, salt: Uint8Array<ArrayBuffer>) {
  const base = await crypto.subtle.importKey('raw', new TextEncoder().encode(password.normalize('NFKC')), 'PBKDF2', false, ['deriveKey'])
  return crypto.subtle.deriveKey({ name: 'PBKDF2', hash: 'SHA-256', salt, iterations: ROUNDS }, base, { name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt'])
}

/* "PTLOCK2" is for files of any size: "PTLOCK2" | salt (16) | file size (8) | then for each 4 MB: iv (12) | ciphertext.
   The number of the piece and the size of the whole file are bound in, so pieces can't be swapped or cut off. Older files still open. */
const MAGIC2 = new TextEncoder().encode('PTLOCK2'), PIECE = 4 * 1048576
const bind = (n: number, size: number) => { const v = new DataView(new ArrayBuffer(12)); v.setUint32(0, n); v.setBigUint64(4, BigInt(size)); return v }

export async function lock(data: Blob, password: string): Promise<Blob> {
  const salt = crypto.getRandomValues(new Uint8Array(16)), key = await keyFrom(password, salt)
  const out: BlobPart[] = [MAGIC2, salt, bind(0, data.size).buffer.slice(4)]
  for (let n = 0; n * PIECE < data.size; n++) {
    const iv = crypto.getRandomValues(new Uint8Array(12))
    // A Blob for each piece, so the browser can keep a big file on disk.
    out.push(new Blob([iv, await crypto.subtle.encrypt({ name: 'AES-GCM', iv, additionalData: bind(n, data.size) }, key, await data.slice(n * PIECE, (n + 1) * PIECE).arrayBuffer())]))
  }
  return new Blob(out)
}

/** Returns the file, or null when the password is wrong. */
export async function unlock(box: Blob, password: string): Promise<Blob | null> {
  const n = MAGIC.length, head = new Uint8Array(await box.slice(0, n + 28).arrayBuffer()), is = (m: Uint8Array) => m.every((x, i) => head[i] === x)
  if (is(MAGIC2)) {
    const size = Number(new DataView(head.buffer).getBigUint64(n + 16)), key = await keyFrom(password, head.slice(n, n + 16)), out: Blob[] = []
    for (let i = 0, at = n + 24; i * PIECE < size; i++) {
      const len = 28 + Math.min(PIECE, size - i * PIECE), piece = await box.slice(at, at + len).arrayBuffer(); at += len
      try { out.push(new Blob([await crypto.subtle.decrypt({ name: 'AES-GCM', iv: new Uint8Array(piece, 0, 12), additionalData: bind(i, size) }, key, new Uint8Array(piece, 12))])) }
      catch { if (i === 0) return null; throw new Error('This file is damaged.') }
    }
    return new Blob(out)
  }
  if (!is(MAGIC)) throw new Error('This file is damaged.')
  const key = await keyFrom(password, head.slice(n, n + 16))
  try { return new Blob([await crypto.subtle.decrypt({ name: 'AES-GCM', iv: head.slice(n + 16, n + 28), additionalData: MAGIC }, key, await box.slice(n + 28).arrayBuffer())]) } catch { return null }
}

/** Easy to read out on a call: no 0/O or 1/l/I. About 80 bits, so it can't be guessed. */
export function suggestPassword() {
  const abc = 'abcdefghjkmnpqrstuvwxyz23456789'
  const pick = () => { for (;;) { const v = crypto.getRandomValues(new Uint8Array(1))[0]; if (v < 248) return abc[v % 31] } }
  return Array.from({ length: 4 }, () => Array.from({ length: 4 }, pick).join('')).join('-')
}

/* ---------------- Pasted text ---------------- */
export function parseJson(text: string): string | null {
  const t = text.trim()
  if (!/^[[{]/.test(t)) return null
  try { return JSON.stringify(JSON.parse(t), null, 2) } catch { return null }
}

const LANGUAGES: [RegExp, string, string][] = [
  [/^\s*(SELECT|INSERT INTO|UPDATE|DELETE FROM|CREATE TABLE|ALTER TABLE)\b[\s\S]*\b(FROM|VALUES|SET|TABLE)\b/i, 'sql', 'SQL'],
  [/^\s*<\?xml|^\s*<(\w+)[^>]*>[\s\S]*<\/\1>\s*$/, 'xml', 'XML'],
  [/^\s*(#!\/bin\/(ba)?sh|(sudo|curl|npm|docker|git|kubectl) \S+)/m, 'sh', 'shell'],
  [/^\s*(def \w+\(.*\):|from \w[\w.]* import |import \w+$)/m, 'py', 'Python'],
  [/^\s*(using [\w.]+;|namespace [\w.]+|public (sealed |static |partial )*(class|record|interface|async|void))/m, 'cs', 'C#'],
  [/^\s*(import .* from ['"]|export (default |const |function )|const \w+ = |let \w+ = |function \w+\(|\w+\s*=>\s*[{(])/m, 'js', 'JavaScript'],
  [/^\s*[.#]?[\w-]+\s*\{[^}]*:[^}]*;/m, 'css', 'CSS'],
  [/^(\w[\w-]*:.*\n){2,}/m, 'yaml', 'YAML'],
]

/** What a piece of text looks like, if it would travel better as a file. */
export function detect(text: string): { ext: string; label: string; content: string } | null {
  const json = parseJson(text)
  if (json) return text.trim().length > 40 ? { ext: 'json', label: 'JSON', content: json } : null
  if (text.split('\n').length < 3) return null
  const hit = LANGUAGES.find(([re]) => re.test(text))
  return hit ? { ext: hit[1], label: hit[2], content: text } : null
}

const SECRETS: [RegExp, string][] = [
  [/-----BEGIN [A-Z ]*PRIVATE KEY-----/, 'a private key'],
  [/\b(AKIA|ASIA)[0-9A-Z]{16}\b/, 'an AWS key'],
  [/\bAIza[0-9A-Za-z_-]{35}\b/, 'a Google key'],
  [/\bgh[pousr]_[A-Za-z0-9]{30,}\b|\bgithub_pat_\w{40,}/, 'a GitHub token'],
  [/\b(sk|rk)_(live|test)_[0-9a-zA-Z]{16,}\b|\brzp_live_\w{10,}/, 'a payment key'],
  [/\beyJ[\w-]{10,}\.eyJ[\w-]{10,}\.[\w-]{10,}/, 'a sign-in token'],
  [/\w+:\/\/[^\s:/@]+:[^\s@/]{4,}@/, 'a link with a password in it'],
  [/["']?\b(password|passwd|pwd|secret|client_secret|api[_-]?key|access[_-]?token|private[_-]?key)\b["']?\s*[:=]\s*["']?[^\s"',;]{6,}/i, 'a password or key'],
]
export const findSecret = (text: string) => SECRETS.find(([re]) => re.test(text))?.[1] ?? null

/* ---------------- Files ---------------- */
export const MAX_FILE = 99 * 1024 * 1024
export const size = (n: number) => n < 1024 ? `${n} B` : n < 1048576 ? `${Math.round(n / 1024)} KB` : `${(n / 1048576).toFixed(1)} MB`
export const extOf = (name: string) => /\.([a-z0-9]{1,8})$/i.exec(name)?.[1].toLowerCase() ?? ''
export const TEXT_EXT = new Set(['json', 'txt', 'md', 'csv', 'log', 'sql', 'xml', 'yaml', 'yml', 'sh', 'py', 'cs', 'js', 'ts', 'tsx', 'jsx', 'css', 'html', 'svg', 'java', 'go', 'rb', 'php', 'kt', 'env', 'ini', 'toml', 'conf'])

export function saveFile(data: BlobPart, name: string) {
  const url = URL.createObjectURL(new Blob([data], { type: 'application/octet-stream' }))
  Object.assign(document.createElement('a'), { href: url, download: name }).click()
  setTimeout(() => URL.revokeObjectURL(url), 2000)
}
