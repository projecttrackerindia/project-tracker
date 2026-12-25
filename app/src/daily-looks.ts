/* The header's look for each day: a palette and a scene, picked from the date alone, so everyone sees the same one.
   36 looks run in order; neighbours always differ in colour, in light or dark, or both, and a month never repeats. */
export type Tone = 'dark' | 'light'
export type Part = 'morning' | 'afternoon' | 'evening'
export type SceneName = 'dunes' | 'tide' | 'kites' | 'rain' | 'sunrise' | 'lotus' | 'rangoli' | 'city' | 'folds' | 'stars' | 'terraces' | 'print' | 'jaali' | 'ikat' | 'stepwell' | 'flock' | 'moons' | 'arches'
/** `bg` runs from the title side to the picture side; `art` goes from far and quiet to near, then one bright colour. */
export interface Look { name: string; scene: SceneName | null; tone: Tone; bg: [string, string]; art: [string, string, string, string] }

const L = (name: string, scene: SceneName, tone: Tone, colours: string): Look => {
  const c = colours.split(' ').map(x => '#' + x)
  return { name, scene, tone, bg: [c[0], c[1]], art: [c[2], c[3], c[4], c[5]] }
}
export const LOOKS: Look[] = [
  L('Indigo dunes', 'dunes', 'dark', '1f2a6b 3b2f8f 4a3fa8 6a4fb8 2a1f66 ffb86b'),
  L('Morning tide', 'tide', 'light', 'd8efe9 b9e2dc 8fcfc6 4fa8a0 1f7a78 ff9d6c'),
  L('Kite hour', 'kites', 'dark', '74261a 953717 c9602b f2a03d ffd98a fff1d6'),
  L('First rain', 'rain', 'light', 'dfe6f2 bccbe2 93a9cc 5f7fb0 3c5a8c f3c14b'),
  L('Nilgiri sunrise', 'sunrise', 'dark', '12403a 1f6a52 2f8564 175245 0d332f ffd27a'),
  L('Lotus pond', 'lotus', 'light', 'fbe3ea f3c5d6 7fb59a 4f8f78 e0709a fff3f6'),
  L('Courtyard rangoli', 'rangoli', 'dark', '4a1a5e 7a2a7c a04a9c d67ab0 f7b7a0 ffe3a8'),
  L('Early city', 'city', 'light', 'fdebd3 f9d3a8 eab07a c97f56 8d4c46 fff7e6'),
  L('Teal folds', 'folds', 'dark', '0d4a63 116580 1f8aa5 0a3a50 5fb9c9 f6d9a8'),
  L('Salt desert', 'dunes', 'light', 'eef1f3 d5dde3 b9c7d1 8ea3b3 5d7486 ffb27d'),
  L('Quiet stars', 'stars', 'dark', '0b2545 1b3f73 3a64a3 8fb5e8 dce9ff ffd98a'),
  L('Tea terraces', 'terraces', 'light', 'e6f2d5 c3e0a3 9cc979 6ba855 3c7a41 fff6cf'),
  L('Madder print', 'print', 'dark', '7c1d35 a12c48 c04a62 e58a86 f9c9b0 ffe9c9'),
  L('Jaali light', 'jaali', 'light', 'faf0dc f0dcb4 dcbc82 b98f4e 8a6430 ffffff'),
  L('Ikat weave', 'ikat', 'dark', '0c4f58 0f635f 2b9488 e9b44c f4e3c1 d8573c'),
  L('Rose stepwell', 'stepwell', 'light', 'fbdccb f3b89c e0967a bf6b55 8a4038 fff0e4'),
  L('Homeward flock', 'flock', 'dark', '3a2468 6b3a86 93529b d0749a f5a98b ffd9a0'),
  L('Paper moons', 'moons', 'light', 'dbeaf8 aed0ee 7fb0dd 4a83bd 2a5a92 fff2c8'),
  L('Old arches', 'arches', 'dark', '6a3412 8c4a1c b86a2e dd9850 f3c98a 3f1d0a'),
  L('Lilac folds', 'folds', 'light', 'e9e4f7 cfc4ee b3a3e2 9381cf 6f5bb5 ffcf8a'),
  L('Deep tide', 'tide', 'dark', '06384f 0a5c74 168399 4fb8c0 a6e3dc ffcf9a'),
  L('Paper kites', 'kites', 'light', 'fff3c9 ffe08a f5b83d e5743a 2f7f8f c4416b'),
  L('Night rain', 'rain', 'dark', '252b4a 3d4675 5a66a0 8a9ad0 c3d0f5 ffd27a'),
  L('Peach hills', 'sunrise', 'light', 'ffe4d6 ffc4ae f7a08c d9727a 9c4a6a fff3d0'),
  L('Midnight lotus', 'lotus', 'dark', '0c3b36 14574a 1f7a62 38a07c f29bb8 ffe0ea'),
  L('Mint rangoli', 'rangoli', 'light', 'dcf5e6 b0e3c8 6cc09a 2f9273 d9663f ffffff'),
  L('Lit windows', 'city', 'dark', '2b1b4d 4c2a6e 6b3d8c 3a2160 1d1238 ffcf6b'),
  L('Misty terraces', 'terraces', 'light', 'dff0f0 b6dcd8 8cc4b9 559b8a 2c6b60 ffe0a8'),
  L('Desert stars', 'stars', 'dark', '4a1f33 7a3244 a4505a e0907c ffd9b8 ffe9a8'),
  L('Apricot moons', 'moons', 'light', 'fde8d0 f9c79a f0a062 cf6f42 93432c fffaf0'),
  L('Indigo print', 'print', 'dark', '16306e 2448a0 3f68c4 88aaf0 dbe6ff ffffff'),
  L('Rose jaali', 'jaali', 'light', 'f8dfe8 eeb8cf d888ab b35682 7d3059 fff6fa'),
  L('Forest ikat', 'ikat', 'dark', '1d4423 2f632f 55944a e8c65a f7ecc8 c8542f'),
  L('Lilac steps', 'stepwell', 'light', 'ece2fa d0bcf0 ab8fdc 7f60bd 553a90 fff2d9'),
  L('Monsoon flock', 'flock', 'dark', '17404f 2c6570 4f8f96 9cc9c4 f3d6a2 ffb08a'),
  L('Ruby arches', 'arches', 'dark', '5a1030 8c1c46 b53c62 e07a88 f8bfae 2f0618'),
]
export const CALM: Record<Tone, Look> = {
  dark: { name: 'Calm dark', scene: null, tone: 'dark', bg: ['#1c1b1f', '#1c1b1f'], art: ['', '', '', ''] },
  light: { name: 'Calm light', scene: null, tone: 'light', bg: ['#efece4', '#efece4'], art: ['', '', '', ''] },
}

/** Days since 1970 for a calendar date, whatever the clock or time zone. */
export const dayNumber = (d: Date) => Math.round(Date.UTC(d.getFullYear(), d.getMonth(), d.getDate()) / 864e5)
export const lookFor = (d: Date) => LOOKS[dayNumber(d) % LOOKS.length]
export const partOf = (d: Date): Part => { const h = d.getHours(); return h >= 5 && h < 12 ? 'morning' : h >= 12 && h < 17 ? 'afternoon' : 'evening' }

/* ---------------- Colour sums ---------------- */
const rgb = (c: string) => [1, 3, 5].map(i => parseInt(c.slice(i, i + 2), 16))
/** `b` over `a`, `t` from 0 to 1. */
export const mix = (a: string, b: string, t: number) => { const x = rgb(a), y = rgb(b); return '#' + x.map((v, i) => Math.round(v + (y[i] - v) * t).toString(16).padStart(2, '0')).join('') }
const lum = (c: string) => { const [r, g, b] = rgb(c).map(v => { v /= 255; return v <= .04045 ? v / 12.92 : ((v + .055) / 1.055) ** 2.4 }); return .2126 * r + .7152 * g + .0722 * b }
export const contrast = (a: string, b: string) => { const x = lum(a), y = lum(b); return (Math.max(x, y) + .05) / (Math.min(x, y) + .05) }

/** The header's variables. The quiet text colour is moved towards the strong one until it reads well on every surface it sits on. */
export function paint(look: Look, part: Part) {
  const dark = look.tone === 'dark'
  // Warm in the morning, dusky in the evening; calm looks stay as they are.
  const [light, t] = !look.scene || part === 'afternoon' ? ['#ffffff', 0] : part === 'morning' ? ['#ffdca8', dark ? .05 : .16] : dark ? ['#0a0a2e', .2] : ['#8f7fc4', .09]
  const bg = look.bg.map(c => mix(c, light, t))
  const mid = mix(bg[0], bg[1], .5)
  const ink = dark ? mix('#ffffff', bg[0], .03) : mix(look.scene ? look.art[2] : '#333333', '#0c0a12', .74)
  const chip = dark ? mix(mid, '#000000', .3) : mix(mid, '#ffffff', .6)
  const btn = dark ? mix(mid, '#000000', .42) : mix(mid, '#ffffff', .78)
  let soft = ink
  for (let s = .4; s > 0; s -= .02) { const c = mix(ink, mid, s); if ([...bg, chip].every(b => contrast(c, b) >= 5.4)) { soft = c; break } }
  // Late things, in large numbers: coral where it reads well on today's colours, the plain colour where it doesn't.
  const alarm = ['#ff9c7c', '#b3360b'].find(c => bg.every(b => contrast(c, b) >= 3.4)) ?? ink
  return { bg1: bg[0], bg2: bg[1], alarm, ink, soft, chip, btn, solid: dark ? '#ffffff' : ink, 'solid-ink': dark ? '#111111' : '#ffffff' }
}
