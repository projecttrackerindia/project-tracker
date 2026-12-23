import { extOf } from '../chat/secure'

/* A quick look inside a file, in the browser. It saves people a long upload that would be refused, and it is the only look
   anyone gets at a file locked with a password: before it is locked, and after it is opened. The server does the real check. */

export type Programs = 'NotAllowed' | 'LockedZipOnly' | 'Warn'
export interface Look { verdict: 'ok' | 'careful' | 'blocked'; note: string }

const PROGRAMS = new Set('exe dll msi msix scr com pif bat cmd ps1 vbs vbe jse wsf wsh hta lnk reg jar apk ipa dmg pkg app cpl msc gadget sct iso img vhd vhdx'.split(' '))
const CODE = new Set('js mjs sh py rb php pl html htm svg'.split(' '))
const MACROS = new Set('docm dotm xlsm xltm xlam pptm ppam potm ppsm'.split(' '))

export async function lookInside(file: Blob, name: string, programs: Programs, locked = false): Promise<Look> {
  const b = new Uint8Array(await file.slice(0, 4096).arrayBuffer()), text = new TextDecoder('latin1').decode(b), ext = extOf(name)
  const starts = (...x: number[]) => x.every((v, i) => b[i] === v)
  if (text.includes('EICAR-STANDARD-ANTIVIRUS-TEST-FILE')) return { verdict: 'blocked', note: 'This file has a known virus test inside.' }
  const runs = (starts(0x4d, 0x5a) && ext !== 'txt') || starts(0x7f, 0x45, 0x4c, 0x46) || starts(0x4c, 0, 0, 0, 1, 0x14, 2, 0) || starts(0xcf, 0xfa, 0xed, 0xfe) || starts(0xfe, 0xed, 0xfa, 0xcf)
  if (runs || PROGRAMS.has(ext)) {
    if (programs === 'Warn' || (programs === 'LockedZipOnly' && locked)) return { verdict: 'careful', note: 'This is a program. Open it only if you know the sender and were expecting it.' }
    return { verdict: 'blocked', note: PROGRAMS.has(ext) ? "Programs can't be sent, to keep everyone safe. Share a link to where it can be downloaded instead." : 'This is a program with the name of another kind of file.' }
  }
  if (MACROS.has(ext)) return { verdict: 'careful', note: 'This document can run small programs (macros). Keep them off unless you trust the sender.' }
  if (CODE.has(ext)) return { verdict: 'careful', note: "This is program code. Reading it is safe. Don't run it unless you know what it does." }
  return { verdict: 'ok', note: '' }
}

/** What a file really is by its first bytes, for the few kinds we show. Its name alone is never believed. */
export function shownAs(data: Uint8Array, ext: string): { kind: 'picture' | 'pdf' | 'video' | 'audio'; type: string } | null {
  const starts = (...x: number[]) => x.every((v, i) => data[i] === v), at = (i: number, s: string) => [...s].every((c, k) => data[i + k] === c.charCodeAt(0))
  if (starts(0x89, 0x50, 0x4e, 0x47)) return { kind: 'picture', type: 'image/png' }
  if (starts(0xff, 0xd8, 0xff)) return { kind: 'picture', type: 'image/jpeg' }
  if (at(0, 'GIF8')) return { kind: 'picture', type: 'image/gif' }
  if (at(0, 'RIFF') && at(8, 'WEBP')) return { kind: 'picture', type: 'image/webp' }
  if (at(0, '%PDF-')) return { kind: 'pdf', type: 'application/pdf' }
  if (at(0, 'RIFF') && at(8, 'WAVE')) return { kind: 'audio', type: 'audio/wav' }
  if (at(0, 'ID3') || (starts(0xff) && (data[1] & 0xe0) === 0xe0 && ext === 'mp3')) return { kind: 'audio', type: 'audio/mpeg' }
  if (at(0, 'OggS')) return ext === 'ogv' ? { kind: 'video', type: 'video/ogg' } : { kind: 'audio', type: 'audio/ogg' }
  if (at(0, 'fLaC')) return { kind: 'audio', type: 'audio/flac' }
  if (at(4, 'ftyp')) return ext === 'm4a' || at(8, 'M4A') ? { kind: 'audio', type: 'audio/mp4' } : at(8, 'hei') || at(8, 'mif1') || at(8, 'avif') ? null : { kind: 'video', type: 'video/mp4' }
  if (starts(0x1a, 0x45, 0xdf, 0xa3)) return { kind: 'video', type: 'video/webm' }
  return null
}

/** A small JPEG of a picture, drawn afresh, so nothing hidden in the original comes along. Null when the browser can't read it. */
export async function makeThumb(file: Blob): Promise<Blob | null> {
  if (file.size > 40 * 1048576) return null
  try {
    const pic = await createImageBitmap(file), scale = Math.min(1, 640 / Math.max(pic.width, pic.height))
    const c = document.createElement('canvas')
    c.width = Math.max(1, Math.round(pic.width * scale)); c.height = Math.max(1, Math.round(pic.height * scale))
    const x = c.getContext('2d')!
    x.fillStyle = '#fff'; x.fillRect(0, 0, c.width, c.height); x.drawImage(pic, 0, 0, c.width, c.height); pic.close()
    for (const q of [0.82, 0.6, 0.4]) { const b = await new Promise<Blob | null>(r => c.toBlob(r, 'image/jpeg', q)); if (b && b.size <= 200 * 1024) return b }
  } catch { /* not a picture this browser knows */ }
  return null
}
