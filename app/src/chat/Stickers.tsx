import { lazy, Suspense, type ReactNode } from 'react'

/* Our own stickers: "Tick", the logo's check mark with a face. A sticker is only a name such as "done-2" (pose and colour);
   everyone's app draws it, so nothing is downloaded and nothing can hide inside one. */
const COLORS: [string, string][] = [['#7B4FE8', '#B78CF7'], ['#FF7A50', '#FFB08F'], ['#1FAE78', '#7FE0B8'], ['#2B8FE0', '#8CC8FA'], ['#E0508F', '#F9A5CB'], ['#E0A100', '#FFD75E']]
const INK = '#17131F'

const eyes: Record<string, ReactNode> = {
  open: <><circle cx="66" cy="76" r="5" fill={INK} /><circle cx="94" cy="76" r="5" fill={INK} /><circle cx="68" cy="74" r="1.7" fill="#fff" /><circle cx="96" cy="74" r="1.7" fill="#fff" /></>,
  happy: <path d="M59 78q7-9 14 0M87 78q7-9 14 0" stroke={INK} strokeWidth="4" fill="none" strokeLinecap="round" />,
  sleep: <path d="M59 76q7 7 14 0M87 76q7 7 14 0" stroke={INK} strokeWidth="4" fill="none" strokeLinecap="round" />,
  wink: <><circle cx="66" cy="76" r="5" fill={INK} /><path d="M87 77q7-8 14 0" stroke={INK} strokeWidth="4" fill="none" strokeLinecap="round" /></>,
  wide: <><circle cx="66" cy="75" r="8" fill="#fff" /><circle cx="94" cy="75" r="8" fill="#fff" /><circle cx="67" cy="76" r="4" fill={INK} /><circle cx="93" cy="76" r="4" fill={INK} /></>,
  cool: <path d="M52 68h56v5q-2 13-14 13-10 0-12-11h-4q-2 11-12 11-12 0-14-13Z" fill={INK} />,
}
const mouth: Record<string, ReactNode> = {
  smile: <path d="M70 90q10 10 20 0" stroke={INK} strokeWidth="4" fill="none" strokeLinecap="round" />,
  grin: <path d="M67 88h26q-2 15-13 15T67 88Z" fill={INK} />,
  small: <path d="M75 93h10" stroke={INK} strokeWidth="4" strokeLinecap="round" />,
  oh: <ellipse cx="80" cy="94" rx="5" ry="6" fill={INK} />,
  sad: <path d="M71 97q9-9 18 0" stroke={INK} strokeWidth="4" fill="none" strokeLinecap="round" />,
}
const Arm = ({ d }: { d: string }) => <path d={d} stroke={INK} strokeWidth="5" fill="none" strokeLinecap="round" />
const Star = ({ x, y, s = 1, c = '#FFD23F' }: { x: number; y: number; s?: number; c?: string }) => <path d="M0-9 2.6-2.9 9-2.4 4.1 1.8 5.7 8 0 4.6-5.7 8-4.1 1.8-9-2.4-2.6-2.9Z" fill={c} transform={`translate(${x} ${y}) scale(${s})`} />
const Bits = () => <>{[[26, 34, '#FF5A7A'], [44, 18, '#FFD23F'], [118, 20, '#3DBE8B'], [136, 38, '#7CC7FF'], [20, 62, '#8B5CF6'], [142, 66, '#FF9F1C']].map(([x, y, c], i) => <rect key={i} x={x as number} y={y as number} width="8" height="8" rx="2" fill={c as string} transform={`rotate(${i * 25} ${x} ${y})`} />)}</>

const POSES: Record<string, { say: string[]; eyes: string; mouth: string; back?: ReactNode; front?: ReactNode; tilt?: number }> = {
  done: { say: ['Done!', 'All sorted', 'Ticked off'], eyes: 'happy', mouth: 'grin', tilt: -4, front: <><Arm d="M116 88q14-6 14-24" /><circle cx="131" cy="50" r="17" fill="#1FAE78" stroke="#fff" strokeWidth="3" /><path d="m123 50 6 6 11-12" stroke="#fff" strokeWidth="5" fill="none" strokeLinecap="round" strokeLinejoin="round" /></> },
  onit: { say: ['On it', 'Right away', 'Leave it to me'], eyes: 'open', mouth: 'smile', tilt: 5, back: <path d="M8 62h20M4 80h22M10 98h18" stroke="#B9B4C6" strokeWidth="5" strokeLinecap="round" />, front: <Arm d="M116 92q16 0 22-14" /> },
  thanks: { say: ['Thank you!', 'Thanks a ton', 'Dhanyavaad'], eyes: 'sleep', mouth: 'smile', front: <><path d="M80 126C62 112 58 104 66 98q8-4 14 5 6-9 14-5 8 6-14 28Z" fill="#FF4D6D" stroke="#fff" strokeWidth="3" /></> },
  great: { say: ['Great work!', 'Superb!', 'Shabash!'], eyes: 'happy', mouth: 'grin', back: <Bits />, front: <><Star x={24} y={92} s={1.3} /><Star x={138} y={92} s={1.3} /></> },
  morning: { say: ['Good morning', 'Rise and shine', 'Suprabhat'], eyes: 'open', mouth: 'smile', back: <g>{Array.from({ length: 12 }, (_, i) => <path key={i} d="M80 2v14" stroke="#FFB020" strokeWidth="6" strokeLinecap="round" transform={`rotate(${i * 30} 80 76)`} />)}<circle cx="80" cy="76" r="57" fill="#FFD75E" /></g> },
  chai: { say: ['Chai break?', 'Cutting chai', 'Back in 10'], eyes: 'happy', mouth: 'smile', front: <><path d="M104 74q-4-7 2-12M116 74q-4-7 2-12" stroke="#B9B4C6" strokeWidth="4" fill="none" strokeLinecap="round" /><path d="M94 80h34l-5 36q-12 5-24 0Z" fill="#C97B3D" stroke="#fff" strokeWidth="3" /><path d="M95 88h32" stroke="#F3C89B" strokeWidth="5" /></> },
  shipped: { say: ['Shipped!', "It's live", 'Launched'], eyes: 'wide', mouth: 'grin', tilt: 8, front: <><path d="M62 124q18 34 36 0Z" fill="#FF8A1F" /><path d="M70 124q10 20 20 0Z" fill="#FFE27A" /></>, back: <><Star x={24} y={38} /><Star x={138} y={30} /><Star x={142} y={104} s={0.8} /></> },
  help: { say: ['Need a hand', 'Stuck here', 'Help please'], eyes: 'wide', mouth: 'oh', front: <><Arm d="M116 86q16-8 14-32" /><path d="M130 54V20l22 9-22 9" fill="#FF5A5A" stroke={INK} strokeWidth="4" strokeLinejoin="round" /></> },
  meeting: { say: ['In a meeting', 'On a call', 'Talk soon'], eyes: 'open', mouth: 'small', front: <><path d="M44 78Q42 30 80 30T116 78" stroke={INK} strokeWidth="6" fill="none" /><rect x="36" y="70" width="14" height="24" rx="6" fill={INK} /><rect x="110" y="70" width="14" height="24" rx="6" fill={INK} /><path d="M117 94q-2 14-22 14" stroke={INK} strokeWidth="4" fill="none" /></> },
  approved: { say: ['Looks good', 'Approved', 'Go ahead'], eyes: 'wink', mouth: 'smile', front: <g transform="translate(118 62)"><path d="M0 44V20L10 0q10 0 7 14l-1 5h14q7 2 5 9l-5 15q-2 5-9 5H8Z" fill="#FFD75E" stroke={INK} strokeWidth="4" strokeLinejoin="round" /></g> },
  birthday: { say: ['Happy birthday!', 'Party time', 'Cake is on you'], eyes: 'happy', mouth: 'grin', back: <Bits />, front: <><path d="M80 4 62 42h36Z" fill="#FF5A7A" stroke="#fff" strokeWidth="3" /><path d="m70 26 20 8" stroke="#FFD23F" strokeWidth="5" /><circle cx="80" cy="6" r="7" fill="#FFD23F" /></> },
  welcome: { say: ['Welcome!', 'Namaste', 'Glad you’re here'], eyes: 'happy', mouth: 'smile', front: <><path d="M70 122q-6-22 10-30 16 8 10 30Z" fill="#FFD9B8" stroke={INK} strokeWidth="3.5" /><path d="M80 93v28" stroke={INK} strokeWidth="3" /></> },
  friday: { say: ['Friday mode', 'Weekend soon', 'Almost there'], eyes: 'cool', mouth: 'grin', tilt: -5, back: <circle cx="126" cy="34" r="22" fill="#FFB020" /> },
  night: { say: ['Good night', 'Logging off', 'See you tomorrow'], eyes: 'sleep', mouth: 'small', back: <path d="M132 14a26 26 0 1 0 16 44 22 22 0 0 1-16-44Z" fill="#FFD75E" />, front: <path d="M20 34h14L20 50h14M8 60h9l-9 10h9" stroke="#8B86A0" strokeWidth="4" fill="none" strokeLinecap="round" strokeLinejoin="round" /> },
  bug: { say: ['Found a bug', 'Bug hunt', 'Investigating'], eyes: 'wide', mouth: 'small', front: <><circle cx="112" cy="98" r="22" fill="#DDF1FF" stroke={INK} strokeWidth="6" /><path d="m128 114 16 16" stroke={INK} strokeWidth="9" strokeLinecap="round" /><ellipse cx="112" cy="99" rx="7" ry="10" fill="#D62828" /><path d="M112 90v18M101 92l5 4M123 92l-5 4M100 102h5M124 102h-5" stroke={INK} strokeWidth="2.6" /></> },
  congrats: { say: ['Congratulations!', 'We did it', 'Champions'], eyes: 'happy', mouth: 'grin', back: <Bits />, front: <g transform="translate(80 118)"><path d="M-17-24h34v10q0 16-17 16T-17-14Z" fill="#FFC83C" stroke="#fff" strokeWidth="3" /><path d="M-5 2H5v8h9v6h-28v-6h9Z" fill="#E0A100" /></g> },
  sorry: { say: ['Sorry!', 'My mistake', 'Fixing it'], eyes: 'open', mouth: 'sad', tilt: -6, front: <path d="M102 82q-7 11 0 15 8-4 0-15Z" fill="#6CC4FF" /> },
  focus: { say: ['Focus time', 'Deep work', 'Heads down'], eyes: 'open', mouth: 'small', front: <><path d="M36 106h88l8 28H28Z" fill="#D9D6E3" stroke={INK} strokeWidth="4" strokeLinejoin="round" /><circle cx="80" cy="120" r="5" fill={INK} /></> },
}
const NAMES = Object.keys(POSES)
const FESTIVALS: Record<string, string> = { christmas: 'Merry Christmas', diwali: 'Happy Diwali', holi: 'Happy Holi', onam: 'Happy Onam', pongal: 'Happy Pongal', ganesh: 'Happy Ganesh Chaturthi', ugadi: 'Happy Ugadi', durga: 'Shubho Pujo', bihu: 'Happy Bihu', eid: 'Eid Mubarak' }

const FestivalThumb = lazy(() => import('../FestivalArt').then(m => ({ default: m.FestivalThumb })))

const parts = (key: string) => { const [pose, n] = key.split('-'); return { pose, n: Number(n) || 0 } }
export function stickerLabel(key: string) {
  if (key.startsWith('fest-')) return FESTIVALS[key.slice(5)] ?? 'Festival'
  const { pose, n } = parts(key); const p = POSES[pose]
  return p ? p.say[n % p.say.length] : 'Sticker'
}

export function Sticker({ name, size = 150 }: { name: string; size?: number }) {
  const label = stickerLabel(name)
  if (name.startsWith('fest-') && FESTIVALS[name.slice(5)])
    return <span className="sticker fest" role="img" aria-label={label} style={{ width: size * 1.3 }}><Suspense fallback={null}><FestivalThumb festivalKey={name.slice(5)} /></Suspense><b>{label}</b></span>
  const { pose, n } = parts(name); const p = POSES[pose]
  if (!p) return <span className="muted small">This sticker needs a newer version of the app. Refresh the page.</span>
  const [a, b] = COLORS[n % COLORS.length]; const id = `st-${n % COLORS.length}`
  const font = label.length > 14 ? 17 : label.length > 10 ? 20 : 24
  return (
    <svg className="sticker" width={size} height={size} viewBox="0 0 160 170" role="img" aria-label={label}>
      <defs><linearGradient id={id} x1="0" y1="1" x2="1" y2="0"><stop stopColor={a} /><stop offset="1" stopColor={b} /></linearGradient></defs>
      <g className="sticker-body">{p.back}<g transform={`rotate(${p.tilt ?? 0} 80 82)`}><rect x="42" y="42" width="76" height="80" rx="24" fill={`url(#${id})`} stroke="#fff" strokeWidth="4" />{eyes[p.eyes]}{mouth[p.mouth]}<circle cx="56" cy="88" r="5" fill="#fff" opacity=".3" /><circle cx="104" cy="88" r="5" fill="#fff" opacity=".3" /></g>{p.front}</g>
      <text x="80" y="160" textAnchor="middle" fontSize={font} fontWeight="800" fontFamily="var(--display)" fill={INK} stroke="#fff" strokeWidth="6" strokeLinejoin="round" paintOrder="stroke" letterSpacing="-.5">{label}</text>
    </svg>
  )
}

/** Eight for today, the same for the whole team: a new mix of moods, wordings and colours every day. */
export function todaysStickers(day: string): string[] {
  let seed = [...day].reduce((h, c) => Math.imul(h ^ c.charCodeAt(0), 16777619), 2166136261) >>> 0
  const next = (n: number) => { seed = Math.imul(seed ^ (seed >>> 15), 2246822519) >>> 0; seed = (seed + 0x6D2B79F5) >>> 0; return (seed >>> 8) % n }
  const weekday = new Date(day + 'T12:00:00Z').getUTCDay()
  const first = weekday === 5 ? 'friday' : weekday === 1 ? 'morning' : null
  const pool = NAMES.filter(x => x !== first && x !== 'friday')
  const picks = first ? [first] : []
  while (picks.length < 8) picks.push(pool.splice(next(pool.length), 1)[0])
  return picks.map(x => `${x}-${next(COLORS.length)}`)
}
export const allStickers = () => NAMES.map((x, i) => `${x}-${i % COLORS.length}`)
export const festivalStickers = (now?: string | null) => Object.keys(FESTIVALS).sort((a, b) => Number(b === now) - Number(a === now)).map(k => `fest-${k}`)
