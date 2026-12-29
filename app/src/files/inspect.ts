// A light copy of the server's file rules (backend/.../Services/Files). It gives an answer while the file is still being picked, and it is
// the only check for files that are locked with a password in this browser: run it before locking and again after unlocking.
// It reads small pieces of the file and never throws. The server's own check is the one that counts wherever it can look inside.

export type Verdict = 'Clean' | 'Careful' | 'Blocked' | 'Unknown'
export type ProgramFiles = 'NotAllowed' | 'LockedZipOnly' | 'Warn'
export type FileCheck = { verdict: Verdict; code: string; message: string; realType: string }

type Kind = 'other' | 'program' | 'script' | 'shortcut' | 'macroDocument' | 'page' | 'code' | 'archive' | 'image' | 'media' | 'document' | 'text'

// The same lists as FileRules.cs; a backend test compares them.
const ENDINGS: Record<Exclude<Kind, 'other'>, string> = {
  program: 'exe dll msi msp msix msixbundle appx appxbundle appinstaller application scr com pif cpl msc gadget jar jnlp apk xapk aab ipa dmg pkg mpkg app deb rpm appimage run sys drv ocx xll wll ppam xlam chm hlp diagcab cab iso img vhd vhdx vmdk wim xpi crx reg inf ade adp mde accde',
  script: 'bat cmd ps1 ps1xml psm1 psd1 psc1 vbs vbe vb jse ws wsf wsh wsc sct hta command workflow action scpt applescript csh ksh',
  shortcut: 'lnk url scf desktop webloc library-ms search-ms searchconnector-ms settingcontent-ms appref-ms theme themepack iqy oqy dqy rqy slk rdp',
  macroDocument: 'docm dotm xlsm xltm xlsb pptm potm ppsm',
  page: 'html htm xhtml xht shtml mht mhtml svg svgz',
  code: 'js mjs cjs jsx ts tsx py pyw rb pl php sh bash zsh lua tcl java kt swift c h cpp hpp cs go rs sql css scss less vue svelte json yaml yml toml xml ini cfg conf tf gradle dart r m ipynb',
  archive: 'zip 7z rar tar gz tgz bz2 tbz2 xz txz zst lz4 lzh arj ace',
  image: 'jpg jpeg png gif webp bmp ico tif tiff heic heif avif psd ai eps',
  media: 'mp3 mp4 m4a m4v mov avi mkv webm wav ogg flac aac wmv wma 3gp',
  document: 'pdf doc docx dot dotx xls xlsx xlt xltx ppt pptx pot potx pps ppsx odt ods odp odg rtf csv tsv pages numbers key epub vsdx vsd one msg eml ics vcf',
  text: 'txt md log srt vtt',
}
const RUNS_ON_DOUBLE_CLICK = 'js mjs cjs py pyw rb pl php sh bash zsh tcl lua'
const FINE_IN_PROJECTS = 'bat cmd ps1 psm1 psd1 jar dll vb csh ksh inf reg desktop command url'

const kinds = new Map(Object.entries(ENDINGS).flatMap(([k, list]) => list.split(' ').map((e) => [e, k as Kind] as const)))
const doubleClick = new Set(RUNS_ON_DOUBLE_CLICK.split(' '))
const fineInProjects = new Set(FINE_IN_PROJECTS.split(' '))
const kindOf = (ending: string): Kind => kinds.get(ending) ?? 'other'
const runs = (k: Kind) => k === 'program' || k === 'script' || k === 'shortcut'
const looksHarmless = (k: Kind) => k === 'image' || k === 'media' || k === 'document' || k === 'text'

/** The ending Windows would act on: no folders, no trailing dots or spaces, no "::$DATA". */
export function endingOf(name: string): string {
  let s = name.replace(/\\/g, '/')
  s = s.slice(s.lastIndexOf('/') + 1)
  if (s.indexOf(':') > 0) s = s.slice(0, s.indexOf(':'))
  let end = s.length // a loop, not a pattern: patterns get slow on long runs of spaces
  while (end > 0 && '. \u00a0\0'.includes(s[end - 1])) end--
  s = s.slice(0, end)
  const dot = s.lastIndexOf('.')
  return dot < 0 ? '' : s.slice(dot + 1).trim().toLowerCase()
}

/** The name to save a file under: code that would run on a double-click gets .txt at the end. */
export const saveAs = (name: string) => (doubleClick.has(endingOf(name)) ? `${name}.txt` : name)

const LOOK_ALIKE = 'аесорхуіјѕԁһӏкмтвнԛԝɡοανικρτυχε․．﹒｡。', LATIN = 'aecopxyijsdhlkmtbhqwgoavikptuxe.....'
const plainLetters = (s: string) =>
  [...s.normalize('NFKC').toLowerCase()].filter((c) => !'\u200b\u200c\u200d\u2060\ufeff\u00ad'.includes(c)).map((c) => (LOOK_ALIKE.includes(c) ? LATIN[LOOK_ALIKE.indexOf(c)] : c)).join('')

const turnsText = (c: string) => (c >= '\u202a' && c <= '\u202e') || (c >= '\u2066' && c <= '\u2069')
const shown = (name: string) => {
  const s = [...name.slice(name.replace(/\\/g, '/').lastIndexOf('/') + 1)].filter((c) => c >= ' ' && !turnsText(c))
  return s.length <= 60 ? s.join('') : `${s.slice(0, 40).join('')}…${s.slice(-15).join('')}`
}

function nameTrick(name: string): string | null {
  if ([...name].some(turnsText)) return 'The name of this file has hidden marks that turn letters around, so it can look like another kind of file. Rename it and try again.'
  const plain = plainLetters(name), ending = endingOf(name), real = endingOf(plain), realKind = kindOf(real)
  if (real !== ending && realKind !== 'other' && !looksHarmless(realKind)) return `The ending of this file's name uses look-alike letters to pass for .${real}. Rename it and try again.`
  if (!runs(kindOf(ending))) return null
  const stem = plain.slice(0, Math.max(0, plain.lastIndexOf('.'))), before = endingOf(stem)
  if (before && (looksHarmless(kindOf(before)) || kindOf(before) === 'archive')) return `This file's name pretends to be .${before}, but it is really .${ending}, which can run on a computer.`
  if (stem.includes('     ')) return `This file's name hides its real ending, .${ending}, behind a long gap.`
  return null
}

type Magic = [at: number, bytes: string, type: string, kind: Kind, plain: string]
const EXE = 'application/x-msdownload'
const MAGICS: Magic[] = [
  [0, '\x7fELF', 'application/x-executable', 'program', 'a Linux program'],
  [0, '\xfe\xed\xfa\xce', 'application/x-mach-binary', 'program', 'a Mac program'],
  [0, '\xfe\xed\xfa\xcf', 'application/x-mach-binary', 'program', 'a Mac program'],
  [0, '\xce\xfa\xed\xfe', 'application/x-mach-binary', 'program', 'a Mac program'],
  [0, '\xcf\xfa\xed\xfe', 'application/x-mach-binary', 'program', 'a Mac program'],
  [0, 'L\0\0\0\x01\x14\x02\0', 'application/x-ms-shortcut', 'shortcut', 'a shortcut that can start a program'],
  [0, 'dex\n0', 'application/vnd.android.dex', 'program', 'an Android program'],
  [0, 'ITSF', 'application/vnd.ms-htmlhelp', 'program', 'a help file that can run programs'],
  [0, 'MSCF', 'application/vnd.ms-cab-compressed', 'program', 'an installer package'],
  [0, '!<arch>\ndebian', 'application/vnd.debian.binary-package', 'program', 'a Linux installer'],
  [0, '\xed\xab\xee\xdb', 'application/x-rpm', 'program', 'a Linux installer'],
  [0, 'xar!', 'application/x-xar', 'program', 'a Mac installer'],
  [0, 'Cr24', 'application/x-chrome-extension', 'program', 'a browser add-on'],
  [0, 'vhdxfile', 'application/x-vhdx', 'program', 'a disk image'],
  [0x8001, 'CD001', 'application/x-iso9660-image', 'program', 'a disk image'],
  [0, 'Windows Registry Editor', 'application/x-registry', 'program', 'Windows settings'],
  [0, 'REGEDIT4', 'application/x-registry', 'program', 'Windows settings'],
  [0, '#@~^', 'application/x-encoded-script', 'script', 'a hidden (encoded) script'],
  [0, '[InternetShortcut]', 'application/x-url', 'shortcut', 'a shortcut'],
  [0, '\xd0\xcf\x11\xe0\xa1\xb1\x1a\xe1', 'application/x-ole-storage', 'document', 'an Office file'],
  [0, '{\\rt', 'application/rtf', 'document', 'a document'],
  [0, '%PDF-', 'application/pdf', 'document', 'a PDF'],
  [0, 'PK\x03\x04', 'application/zip', 'archive', 'an archive'],
  [0, 'PK\x05\x06', 'application/zip', 'archive', 'an archive'],
  [0, 'Rar!\x1a\x07', 'application/vnd.rar', 'archive', 'an archive'],
  [0, '7z\xbc\xaf\x27\x1c', 'application/x-7z-compressed', 'archive', 'an archive'],
  [0, '\x1f\x8b', 'application/gzip', 'archive', 'an archive'],
  [0, 'BZh', 'application/x-bzip2', 'archive', 'an archive'],
  [0, '\xfd7zXZ\0', 'application/x-xz', 'archive', 'an archive'],
  [257, 'ustar', 'application/x-tar', 'archive', 'an archive'],
  [0, '\x89PNG\r\n\x1a\n', 'image/png', 'image', 'a picture'],
  [0, '\xff\xd8\xff', 'image/jpeg', 'image', 'a picture'],
  [0, 'GIF8', 'image/gif', 'image', 'a picture'],
  [8, 'WEBP', 'image/webp', 'image', 'a picture'],
  [4, 'ftyphei', 'image/heic', 'image', 'a picture'],
  [4, 'ftypavif', 'image/avif', 'image', 'a picture'],
  [4, 'ftyp', 'video/mp4', 'media', 'a video'],
  [0, '\x1a\x45\xdf\xa3', 'video/webm', 'media', 'a video'],
]

/** Bytes as text, one letter per byte. */
const latin = new TextDecoder('latin1') // windows-1252 in browsers: 0x80-0x9f differ, so bytes are turned into letters by hand where that matters
function letters(b: Uint8Array): string {
  let s = ''
  for (let i = 0; i < b.length; i += 8192) s += String.fromCharCode(...b.subarray(i, i + 8192))
  return s
}

function recognise(b: Uint8Array): Magic | null {
  const start = letters(b.subarray(0, 1024))
  if (start.startsWith('MZ') || start.startsWith('ZM')) {
    const at = b.length >= 64 ? b[60] | (b[61] << 8) | (b[62] << 16) : -1
    if ((at > 0 && letters(b.subarray(at, at + 4)) === 'PE\0\0') || start.slice(0, 64).includes('\0')) return [0, '', EXE, 'program', 'a program']
  }
  if (start.startsWith('\xca\xfe\xba\xbe') && b.length >= 8 && !b[4] && !b[5] && !b[6] && b[7] < 40) return [0, '', 'application/x-mach-binary', 'program', 'a Mac program']
  for (const m of MAGICS) if (letters(b.subarray(m[0], m[0] + m[1].length)) === m[1]) return m
  return start.includes('%PDF-') ? MAGICS.find((m) => m[2] === 'application/pdf')! : null
}

class Findings {
  worst: FileCheck | null = null
  realType = 'application/octet-stream'
  programs: ProgramFiles
  constructor(programs: ProgramFiles) { this.programs = programs }
  get blocked() { return this.worst?.verdict === 'Blocked' }
  say(verdict: 'Careful' | 'Blocked', code: string, message: string) {
    if (!this.worst || (verdict === 'Blocked' && !this.blocked)) this.worst = { verdict, code, message, realType: '' }
  }
  program(kind: Kind, what: string, locked: boolean) {
    const is = kind === 'script' ? 'is a script that runs on a computer' : kind === 'shortcut' ? 'is a shortcut that can start a program' : 'is a program or installer'
    if (this.programs === 'Warn' || (locked && this.programs === 'LockedZipOnly')) this.say('Careful', 'program', `${what} ${is}. Open it only if you know the sender and were expecting it.`)
    else this.say('Blocked', 'program', `${what} ${is}. Your workspace ${this.programs === 'LockedZipOnly' ? 'allows these only in a zip with a password' : "doesn't allow these, not even in a zip or with a password"}. An admin can change this in Settings, General, Files.`)
  }
  disguised(name: string, really: string, where: string) { this.say('Blocked', 'disguised', `This file is really ${really}, but its name says ${shown(name)}${where}. It was refused.`) }
  macro() { this.say('Careful', 'macro', 'This document has macros in it, which are small programs. Don\'t press “Enable content” unless you know the sender and were expecting it.') }
}

function judgeName(name: string, f: Findings, where: string, locked: boolean) {
  const trick = nameTrick(name)
  if (trick) return f.say('Blocked', 'disguised', trick)
  const ending = endingOf(name), kind = kindOf(ending)
  if (runs(kind)) f.program(kind, where ? `“${shown(name)}”${where}` : 'This', locked)
  else if (!where && doubleClick.has(ending)) f.say('Careful', 'code', "This is program code. Reading it is safe; it is saved with .txt added so that it can't start by itself.")
  else if (!where && kind === 'macroDocument') f.macro()
}

type Entry = { name: string; packed: number; size: number; locked: boolean; method: number; at: number }
const MAX_ENTRIES = 20_000

const bytes = async (file: Blob, at: number, length: number) => new Uint8Array(await file.slice(Math.max(0, at), Math.max(0, at) + length).arrayBuffer())

async function listZip(file: Blob): Promise<{ entries: Entry[]; whole: boolean } | null> {
  const tailAt = Math.max(0, file.size - 65_557), tail = await bytes(file, tailAt, 65_557), v = new DataView(tail.buffer)
  for (let i = tail.length - 22; i >= 0; i--) {
    if (tail[i] !== 0x50 || v.getUint32(i, true) !== 0x06054b50) continue
    const count = v.getUint16(i + 10, true), length = v.getUint32(i + 12, true), at = v.getUint32(i + 16, true)
    const start = tailAt + i - length // glued behind something else, the written position is off, but the list still ends right here
    if (start < 0 || length > 8 << 20) return { entries: [], whole: false }
    const list = await bytes(file, start, length), d = new DataView(list.buffer), entries: Entry[] = []
    for (let p = 0; p + 46 <= list.length && entries.length < MAX_ENTRIES && d.getUint32(p, true) === 0x02014b50;) {
      const n = d.getUint16(p + 28, true)
      const name = new TextDecoder().decode(list.subarray(p + 46, p + 46 + n))
      if (!name.endsWith('/')) entries.push({ name, packed: d.getUint32(p + 20, true), size: d.getUint32(p + 24, true), locked: (d.getUint16(p + 8, true) & 1) === 1, method: d.getUint16(p + 10, true), at: d.getUint32(p + 42, true) + start - at })
      p += 46 + n + d.getUint16(p + 30, true) + d.getUint16(p + 32, true)
    }
    if (count > 0 && entries.length === 0 && length === 0) continue
    return { entries, whole: entries.length < MAX_ENTRIES }
  }
  return null
}

/** Unpacks the start of one entry, never more than `limit` bytes of it. */
async function unpack(file: Blob, e: Entry, limit: number): Promise<Uint8Array> {
  const head = await bytes(file, e.at, 30)
  if (e.locked || head.length < 30 || (e.method !== 0 && e.method !== 8)) return new Uint8Array()
  const from = e.at + 30 + (head[26] | (head[27] << 8)) + (head[28] | (head[29] << 8)), data = file.slice(from, from + e.packed)
  if (e.method === 0) return bytes(data, 0, limit)
  const reader = data.stream().pipeThrough(new DecompressionStream('deflate-raw') as ReadableWritablePair<Uint8Array, Uint8Array>).getReader()
  const parts: Uint8Array[] = []; let have = 0
  try {
    while (have < limit) { const { done, value } = await reader.read(); if (done) break; parts.push(value); have += value.length }
  } catch { /* damaged: what came out before that is still looked at */ } finally { reader.cancel().catch(() => {}) }
  const all = new Uint8Array(Math.min(have, limit)); let at = 0
  for (const p of parts) { all.set(p.subarray(0, all.length - at), at); at += Math.min(p.length, all.length - at); if (at === all.length) break }
  return all
}

async function lookInZip(file: Blob, name: string, f: Findings) {
  const list = await listZip(file)
  if (!list) return f.say('Careful', 'damaged', 'This archive is damaged or incomplete, so we couldn\'t check all of it. Open it only if you know the sender.')
  const { entries } = list, names = new Set(entries.map((e) => e.name.toLowerCase())), said = kindOf(endingOf(name))
  const app = names.has('androidmanifest.xml') && names.has('classes.dex') ? 'an Android app' : names.has('appxmanifest.xml') ? 'a Windows app'
    : names.has('meta-inf/manifest.mf') && entries.some((e) => /\.class$/i.test(e.name)) ? 'a Java program' : null
  if (app) return looksHarmless(said) ? f.disguised(name, app, '') : runs(said) ? undefined : f.program('program', 'This', false)

  const full = entries.reduce((a, e) => a + e.size, 0), packed = Math.max(1, entries.reduce((a, e) => a + e.packed, 0)), spots = new Set(entries.map((e) => e.at))
  if (full > 10 * 2 ** 30 || (full > 500 * 2 ** 20 && full / Math.min(packed, file.size) > 400) || spots.size < entries.length || packed > file.size + 1)
    return f.say('Blocked', 'bomb', 'This archive would unpack to far more than it should and could fill up a computer, so it was refused.')
  const project = entries.length >= 5 && entries.filter((e) => ['code', 'text'].includes(kindOf(endingOf(e.name)))).length >= 3
  for (const e of entries) {
    const ending = endingOf(e.name)
    if (project && fineInProjects.has(ending)) f.say('Careful', 'scripts-inside', `This archive has scripts in it, such as ${shown(e.name)}. Don't run them unless you know what they do.`)
    else if (!project && entries.length <= 3 && ['js', 'mjs', 'py', 'pyw'].includes(ending))
      f.say(!e.locked && entries.length === 1 && ending === 'js' && f.programs !== 'Warn' ? 'Blocked' : 'Careful', 'scripts-inside', `This archive holds a script, ${shown(e.name)}, that can run when it is opened. Send it without the zip instead.`)
    else judgeName(e.name, f, ` in ${shown(name)}`, e.locked)
    if (f.blocked) return
  }
  if (entries.some((e) => e.locked)) f.say('Careful', 'archive-locked', 'This archive is locked with a password, so we couldn\'t check the files in it. Open it only if you know the sender.')
  if (!list.whole) f.say('Careful', 'unfinished', 'We couldn\'t read the whole list of files in this archive. Open it only if you know the sender.')

  if (names.has('[content_types].xml')) {
    f.realType = entries.some((e) => e.name.startsWith('word/')) ? 'application/vnd.openxmlformats-officedocument.wordprocessingml.document' : entries.some((e) => e.name.startsWith('xl/')) ? 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet' : 'application/vnd.openxmlformats-officedocument.presentationml.presentation'
    const ending = endingOf(name)
    if (entries.some((e) => /vbaproject\.bin$|^xl\/macrosheets\//i.test(e.name))) {
      if (['docx', 'xlsx', 'pptx', 'dotx', 'xltx', 'potx', 'ppsx'].includes(ending)) return f.say('Blocked', 'disguised', `This document has hidden macros (small programs), but its name says .${ending}, which never has any. It was refused.`)
      f.macro()
    }
    for (const e of entries.filter((x) => x.name.endsWith('.rels')).slice(0, 200)) {
      const xml = letters(await unpack(file, e, 1 << 20))
      for (const r of xml.split('<Relationship ').slice(1)) {
        const one = r.slice(0, r.indexOf('>') + 1)
        if (/TargetMode="External"/i.test(one) && (/\/(oleObject|frame)"/i.test(one) || (/\/attachedTemplate"/i.test(one) && /Target="(https?:|\\\\|file:\/\/[^/])/i.test(one))))
          return f.say('Blocked', 'remote-template', 'This document fetches a hidden part from the internet when it is opened, so it was refused.')
      }
    }
    if (entries.some((e) => /\/embeddings\/.*\.bin$/i.test(e.name))) f.say('Careful', 'embedded', 'This document has another file inside it. Don\'t open the inner file unless you were expecting it.')
    return
  }
  // Is every file what its name says? Only the first few hundred: this runs on people's phones.
  for (const e of entries.filter((x) => !x.locked && x.size > 0).slice(0, 300)) {
    const head = await unpack(file, e, 600), kind = kindOf(endingOf(e.name)), m = recognise(head)
    if (isEicar(head)) return f.say('Blocked', 'virus', `“${shown(e.name)}” in ${shown(name)} is the standard virus test file, so it was refused.`)
    if (!m || !runs(m[3])) continue
    if (looksHarmless(kind) || kind === 'archive') return f.disguised(e.name, m[4], ` in ${shown(name)}`)
    if (kind === 'other') f.program(m[3], `“${shown(e.name)}” in ${shown(name)}`, false)
    if (f.blocked) return
  }
}

// The standard harmless antivirus test text, put together here so that no scanner stops at this file.
const EICAR = 'X5O!P%@AP[4\\PZX54(P^)7CC)7}$' + 'EICAR-STANDARD-' + 'ANTIVIRUS-TEST-FILE' + '!$H+H*'
const isEicar = (b: Uint8Array) => letters(b.subarray(0, EICAR.length)) === EICAR

async function lookAtText(file: Blob, f: Findings, rules: [RegExp, 'Careful' | 'Blocked', string, string][], limit: number) {
  const window = 1 << 20
  for (let at = 0; at < Math.min(file.size, limit) && !f.blocked; at += window - 1024) {
    const text = latin.decode(await bytes(file, at, window)).replaceAll('\0', '')
    for (const [pattern, verdict, code, message] of rules) if (pattern.test(text)) f.say(verdict, code, message)
  }
}

async function look(file: Blob, name: string, f: Findings) {
  judgeName(name, f, '', false)
  const head = await bytes(file, 0, 0x8001 + 5), said = kindOf(endingOf(name)), m = recognise(head)
  if (isEicar(head)) return f.say('Blocked', 'virus', 'This file is the standard virus test file, so it was refused.')
  if (m) f.realType = m[2]
  if (m && runs(m[3])) return runs(said) ? undefined : said === 'other' ? f.program(m[3], 'This', false) : f.disguised(name, m[4], '')
  if (m?.[2] === 'application/zip') return lookInZip(file, name, f)
  if (m?.[2] === 'application/pdf')
    return lookAtText(file, f, [
      [/\/Launch[^a-z0-9]/i, 'Blocked', 'pdf-launch', 'This PDF tries to start a program when it is opened, so it was refused.'],
      [/\/JavaScript[^a-z0-9]|\/RichMedia[^a-z0-9]/i, 'Careful', 'pdf-script', 'This PDF has a script in it. Forms often do. Open it only if you know the sender.'],
      [/\/EmbeddedFiles?[^a-z0-9]/i, 'Careful', 'embedded', 'This PDF has another file inside it. Don\'t open the inner file unless you were expecting it.'],
    ], 100 << 20)
  if (m?.[3] === 'archive') return f.say('Careful', 'archive-unread', 'Your browser can\'t look inside this kind of archive. Open it only if you know the sender, or ask them for a .zip.')
  if (m?.[3] === 'image' || m?.[3] === 'media') {
    if ((await listZip(file))?.entries.length) f.say('Blocked', 'two-in-one', `There is an archive hidden behind the end of ${shown(name)}. Send the archive on its own instead.`)
    return
  }
  if (m?.[2] === 'application/x-ole-storage') {
    // Names in old Office files are two bytes a letter; without the zeros they can be searched as text.
    return lookAtText(file, f, [
      [/EncryptedPackage/, 'Careful', 'document-locked', 'This document is locked with a password, so we couldn\'t check it. Open it only if you know the sender.'],
      [/_VBA_PROJECT/, 'Careful', 'macro', 'This document has macros in it, which are small programs. Don\'t press “Enable content” unless you know the sender and were expecting it.'],
      [/This program cannot be run in DOS mode/, 'Blocked', 'program-inside', 'This document has a program inside it, so it was refused.'],
    ], 100 << 20)
  }
  if (m?.[2] === 'application/rtf')
    return lookAtText(file, f, [
      [/\\objupdate|\\objautlink|0002ce02|equation\.3|\\ddeauto/i, 'Blocked', 'office-attack', 'This document tries to run something as soon as it is opened, so it was refused.'],
      [/\\objdata|\\objocx|\\objemb/i, 'Careful', 'embedded', 'This document has another file inside it. Don\'t open the inner file unless you were expecting it.'],
    ], 100 << 20)

  const start = latin.decode(head.subarray(0, 4096)).replaceAll('\0', '').replace(/^[\s\u00ef\u00bb\u00bf\u00ff\u00fe]{0,99}/, '').toLowerCase()
  if (endingOf(name) === 'svg' || (start.startsWith('<') && start.includes('<svg') && !start.includes('<html'))) {
    f.realType = 'image/svg+xml'
    return lookAtText(file, f, [[/<script|javascript:|\son(load|error|click|mouse\w{1,10}|focus|begin|end|activate)\s{0,9}=/i, 'Blocked', 'active-drawing', 'This drawing has a script hidden in it. Pictures don\'t need one, so it was refused.']], 20 << 20)
  }
  if (said === 'page' || /^<(!doctype html|html|script|head|body|hta:|iframe)/.test(start)) {
    f.realType = 'text/html'
    if (looksHarmless(said) && said !== 'text') return f.disguised(name, 'a web page', '')
    return lookAtText(file, f, [
      [/mssaveoropenblob|TVqQAAMAAAA|<hta:application|wscript\.shell|new\s{1,9}activexobject|ms-msdt:|search-ms:/i, 'Blocked', 'smuggling', 'This web page tries to put a program on your computer, so it was refused.'],
      [/<script|javascript:|<iframe|<object|<embed|<form|type\s{0,9}=\s{0,9}.?password/i, 'Careful', 'page-script', 'This is a web page with scripts or a form in it. Open it only if you know the sender, and never type a password into it.'],
    ], 20 << 20)
  }
  if (!head.includes(0)) f.realType = 'text/plain'
}

/** Checks a file in the browser. Always answers; what it couldn't finish is "Careful", never "Clean". */
export async function inspectFile(file: Blob, name: string, programs: ProgramFiles = 'NotAllowed', timeLimitMs = 10_000): Promise<FileCheck> {
  const f = new Findings(programs)
  let timer: ReturnType<typeof setTimeout> | undefined
  try {
    const late = new Promise<'late'>((done) => { timer = setTimeout(() => done('late'), timeLimitMs) })
    if ((await Promise.race([look(file, name, f), late])) === 'late') f.say('Careful', 'unfinished', 'This file is so complicated that we couldn\'t check all of it. Open it only if you know the sender.')
  } catch {
    f.say('Careful', 'damaged', 'Part of this file is damaged, so we couldn\'t check all of it. Open it only if you know the sender.')
  } finally { clearTimeout(timer) }
  return { ...(f.worst ?? { verdict: 'Clean', code: 'ok', message: '' }), realType: f.realType }
}
