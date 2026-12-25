import { useEffect, useLayoutEffect, useMemo, useSyncExternalStore, type ReactNode } from 'react'
import { Select } from './controls'
import { CALM, dayNumber, lookFor, mix, paint, partOf, type Look, type Part, type SceneName } from './daily-looks'
import { FEST } from './festival-looks'
import { todayIso } from './lib'
import type { Theme } from './types'

/* ---------------- Which look is on ---------------- */
type Choice = 'daily' | 'dark' | 'light'
interface Now { look: Look; part: Part; seed: number }
const KEY = 'pt:header-look'
const read = (k: string) => { try { return localStorage.getItem(k) } catch { return null } }
const store = (k: string, v: string) => { try { localStorage.setItem(k, v) } catch { /* private window: lasts until the page closes */ } }
let choice: Choice = (['dark', 'light'] as const).find(x => x === read(KEY)) ?? 'daily'
const listeners = new Set<() => void>()
const pick = (): Now => { const d = new Date(); return { look: choice === 'daily' ? lookFor(d) : CALM[choice], part: partOf(d), seed: dayNumber(d) } }

/** Puts a look on. Runs once while the app loads, before anything is drawn. */
export function wear(next: Now) {
  now = next
  const root = document.documentElement.style
  for (const [k, v] of Object.entries(paint(next.look, next.part))) root.setProperty('--hdr-' + k, v)
  bar(null)
  listeners.forEach(f => f())
}
/** The browser's own bar takes the header's colour. */
function bar(festival: string | null) { document.querySelector('meta[name="theme-color"]')?.setAttribute('content', festival ?? paint(now.look, now.part).bg1) }
let now = pick()
wear(now)
/** A tab left open moves on to the evening, and to tomorrow. */
const check = () => { const n = pick(); if (n.look !== now.look || n.part !== now.part || n.seed !== now.seed) wear(n) }
setInterval(check, 300000)
document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'visible') check() })

const useLook = () => useSyncExternalStore(f => { listeners.add(f); return () => listeners.delete(f) }, () => now)

/* ---------------- Festival days ---------------- */
/** Remembers today's festival, so the header opens in its colours instead of changing to them. */
export function useRememberedFestival(data: Theme | null, loading: boolean) {
  const [day, kept] = useMemo<[string, Theme | null]>(() => { try { return JSON.parse(read('pt:festival') ?? '["",null]') } catch { return ['', null] } }, [])
  const known = data ?? (loading && day === todayIso() ? kept : null)
  // The colours live here, next to the picture they belong to.
  const theme = useMemo(() => { const look = known && FEST[known.key]; return look ? { ...known, background: look.bg, accent: look.accent } : known }, [known])
  useEffect(() => { if (!loading) store('pt:festival', JSON.stringify([todayIso(), data])) }, [data, loading])
  const look = useLook()
  useLayoutEffect(() => { bar(theme && /^#[0-9a-f]{6}$/i.test(theme.background) ? theme.background : theme ? '#111111' : null) }, [theme, look])
  return theme
}

/* ---------------- Choosing it ---------------- */
export function HeaderLookSelect({ id }: { id: string }) {
  useLook()
  return <Select id={id} value={choice} onChange={v => { choice = v as Choice; store(KEY, v); wear(pick()) }}
    options={[{ value: 'daily', label: 'New every day' }, { value: 'dark', label: 'Calm dark' }, { value: 'light', label: 'Calm light' }]} />
}
/** Shown when pointing at the line above the title. */
export const useLookName = () => { const { look } = useLook(); return look.scene ? `Today's look: ${look.name}` : undefined }

/* ---------------- The scenes ----------------
   Drawn on 900 × 240. The header is a low band, so it shows the middle of the picture; the left fades out under the title. */
type Rand = () => number
type Draw = (c: Look['art'], r: Rand) => ReactNode
const W = 900, H = 240
const random = (seed: number): Rand => { let a = seed * 2654435761 >>> 0; return () => { a = a + 0x6d2b79f5 | 0; let t = Math.imul(a ^ a >>> 15, 1 | a); t = t + Math.imul(t ^ t >>> 7, 61 | t) ^ t; return ((t ^ t >>> 14) >>> 0) / 4294967296 } }
const n = (x: number) => Math.round(x * 10) / 10
const each = <T,>(count: number, f: (i: number) => T) => Array.from({ length: count }, (_, i) => f(i))
/** A soft rolling line across the picture. */
const line = (y: number, amp: number, len: number, phase: number) => each(47, i => { const x = i * 21 - 30; return `${i ? 'L' : 'M'}${x} ${n(y + amp * Math.sin(x / len + phase) + amp * .45 * Math.sin(x / len * 2.3 + phase * 1.7))}` }).join('')
const land = (...a: [number, number, number, number]) => line(...a) + `V${H + 20}H-30Z`
const Slow = ({ children, by = 'x' }: { children: ReactNode; by?: 'x' | 'y' | 'glow' | 'turn' }) => <g className={'day-' + by}>{children}</g>

const SCENES: Record<SceneName, Draw> = {
  dunes: (c, r) => { const p = r() * 6; return <>
    <circle cx={560} cy={92} r={44} fill={c[3]} /><circle cx={560} cy={92} r={72} fill={c[3]} opacity={.16} />
    <path d={land(140, 20, 150, p)} fill={c[0]} />
    <Slow><path d={land(168, 24, 120, p + 2)} fill={c[1]} /></Slow>
    {each(5, i => <path key={i} d={line(182 + i * 8, 24, 120, p + 2)} fill="none" stroke={c[0]} strokeWidth={1.5} opacity={.6} />)}
    <path d={land(212, 16, 170, p + 4)} fill={c[2]} /></> },
  tide: (c, r) => { const p = r() * 6; return <>
    <circle cx={600} cy={84} r={34} fill={c[3]} />
    <Slow>{each(13, i => <path key={i} d={line(92 + i * 12, 8 + i * 1.5, 88 + i * 5, p + i * .34)} fill="none" stroke={c[i < 4 ? 0 : i < 9 ? 1 : 2]} strokeWidth={2 + i * .35} strokeLinecap="round" />)}</Slow></> },
  kites: (c, r) => { const kite = (x: number, y: number, s: number, tilt: number, a: string, b: string, k: number) => <g key={k} transform={`translate(${x} ${y}) rotate(${tilt}) scale(${s})`}>
      <path d="M0-40 30 0 0 46Z" fill={a} /><path d="M0-40-30 0 0 46Z" fill={b} /><path d="M-30 0Q0-14 30 0" stroke={c[0]} strokeWidth={2} fill="none" /><path d="M0 46-9 62H9Z" fill={a} />
      <path d="M0 62C-22 100 26 130-6 190" stroke={b} strokeWidth={1.6} fill="none" /></g>
    return <><path d={land(208, 10, 90, r() * 6)} fill={c[0]} opacity={.55} />
      <Slow by="y">{[[470, 96, .8, 18], [596, 86, 1.25, -14], [742, 104, .9, 24], [838, 84, .55, -8], [380, 140, .5, 10]].map(([x, y, s, t], i) => kite(x + r() * 20, y + r() * 10, s, t + r() * 10, c[1 + (i * 2) % 3], c[1 + (i * 2 + 1) % 3], i))}</Slow></> },
  rain: (c, r) => <>
    {[[470, 60, 46], [530, 46, 58], [600, 62, 44], [742, 40, 48], [804, 52, 38]].map(([x, y, s], i) => <circle key={i} cx={x} cy={y} r={s} fill={c[0]} />)}
    <rect x={424} y={58} width={220} height={48} rx={24} fill={c[0]} /><rect x={694} y={50} width={148} height={40} rx={20} fill={c[0]} />
    <Slow by="y">{each(54, i => { const x = 330 + r() * 560, y = 100 + r() * 96, l = 14 + r() * 20; return <path key={i} d={`M${n(x)} ${n(y)}l${n(-l * .32)} ${n(l)}`} stroke={i % 9 ? c[1] : c[3]} strokeWidth={i % 9 ? 2 : 3} strokeLinecap="round" /> })}</Slow>
    {each(6, i => { const x = 380 + i * 92 + r() * 30, y = 212 + r() * 14; return <g key={i} fill="none" stroke={c[2]} strokeWidth={1.8}><ellipse cx={x} cy={y} rx={16} ry={4} /><ellipse cx={x} cy={y} rx={34} ry={8} opacity={.55} /></g> })}</>,
  sunrise: (c, r) => { const p = r() * 6; return <>
    {[112, 84, 58].map((s, i) => <circle key={s} cx={580} cy={134} r={s} fill={c[3]} opacity={[.12, .2, 1][i]} />)}
    <path d={land(142, 26, 74, p)} fill={c[0]} /><Slow><path d={land(170, 22, 56, p + 1.4)} fill={c[1]} /></Slow><path d={land(206, 18, 88, p + 3)} fill={c[2]} />
    {each(3, i => <path key={i} d={line(150 + i * 6, 2, 200, p)} stroke={c[3]} strokeWidth={3} opacity={.22} fill="none" />)}</> },
  lotus: (c, r) => { const pad = (x: number, y: number, s: number, f: string, k: number) => <path key={k} transform={`translate(${n(x)} ${n(y)}) scale(${s} ${n(s * .42)}) rotate(${n(r() * 360)})`} d="M0 0 38-12A40 40 0 1 0 38 12Z" fill={f} />
    const bloom = (x: number, y: number, s: number) => <g transform={`translate(${x} ${y}) scale(${s})`}>{[-62, 62, -36, 36, 0].map((a, i) => <path key={a} transform={`rotate(${a})`} d="M0 0C-17-18-13-42 0-58 13-42 17-18 0 0Z" fill={i < 2 ? c[2] : i < 4 ? mix(c[2], c[3], .5) : c[3]} />)}</g>
    return <>{each(8, i => <path key={i} d={line(118 + i * 17, 2.5, 60, i)} stroke={c[0]} strokeWidth={1.4} opacity={.55} fill="none" />)}
      {each(9, i => pad(370 + i * 62 + r() * 24, 140 + (i * 37) % 84, .8 + r() * .7, c[i % 3 ? 1 : 0], i))}
      <Slow by="y">{bloom(566, 160, 1.45)}{bloom(716, 134, .8)}{bloom(440, 200, .9)}</Slow></> },
  rangoli: (c, r) => { const turn = r() * 30, petal = (k: number, count: number, far: number, wide: number, f: string, o = 1) => <g key={k} opacity={o}>{each(count, i => <path key={i} transform={`rotate(${n(360 / count * i + (k % 2) * 180 / count)})`} d={`M0 ${-far * .35}C${wide} ${-far * .6} ${wide} ${-far * .85} 0 ${-far}C${-wide} ${-far * .85} ${-wide} ${-far * .6} 0 ${-far * .35}Z`} fill={f} />)}</g>
    return <g transform="translate(610 122)"><Slow by="turn"><g transform={`rotate(${n(turn)})`}>
      {[176, 150].map(s => <circle key={s} r={s} fill="none" stroke={c[0]} strokeWidth={2.5} strokeDasharray={s === 176 ? '1 13' : undefined} strokeLinecap="round" />)}
      {petal(1, 24, 172, 11, c[0], .8)}{petal(2, 16, 126, 17, c[1])}{petal(3, 16, 92, 12, c[2])}{petal(4, 8, 62, 15, c[3])}
      {each(16, i => <circle key={i} transform={`rotate(${i * 22.5 + 11.25})`} cy={-134} r={4} fill={c[3]} />)}<circle r={13} fill={c[2]} /><circle r={5} fill={c[3]} /></g></Slow></g> },
  city: (c, r) => { const row = (top: number, spread: number, f: string, lit: string | null, o: number) => { const out: ReactNode[] = []; let x = 300 + r() * 20
      while (x < W) { const w = 34 + r() * 42, y = top + r() * spread, kind = r(); const at = x
        out.push(<g key={at}><rect x={n(at)} y={n(y)} width={n(w)} height={H} fill={f} />
          {kind > .72 && <path d={`M${n(at)} ${n(y + 1)}a${n(w / 2)} ${n(w / 2)} 0 0 1 ${n(w)} 0Z`} fill={f} />}{kind < .2 && <path d={`M${n(at + w / 2)} ${n(y)}v-22`} stroke={f} strokeWidth={3} />}
          {lit && each(Math.floor(w / 14), i => each(6, j => r() > .5 && <rect key={i + '-' + j} x={n(at + 6 + i * 14)} y={n(y + 12 + j * 17)} width={6} height={9} rx={1.5} fill={lit} opacity={r() > .4 ? 1 : .45} />))}</g>)
        x += w + 5 + r() * 10 } return <g opacity={o}>{out}</g> }
    return <><circle cx={650} cy={88} r={38} fill={c[3]} opacity={.9} />{row(92, 46, c[0], null, .75)}{row(126, 44, c[1], null, 1)}<Slow by="glow">{row(150, 48, c[2], c[3], 1)}</Slow></> },
  folds: (c, r) => { const cols = 11, rows = 4, pt = each(rows + 1, j => each(cols + 1, i => [320 + i * 56 + (r() - .5) * 34, j * 62 - 4 + (r() - .5) * 26] as const)), shade = [c[0], c[1], mix(c[0], c[1], .5), c[0], c[2]]
    return <Slow by="glow">{each(rows, j => each(cols, i => { const a = pt[j][i], b = pt[j][i + 1], d = pt[j + 1][i], e = pt[j + 1][i + 1], two = (i + j) % 2 ? [[a, b, d], [b, e, d]] : [[a, b, e], [a, e, d]]
      return two.map((t, k) => { const v = r(); return <path key={`${j}-${i}-${k}`} d={'M' + t.map(q => `${n(q[0])} ${n(q[1])}`).join('L') + 'Z'} fill={v > .955 ? c[3] : shade[Math.floor(v * 5)]} stroke={shade[0]} strokeWidth={.6} opacity={.35 + r() * .6} /> }) }))}</Slow> },
  stars: (c, r) => { const s = each(15, i => [360 + i * 36 + r() * 26, 48 + r() * 132] as const); return <>
    {each(90, i => <circle key={i} cx={n(300 + r() * 600)} cy={n(r() * 220)} r={n(.6 + r() * 1.3)} fill={c[2]} opacity={n(.35 + r() * .6)} />)}
    <path d={'M' + s.slice(0, 8).map(q => `${n(q[0])} ${n(q[1])}`).join('L') + 'M' + s.slice(8).map(q => `${n(q[0])} ${n(q[1])}`).join('L')} fill="none" stroke={c[1]} strokeWidth={1.5} opacity={.75} />
    <Slow by="glow">{s.map((q, i) => <g key={i} transform={`translate(${n(q[0])} ${n(q[1])})`}><circle r={i % 4 ? 8 : 15} fill={c[3]} opacity={.14} />{i % 4 ? <circle r={3.4} fill={c[2]} /> : <path d="M0-11 2.6-2.6 11 0 2.6 2.6 0 11-2.6 2.6-11 0-2.6-2.6Z" fill={c[3]} />}</g>)}</Slow>
    <path d={land(206, 12, 80, r() * 6)} fill={c[0]} opacity={.6} /><path d={land(224, 9, 60, r() * 6)} fill={c[0]} /></> },
  terraces: (c, r) => { const p = r() * 6; return <>
    <circle cx={520} cy={92} r={27} fill={c[3]} /><path d={land(126, 18, 130, p)} fill={c[0]} opacity={.6} />
    {each(8, i => { const y = 136 + i * 15, a = 22 - i * 1.6; return <g key={i}><path d={land(y, a, 104, p + .9 + i * .16)} fill={i % 2 ? c[1] : c[0]} /><path d={line(y + 5, a, 104, p + .9 + i * .16)} fill="none" stroke={c[2]} strokeWidth={4.5} strokeDasharray="1 9" strokeLinecap="round" /></g> })}</> },
  print: (c) => <g transform="rotate(-4 600 120)">{each(5, j => each(9, i => { const big = (i + j) % 2 === 0; return <g key={`${i}-${j}`} transform={`translate(${330 + i * 68} ${-8 + j * 62})`}>
      {big ? <><path d="M0 24C-20 14-23-8-5-22 1-27 11-25 12-17 8-20 4-18 4-14 15-6 17 14 0 24Z" fill={c[1]} /><path d="M0 16C-10 9-12-4-3-12 6-4 8 9 0 16Z" fill={c[2]} /><circle cy={5} r={3} fill={c[0]} /></>
        : <>{each(8, k => <ellipse key={k} transform={`rotate(${k * 45})`} cy={-9} rx={3} ry={6} fill={c[0]} />)}<circle r={3.5} fill={c[3]} /></>}</g> }))}</g>,
  jaali: (c, r) => { const s = 58, star = 'M0-24 7-7 24 0 7 7 0 24-7 7-24 0-7-7Z'; return <>
    <Slow by="glow"><circle cx={590} cy={116} r={96} fill={c[3]} opacity={.55} /></Slow>
    {each(6, j => each(12, i => { const x = 320 + i * s + (j % 2) * s / 2, y = -6 + j * 50, v = r(); return <g key={`${i}-${j}`} transform={`translate(${x} ${y})`}><path d="M0-31 28-16V16L0 31-28 16V-16Z" fill={v > .86 ? c[1] : 'none'} stroke={c[0]} strokeWidth={3.5} /><path d={star} fill={v > .86 ? c[3] : v > .5 ? c[1] : c[0]} transform={v > .5 ? undefined : 'rotate(45) scale(.72)'} opacity={v > .5 ? 1 : .8} /></g> }))}</> },
  ikat: (c, r) => { // Stepped diamonds with the feathered edges of tie-dyed yarn.
    const gem = (x: number, y: number, size: number, f: string, k: string) => <g key={k}>{each(size * 2 + 1, q => { const h = (size + .6 - Math.abs(q - size)) * 13 + r() * 7; return <rect key={q} x={n(x + (q - size) * 8 - 4)} y={n(y - h / 2)} width={8.2} height={n(h)} fill={f} /> })}</g>
    return <Slow>{each(3, j => each(7, i => { const x = 322 + i * 104 + (j % 2) * 52, y = 8 + j * 112, odd = (i + j) % 2; return <g key={`${i}-${j}`}>{gem(x, y, 7, c[0], 'a')}{gem(x, y, 5, odd ? c[1] : c[3], 'b')}{gem(x, y, 3, c[2], 'c')}{gem(x, y, 1, odd ? c[3] : c[0], 'd')}</g> }))}
      {each(2, j => each(8, i => gem(270 + i * 104 + (j % 2) * 52, 8 + j * 112, 2, c[1], `s${i}-${j}`)))}</Slow> },
  stepwell: (c, r) => { const flip = r() > .5 ? 1 : 0; return <>{each(5, j => { const y = 244 - j * 56, f = [c[2], c[1], mix(c[0], c[1], .5), c[0], c[0]][j]
      return <g key={j}>{each(6, i => { const x = 270 + i * 128 + ((j + flip) % 2) * 64; return <g key={i}>
        {each(6, k => <rect key={k} x={x + k * 10} y={y - 9 - k * 8} width={128 - k * 20} height={8.4} fill={k % 2 ? mix(f, c[3], .28) : f} />)}<path d={`M${x + 55} ${y - 9}v-14a9 9 0 0 1 18 0v14Z`} fill={j < 2 ? c[3] : mix(f, c[2], .5)} /></g> })}</g> })}</> },
  flock: (c, r) => { const p = r() * 6; return <><circle cx={610} cy={104} r={66} fill={c[2]} /><circle cx={610} cy={104} r={98} fill={c[2]} opacity={.14} />
      {each(3, i => <rect key={i} x={430 + i * 90} y={120 + i * 15} width={210} height={6} rx={3} fill={c[0]} opacity={.85} />)}
      <path d={land(204, 14, 110, p)} fill={c[0]} opacity={.8} />
      <Slow>{each(17, i => { const a = Math.ceil(i / 2), side = i % 2 ? 1 : -1, x = 388 + a * 18 + r() * 5, y = 112 + side * a * 7 + r() * 5, s = .95 - a * .04; return <path key={i} transform={`translate(${n(x)} ${n(y)}) scale(${n(s * 10) / 10})`} d="M-15-6C-8-9-3-5 0 0 3-5 8-9 15-6 8-5 4 0 0 6-4 0-8-5-15-6Z" fill={i % 5 ? c[3] : c[1]} /> })}</Slow></> },
  moons: (c, r) => <>{each(16, i => <circle key={'d' + i} cx={n(350 + r() * 540)} cy={n(20 + r() * 200)} r={2.4} fill={c[2]} opacity={.7} />)}
    <path d={line(112, 12, 90, 1)} fill="none" stroke={c[0]} strokeWidth={2} strokeDasharray="1 9" strokeLinecap="round" />
    {each(7, i => { const x = 380 + i * 80, y = 112 + 16 * Math.sin(x / 90 + 1), s = 44 - Math.abs(i - 3) * 6, w = Math.max(.08, Math.abs(i - 3) / 3); return <g key={i} transform={`translate(${n(x)} ${n(y)}) rotate(-20)`}><circle r={s + 7} fill={c[0]} opacity={.5} /><circle r={s} fill={c[1 + i % 2]} />
      {i === 3 ? <circle r={s} fill={c[3]} /> : <path d={`M0 ${-s}A${s} ${s} 0 0 1 0 ${s}A${n(s * w)} ${s} 0 0 0 0 ${-s}Z`} fill={c[3]} transform={i > 3 ? 'scale(-1 1)' : undefined} />}</g> })}</>,
  arches: (c) => { const arch = (x: number, y: number, w: number, f: string, k: string) => { const u = w / 6; return <path key={k} d={`M${x} ${H + 10}V${y + u * 3}a${u * .8} ${u * .8} 0 0 1 ${u} ${-u}a${u * .8} ${u * .8} 0 0 1 ${u} ${-u}Q${x + u * 2.5} ${y + u * .5} ${x + u * 3} ${y - u * .2}Q${x + u * 3.5} ${y + u * .5} ${x + u * 4} ${y + u}a${u * .8} ${u * .8} 0 0 1 ${u} ${u}a${u * .8} ${u * .8} 0 0 1 ${u} ${u}V${H + 10}Z`} fill={f} /> }
    return <>{each(4, i => { const x = 318 + i * 150; return <g key={i}>{arch(x, 44, 142, c[0], 'a')}{arch(x + 16, 68, 110, c[1], 'b')}{arch(x + 31, 92, 80, c[2], 'c')}{arch(x + 45, 118, 52, c[3], 'd')}</g> })}
      <rect x={300} y={20} width={600} height={5} fill={c[0]} />{each(30, i => <circle key={i} cx={310 + i * 20} cy={33} r={3} fill={c[1]} />)}</> },
}

/** Today's picture behind a header. It never takes room, and never sits where text needs to be read. */
export function DailyArt() {
  const { look, seed } = useLook()
  return useMemo(() => look.scene && <div className="day-art" aria-hidden="true" data-look={look.name}>
    <svg viewBox={`0 0 ${W} ${H}`} preserveAspectRatio="xMaxYMid slice" focusable="false">{SCENES[look.scene](look.art, random(seed))}</svg></div>, [look, seed])
}
