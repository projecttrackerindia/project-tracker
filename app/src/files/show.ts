/* Showing files. What may be sent and opened is judged in inspect.ts. */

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
