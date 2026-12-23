import type { CSSProperties, ReactElement, ReactNode } from 'react'

/* Festival scenes for the dark page header. Everything is drawn here as SVG: no image downloads, nothing third-party.
   Motion uses only transform and opacity, stops when paused, and is off for people who ask their device for less motion. */

const at = (x: number, y: number, s = 1, r = 0) => `translate(${x} ${y}) scale(${s}) rotate(${r})`
const wait = (s: number, d?: number): CSSProperties => ({ animationDelay: `${-s}s`, ...(d ? { animationDuration: `${d}s` } : {}) })
const ring = (n: number) => Array.from({ length: n }, (_, i) => (360 / n) * i)

/* ---------------- Shared pieces ---------------- */
const Stars = ({ color = '#fff', pts }: { color?: string; pts: [number, number, number][] }) => <>{pts.map(([x, y, r], i) => <circle key={i} className="fa-twinkle" style={wait(i * 0.7)} cx={x} cy={y} r={r} fill={color} />)}</>
const SKY: [number, number, number][] = [[120, 50, 1.6], [180, 24, 2], [236, 72, 1.4], [330, 30, 1.8], [392, 60, 1.4], [452, 22, 2], [520, 54, 1.6], [580, 26, 1.8], [622, 78, 1.4]]

const Flame = ({ x, y, s = 1, d = 0 }: { x: number; y: number; s?: number; d?: number }) => (
  <g transform={at(x, y, s)}>
    <circle className="fa-glow" style={wait(d)} r="26" cy="-12" fill="#FFB020" opacity=".22" />
    <g className="fa-flame" style={wait(d)}><path d="M0 0C-9-3-9-13 0-30 9-13 9-3 0 0Z" fill="#FF8A1F" /><path d="M0-1C-5-3-4-10 0-19 4-10 5-3 0-1Z" fill="#FFE27A" /></g>
  </g>)
const Diya = ({ x, y, s = 1, d = 0, c = '#C1572B' }: { x: number; y: number; s?: number; d?: number; c?: string }) => (
  <g transform={at(x, y, s)}>
    <Flame x={0} y={-8} s={0.95} d={d} />
    <path d="M-34-10H34C30 10 16 16 0 16S-30 10-34-10Z" fill={c} /><ellipse cy="-10" rx="34" ry="6" fill="#E98A4B" /><ellipse cy="-10" rx="25" ry="3.6" fill="#6B2A12" />
    {[-18, -6, 6, 18].map(i => <circle key={i} cx={i} cy="3" r="2.4" fill="#FFD23F" />)}
  </g>)
const Swing = ({ x, len, d = 0, children }: { x: number; len: number; d?: number; children: ReactNode }) => (
  <g transform={at(x, -56)}><g className="fa-swing" style={wait(d)}><path d={`M0 0V${len + 56}`} stroke="#fff" strokeOpacity=".35" strokeWidth="1.5" /><g transform={at(0, len + 56)}>{children}</g></g></g>)
const Flower = ({ x, y, r = 10, c, m = '#FFD23F', n = 8 }: { x: number; y: number; r?: number; c: string; m?: string; n?: number }) => (
  <g transform={at(x, y)}>{ring(n).map(a => <ellipse key={a} cy={-r * 0.62} rx={r * 0.32} ry={r * 0.56} fill={c} transform={`rotate(${a})`} />)}<circle r={r * 0.32} fill={m} /></g>)
const Toran = ({ x1, x2, y = 8, leaf = '#4C9A2A', bloom = '#FF9F1C' }: { x1: number; x2: number; y?: number; leaf?: string; bloom?: string }) => {
  const n = Math.round((x2 - x1) / 34)
  return <>{Array.from({ length: n + 1 }, (_, i) => {
    const x = x1 + i * 34, dy = Math.sin((i / n) * Math.PI) * 22
    return <g key={i} transform={at(x, y + dy)}><g className="fa-swing" style={wait(i * 0.35)}><path d="M0 0C-11 12-9 30 0 44 9 30 11 12 0 0Z" fill={leaf} /><path d="M0 4V38" stroke="#fff" strokeOpacity=".3" /></g><circle r="7" fill={bloom} /><circle r="3.4" fill="#fff" opacity=".45" /></g>
  })}</>
}
const Burst = ({ x, y, s = 1, c, d }: { x: number; y: number; s?: number; c: string; d: number }) => (
  <g transform={at(x, y, s)}><g className="fa-burst" style={wait(d)}>{ring(14).map((a, i) => <g key={a} transform={`rotate(${a})`}><path d={`M0-14V${i % 2 ? -36 : -46}`} stroke={c} strokeWidth="2.6" strokeLinecap="round" /><circle cy={i % 2 ? -43 : -54} r="2.4" fill="#fff" /></g>)}</g></g>)
const Smoke = ({ x, y, d = 0 }: { x: number; y: number; d?: number }) => <>{[0, 1, 2].map(i => <circle key={i} className="fa-smoke" style={wait(d + i * 1.5)} cx={x} cy={y} r="9" fill="#fff" opacity="0" />)}</>
const Dhol = ({ x, y, s = 1, body = '#B5482A', r = 0 }: { x: number; y: number; s?: number; body?: string; r?: number }) => (
  <g transform={at(x, y, s, r)}><g className="fa-beat"><path d="M-46-26C-20-38 20-38 46-26V26C20 38-20 38-46 26Z" fill={body} />
    <path d="M-40-28-20 32 0-34 20 32 40-28" fill="none" stroke="#FFE2A8" strokeWidth="3" strokeLinejoin="round" />
    <ellipse cx="-46" rx="10" ry="27" fill="#F6E3C0" /><ellipse cx="-46" rx="5" ry="14" fill="#2A1A12" /><ellipse cx="46" rx="10" ry="27" fill="#E7CC9C" /></g></g>)

/* ---------------- One scene per festival, on a 720 × 326 canvas (y from -56 to 270). Right-hand side stays simpler: page buttons sit there. ---------------- */
const Pine = ({ x, y, s, lights, d = 0 }: { x: number; y: number; s: number; lights?: boolean; d?: number }) => (
  <g transform={at(x, y, s)}>
    <rect x="-8" y="-18" width="16" height="22" rx="2" fill="#6B4226" />
    {[[62, -12, 58], [50, -52, 54], [37, -90, 50]].map(([w, b, h], i) => <g key={i}><path d={`M0 ${b - h}L${w} ${b}Q0 ${b + 14}-${w} ${b}Z`} fill={['#1F7A45', '#26905A', '#2FA567'][i]} /><path d={`M0 ${b - h}L${w * 0.4} ${b - h * 0.6}Q${w * 0.1} ${b - h * 0.45}-${w * 0.12} ${b - h * 0.62}-${w * 0.25} ${b - h * 0.5}-${w * 0.4} ${b - h * 0.6}Z`} fill="#fff" opacity=".92" /></g>)}
    {lights && [[-40, -16], [-14, -10], [16, -10], [42, -17], [-28, -56], [0, -50], [28, -57], [-15, -95], [14, -94]].map(([cx, cy], i) => <circle key={i} className="fa-twinkle" style={wait(d + i * 0.43, 1.9)} cx={cx} cy={cy} r="4.6" fill={['#FFD23F', '#FF5A5A', '#7CC7FF'][i % 3]} />)}
    {lights && <g transform={at(0, -143)}><circle className="fa-glow" r="24" fill="#FFD23F" opacity=".25" /><path d="M0-15 4.4-4.8 15-4 6.8 3 9.4 13.4 0 7.6-9.4 13.4-6.8 3-15-4-4.4-4.8Z" fill="#FFD23F" /></g>}
  </g>)
const Gift = ({ x, y, c, r, s = 1 }: { x: number; y: number; c: string; r: string; s?: number }) => <g transform={at(x, y, s)}><rect x="-20" y="-30" width="40" height="30" rx="3" fill={c} /><rect x="-23" y="-38" width="46" height="11" rx="3" fill={c} /><rect x="-4" y="-38" width="8" height="38" fill={r} /><path d="M0-38C-16-56-22-38 0-38 22-38 16-56 0-38Z" fill="none" stroke={r} strokeWidth="4" /></g>
const Christmas = () => <>
  <Stars pts={SKY} />
  <circle cx="548" cy="62" r="26" fill="#FFF4D6" /><circle cx="560" cy="55" r="23" fill="#0A140E" />
  <g className="fa-fly"><g transform={at(0, 74, 0.8)} fill="#F4D9A8">
    {[0, 62].map(x => <g key={x} transform={at(x + 70, 0)}><path d="M-22-6Q-4-14 14-6L22-20 30-22 28-12 18 0 14 6 20 18 15 19 6 8-10 8-20 19-24 17-17 5Z" /><path d="M24-21 20-34M24-21 32-33M22-28 15-32" stroke="#F4D9A8" strokeWidth="2.4" fill="none" strokeLinecap="round" /></g>)}
    <path d="M-34 0 160-8" stroke="#F4D9A8" strokeWidth="1.4" fill="none" opacity=".6" />
    <path d="M-104-22C-104 6-92 14-70 14H-44C-32 14-30 0-34-10-50-2-62-4-68-18Z" fill="#D62828" /><path d="M-108 24H-40Q-26 24-24 12" stroke="#FFD23F" strokeWidth="4" fill="none" strokeLinecap="round" />
    <circle cx="-64" cy="-24" r="13" fill="#E23B3B" /><circle cx="-60" cy="-42" r="8" fill="#FFD9B8" /><path d="M-68-45Q-62-62-48-54L-53-45Z" fill="#E23B3B" /><circle cx="-47" cy="-53" r="3.4" fill="#fff" /><path d="M-60-38q9 0 8-5 0 14-9 14-7-1-7-9Z" fill="#fff" /><circle cx="-90" cy="-22" r="13" fill="#8A5A2B" />
  </g></g>
  <path d="M60 236Q220 186 400 214T760 196V290H60Z" fill="#2B4A3B" />
  <Pine x={452} y={222} s={0.62} /><Pine x={516} y={218} s={0.8} /><Pine x={610} y={216} s={0.66} /><Pine x={176} y={234} s={0.56} />
  <path d="M0 262Q180 214 380 240T760 226V300H0Z" fill="#EAF4F1" />
  <g transform={at(384, 240)}><rect x="-40" y="-52" width="80" height="54" fill="#A9472F" /><path d="M-54-48 0-92 54-48Z" fill="#fff" /><rect x="20" y="-94" width="14" height="28" fill="#7D3220" /><Smoke x={27} y={-104} /><rect x="-10" y="-34" width="20" height="36" rx="2" fill="#5A2A18" />{[-26, 26].map(x => <rect key={x} className="fa-warm" x={x - 8} y="-34" width="16" height="16" rx="2" fill="#FFD76B" />)}</g>
  <Pine x={276} y={250} s={1.12} lights /><Gift x={218} y={258} c="#D62828" r="#FFD23F" /><Gift x={336} y={258} c="#FFD23F" r="#D62828" s={0.85} />
</>

const Lantern = ({ c, c2 }: { c: string; c2: string }) => <><circle className="fa-glow" r="44" cy="28" fill={c} opacity=".2" /><path d="M0 0 24 16V42L0 58-24 42V16Z" fill={c} /><path d="M0 0 9 16V42L0 58-9 42V16Z" fill={c2} /><path d="M-24 29H24" stroke="#fff" strokeOpacity=".5" strokeWidth="2" />{[-14, -5, 5, 14].map(x => <path key={x} d={`M${x} 52V${78 - Math.abs(x)}`} stroke={c2} strokeWidth="3" strokeLinecap="round" />)}</>
const Diwali = () => <>
  <Burst x={176} y={74} c="#FFD23F" d={0} /><Burst x={344} y={62} s={1.2} c="#FF6FA3" d={1.3} /><Burst x={606} y={82} s={0.9} c="#7CC7FF" d={2.3} />
  <Swing x={262} len={26}><Lantern c="#E8457A" c2="#FFB3CB" /></Swing><Swing x={444} len={14} d={1.2}><Lantern c="#FF9F1C" c2="#FFE08A" /></Swing><Swing x={532} len={40} d={2}><Lantern c="#8B5CF6" c2="#D6C4FF" /></Swing>
  <g transform={at(322, 270)}><g className="fa-spin">{([[118, 16, '#E8457A'], [92, 14, '#FF9F1C'], [66, 12, '#FFD23F'], [42, 10, '#3DBE8B']] as const).map(([r, n, c]) => ring(n).map(a => <ellipse key={`${r}${a}`} cy={-r + 14} rx={r / 7 + 3} ry="16" fill={c} transform={`rotate(${a})`} />))}<circle r="20" fill="#fff" opacity=".9" /></g></g>
  <Diya x={150} y={246} s={0.86} d={0.4} /><Diya x={214} y={252} s={1.05} d={1} /><Diya x={322} y={250} s={1.5} d={0.2} /><Diya x={430} y={252} s={1.05} d={0.7} /><Diya x={496} y={248} s={0.86} d={1.4} />
</>

const Pot = ({ x, y, s = 1, c, d }: { x: number; y: number; s?: number; c: string; d: number }) => <g transform={at(x, y, s)}>
  <g className="fa-puff" style={wait(d)}>{([[-26, -76, 20], [4, -98, 27], [30, -74, 19], [-4, -66, 22]] as const).map(([a, b, r]) => <circle key={a} cx={a} cy={b} r={r} fill={c} opacity=".55" />)}</g>
  <path d="M-34-36Q0-78 34-36Z" fill={c} /><path d="M-38-36H38C50-8 34 8 0 8S-50-8-38-36Z" fill="#B4562E" /><rect x="-42" y="-42" width="84" height="10" rx="5" fill="#D9783F" /><path d="M-41-16q10 9 20 0t20 0 20 0 21 0" stroke="#FFE2A8" strokeWidth="3" fill="none" /></g>
const Holi = () => <>
  {([[210, 96, 54, '#FF4D9D', 0], [330, 70, 62, '#3DA5FF', 1.4], [470, 88, 56, '#FFD23F', 2.6], [592, 74, 50, '#7FB800', 0.8], [396, 126, 44, '#A855F7', 3.4]] as const).map(([x, y, r, c, d]) => <g key={x} className="fa-puff" style={wait(d, 6)}><circle cx={x} cy={y} r={r} fill={c} opacity=".32" /><circle cx={x + r * 0.7} cy={y + 14} r={r * 0.62} fill={c} opacity=".32" /><circle cx={x - r * 0.66} cy={y + 18} r={r * 0.56} fill={c} opacity=".32" />{ring(9).map(a => <circle key={a} cx={x + Math.cos(a) * r * 1.35} cy={y + Math.sin(a) * r * 1.1} r={2 + (a % 3)} fill={c} />)}</g>)}
  <Pot x={186} y={250} c="#FF4D9D" d={0} s={0.9} /><Pot x={284} y={256} c="#FFD23F" d={1.2} s={1.1} /><Pot x={386} y={256} c="#3DA5FF" d={2.4} s={1.1} /><Pot x={484} y={250} c="#7FB800" d={3.2} s={0.9} />
</>

const Palm = ({ x, y, s = 1, d = 0 }: { x: number; y: number; s?: number; d?: number }) => <g transform={at(x, y, s)}><path d="M-5 0Q8-70-2-134L6-134Q18-66 9 0Z" fill="#8A5A33" /><g className="fa-sway" style={wait(d)}>{[-150, -112, -72, -34, 8, 190].map(a => <path key={a} d="M0 0Q34-22 70 6 36-6 0 6Z" fill={a % 4 ? '#2F9E57' : '#3FB86B'} transform={`translate(2 -134) rotate(${a})`} />)}<circle cx="-4" cy="-126" r="6" fill="#6B4226" /><circle cx="9" cy="-125" r="6" fill="#7D4E2B" /></g></g>
const Water = ({ y, c, d, o = 1 }: { y: number; c: string; d: number; o?: number }) => <path className="fa-wave" style={wait(d)} opacity={o} fill={c} d={`M-80 ${y}${Array.from({ length: 12 }, () => 'q20-9 40 0t40 0').join('')}V300H-80Z`} />
const Onam = () => <>
  <circle className="fa-glow" cx="420" cy="118" r="78" fill="#FFB347" opacity=".18" /><circle cx="420" cy="118" r="46" fill="#FFC15A" />
  <Palm x={562} y={220} s={1.1} /><Palm x={618} y={224} s={0.85} d={1.4} /><Palm x={164} y={226} s={0.95} d={0.7} />
  <Water y={206} c="#1C6B73" d={0} o={0.8} />
  <g className="fa-boat"><path d="M150 206Q300 246 470 212 520 200 540 128 556 150 540 190 520 236 440 244H250Q180 238 150 206Z" fill="#6B3A1E" /><path d="M150 206Q300 246 470 212 520 200 540 128" stroke="#FFD23F" strokeWidth="4" fill="none" /><circle cx="541" cy="126" r="7" fill="#FFD23F" />
    {Array.from({ length: 8 }, (_, i) => <g key={i} transform={at(226 + i * 30, 214 - Math.abs(i - 3) * 0.8)}><circle cy="-30" r="7" fill="#8A5230" /><path d="M-9 4Q-9-21 0-21T9 4Z" fill="#fff" /><path d="M-9-4H9" stroke="#D9A520" strokeWidth="2" /><g className="fa-row"><path d="M2-12-18 36" stroke="#E8B56A" strokeWidth="3.4" strokeLinecap="round" /><ellipse cx="-19" cy="38" rx="4" ry="9" fill="#E8B56A" transform="rotate(22 -19 38)" /></g></g>)}</g>
  <Water y={238} c="#2A8C94" d={1.6} />
  {[[210, 258, '#FF8A3D'], [330, 262, '#FFD23F'], [452, 258, '#FF6FA3']].map(([x, y, c]) => <Flower key={x} x={x as number} y={y as number} r={13} c={c as string} m="#fff" />)}
</>

const Cane = ({ x, r }: { x: number; r: number }) => <g transform={at(x, 262, 1, r)}>{[0, 1, 2, 3, 4, 5].map(i => <rect key={i} x="-6" y={-32 - i * 32} width="12" height="30" rx="3" fill={i % 2 ? '#8E4B7B' : '#A65C90'} />)}<g className="fa-sway">{[-128, -108, -70, -48].map(a => <path key={a} d="M0 0Q34-10 66 10 32-1 0 6Z" fill="#7FB800" transform={`translate(0 -190) rotate(${a})`} />)}</g></g>
const Pongal = () => <>
  <g transform={at(352, 118)}><circle className="fa-glow" r="104" fill="#FFC83C" opacity=".16" /><g className="fa-spin">{ring(16).map(a => <path key={a} d="M-7-64 0-92 7-64Z" fill="#FFB020" transform={`rotate(${a})`} />)}</g><circle r="54" fill="#FFC83C" /></g>
  <Cane x={212} r={-7} /><Cane x={236} r={3} /><Cane x={500} r={-3} /><Cane x={524} r={8} />
  <Smoke x={330} y={110} /><Smoke x={374} y={104} d={0.8} />
  <g transform={at(352, 236)}>
    <path d="M-56-62H56C80-22 60 10 0 10S-80-22-56-62Z" fill="#B4532A" /><path d="M-60-26Q0-10 60-26" stroke="#fff" strokeWidth="4" fill="none" strokeDasharray="2 9" strokeLinecap="round" /><path d="M-48-46h96" stroke="#FFD23F" strokeWidth="4" />
    <rect x="-62" y="-76" width="124" height="15" rx="7" fill="#D06C38" />
    <g className="fa-boil"><path d="M-58-72Q-54-98-32-92-20-112 0-100 22-114 34-94 56-98 58-72Z" fill="#FFF8EA" /><path d="M-52-74q-8 16-2 30 8 2 9-10l3-18ZM40-74q12 20 6 40-9 2-10-12Z" fill="#FFF8EA" /></g>
    {[-26, 0, 26].map((x, i) => <Flame key={x} x={x} y={34} s={0.95} d={i * 0.4} />)}<path d="M-46 32 46 40M-46 40 46 32" stroke="#7D4E2B" strokeWidth="8" strokeLinecap="round" />
  </g>
  {[160, 440, 580].map((x, i) => <g key={x} transform={at(x, 254, 1 - i * 0.1)} stroke="#fff" strokeOpacity=".7" strokeWidth="2" fill="none">{ring(4).map(a => <path key={a} d="M0 0C-16-10-10-26 0-26S16-10 0 0Z" transform={`scale(1 .5) rotate(${a})`} />)}<circle r="3" fill="#FFC83C" stroke="none" /></g>)}
</>

const Bell = () => <><circle r="5" fill="none" stroke="#FFD23F" strokeWidth="3" cy="2" /><path d="M0 6C18 8 18 32 26 44H-26C-18 32-18 8 0 6Z" fill="#E2A93B" /><path d="M-6 12C-13 18-13 30-17 40H-9C-9 28-9 18-6 12Z" fill="#fff" opacity=".35" /><rect x="-30" y="43" width="60" height="7" rx="3.5" fill="#B87F22" /><circle cy="55" r="6" fill="#B87F22" /></>
const Modak = ({ x, y, s = 1 }: { x: number; y: number; s?: number }) => <g transform={at(x, y, s)}><path d="M0-42C6-28 28-22 26-6 24 4-24 4-26-6-28-22-6-28 0-42Z" fill="#FFF1D6" /><path d="M0-38C-3-24-14-14-14-2M0-38V0M0-38C3-24 14-14 14-2" stroke="#DDB67C" strokeWidth="2" fill="none" /></g>
const Ganesh = () => <>
  <g transform={at(338, 168)}><circle className="fa-glow" r="120" fill="#FF9F1C" opacity=".14" /><g className="fa-spin">{ring(24).map((a, i) => <path key={a} d={`M-5-92 0-${i % 2 ? 116 : 128} 5-92Z`} fill={i % 2 ? '#FF6B35' : '#FFD23F'} opacity=".85" transform={`rotate(${a})`} />)}</g><circle r="86" fill="none" stroke="#FFD23F" strokeWidth="4" /><circle r="76" fill="#5A1E12" /></g>
  <Toran x1={118} x2={594} bloom="#FF9F1C" />
  <Swing x={196} len={50}><Bell /></Swing><Swing x={480} len={50} d={1}><Bell /></Swing>
  <Modak x={302} y={202} /><Modak x={338} y={202} s={1.1} /><Modak x={374} y={202} /><Modak x={320} y={174} /><Modak x={356} y={174} /><Modak x={338} y={146} />
  <path d="M262 200H414Q402 226 370 228H306Q274 226 262 200Z" fill="#E2A93B" /><path d="M312 228H364L376 244H300Z" fill="#B87F22" />
  <Diya x={222} y={248} d={0.5} /><Diya x={454} y={248} d={1.1} />
  <Flower x={266} y={250} r={17} c="#E0283C" n={5} /><Flower x={410} y={250} r={17} c="#E0283C" n={5} /><Dhol x={556} y={222} s={0.8} body="#C1121F" r={-8} />
</>

const Ugadi = () => <>
  <circle className="fa-glow" cx="330" cy="150" r="108" fill="#FFB400" opacity=".13" /><Toran x1={104} x2={614} bloom="#FFB400" />
  <g transform={at(330, 250)}>
    <path d="M-34-74H34C68-52 62 6 0 6S-68-52-34-74Z" fill="#D9962B" /><path d="M-22-68C-46-50-46-14-26-4-40-28-34-52-14-68Z" fill="#fff" opacity=".28" /><path d="M-52-34H52" stroke="#C1121F" strokeWidth="6" /><circle cy="-34" r="11" fill="#C1121F" /><circle cy="-34" r="5" fill="#FFD23F" /><rect x="-40" y="-84" width="80" height="12" rx="6" fill="#F0B94A" />
    <g className="fa-sway">{[-68, -40, -14, 14, 40, 68].map(a => <path key={a} d="M0 0C-13-20-10-50 0-66 10-50 13-20 0 0Z" fill={Math.abs(a) > 30 ? '#4C9A2A' : '#6CBF3A'} transform={`translate(0 -82) rotate(${a})`} />)}</g>
    <path d="M-27-98C-27-132-10-140 0-156 10-140 27-132 27-98 20-78-20-78-27-98Z" fill="#8A5A33" /><path d="M-13-112q13 8 26 0" stroke="#FFD23F" strokeWidth="4" fill="none" /><circle cy="-120" r="4" fill="#C1121F" />
  </g>
  <g transform={at(212, 252)}><ellipse cy="-26" rx="42" ry="11" fill="#7A4A1E" /><path d="M-44-28H44Q38 4 0 4T-44-28Z" fill="#D06C38" /><g fill="#9BD770"><circle cx="-14" cy="-28" r="6" /><circle cx="16" cy="-27" r="5" /></g><circle cx="2" cy="-24" r="5" fill="#FFD23F" /></g>
  {[[438, 238], [474, 246], [456, 214]].map(([x, y], i) => <g key={i} transform={at(x, y, 1, i * 16 - 10)}><path d="M-18 0C-20-20 0-28 14-16 26-4 14 14-2 14-12 14-18 8-18 0Z" fill={i === 2 ? '#FFB400' : '#8BC34A'} /><path d="M8-20q4-10 14-10-2 10-14 10Z" fill="#4C9A2A" /></g>)}
  <Flower x={282} y={258} r={12} c="#F25C54" /><Flower x={384} y={258} r={12} c="#fff" /><Diya x={540} y={250} s={0.85} d={0.6} />
</>

const Durga = () => <>
  <circle className="fa-glow" cx="336" cy="140" r="120" fill="#FFD23F" opacity=".13" />
  <g transform={at(336, 262)}>
    <path d="M-104 0V-122Q-104-216 0-240 104-216 104-122V0H76V-118Q76-190 0-208-76-190-76-118V0Z" fill="#D62828" /><path d="M-90 0V-120Q-90-204 0-224 90-204 90-120V0" fill="none" stroke="#FFD23F" strokeWidth="4" strokeDasharray="1 10" strokeLinecap="round" />
    <g fill="#FFD23F"><rect x="-4" y="-178" width="8" height="150" rx="3" /><path d="M0-206 8-184 4-176H-4L-8-184Z" /><path d="M-34-192Q-40-150 0-148 40-150 34-192L26-180Q28-160 0-160T-26-180Z" /></g><path d="M0-134Q22-128 30-138 26-116 0-122-22-116-26-138-18-128 0-134Z" fill="#fff" opacity=".9" />
    <g transform={at(0, -14)}>{[-72, -46, -22, 0, 22, 46, 72].map((a, i) => <path key={a} d="M0 0C-16-18-13-44 0-56 13-44 16-18 0 0Z" fill={i % 2 ? '#FF8FB8' : '#F25C8A'} transform={`rotate(${a})`} />)}</g>
  </g>
  {[176, 496].map((x, i) => <g key={x} transform={at(x, 256)}><Smoke x={0} y={-62} d={i} /><Flame x={0} y={-44} s={0.9} d={i} /><path d="M-30-46H30Q24-20 8-16L14 0H-14L-8-16Q-24-20-30-46Z" fill="#B4532A" /><path d="M-26-36H26" stroke="#FFD23F" strokeWidth="3" /></g>)}
  <Dhol x={576} y={216} s={0.95} body="#8C1C13" r={-10} />{Array.from({ length: 9 }, (_, i) => <g key={i} transform={at(536 + i * 9, 188 - i * 1.4, 1, i * 8 - 32)}><path className="fa-sway" style={wait(i * 0.3)} d="M0 0C-7-14-6-32 0-44 6-32 7-14 0 0Z" fill="#fff" /></g>)}
</>

const Bihu = () => <>
  <circle className="fa-glow" cx="452" cy="96" r="70" fill="#FFB347" opacity=".17" /><circle cx="452" cy="96" r="38" fill="#FFB347" />
  <path d="M60 214Q220 150 372 204T760 178V300H60Z" fill="#1F5A38" /><path d="M0 246Q200 206 400 236T760 222V300H0Z" fill="#2E8B57" />
  {Array.from({ length: 24 }, (_, i) => <g key={i} transform={at(110 + i * 25, 264 - (i % 3) * 6)}><path className="fa-sway" style={wait(i * 0.27)} d="M0 0Q-4-24-12-34M0 0V-42M0 0Q5-24 13-33" stroke={i % 2 ? '#B8D94A' : '#FFD23F'} strokeWidth="3" fill="none" strokeLinecap="round" /></g>)}
  <g transform={at(320, 134)}><g className="fa-spin">{ring(20).map((a, i) => <path key={a} d="M0 0-13-82Q0-90 13-82Z" fill={i % 2 ? '#F6E3C0' : '#EBCF98'} transform={`rotate(${a})`} />)}<circle r="84" fill="none" stroke="#C1121F" strokeWidth="5" />{ring(10).map(a => <path key={a} d="M0-74 9-58 0-42-9-58Z" fill="#C1121F" transform={`rotate(${a})`} />)}<circle r="27" fill="#C1121F" /><circle r="18" fill="#F6E3C0" /><circle r="8" fill="#2E8B57" /></g></g>
  <Dhol x={208} y={218} body="#A63D1E" r={-10} /><path d="M476 232Q520 236 548 196 560 172 588 178 572 194 568 214 544 262 478 250Z" fill="#2A1A12" stroke="#E2A93B" strokeWidth="3" />
</>

const Mosque = () => <g fill="#14503A">{[196, 476].map(x => <g key={x}><rect x={x - 11} y="96" width="22" height="170" /><rect x={x - 17} y="132" width="34" height="8" rx="3" fill="#1F6B4E" /><path d={`M${x - 14} 98Q${x} 58 ${x + 14} 98Z`} fill="#2E8B57" /><path d={`M${x} 76V60`} stroke="#FFD23F" strokeWidth="3" /></g>)}
  <path d="M262 170C250 118 312 100 336 66 360 100 422 118 410 170Z" fill="#2E8B57" /><path d="M336 70V48" stroke="#FFD23F" strokeWidth="4" /><circle cx="336" cy="46" r="5" fill="#FFD23F" /><path d="M230 192Q222 166 246 152 270 166 262 192ZM410 192Q402 166 426 152 450 166 442 192Z" fill="#247A56" /><rect x="222" y="168" width="228" height="100" />
  {[250, 293, 379, 422].map((x, i) => <path key={x} className="fa-warm" style={wait(i)} d={`M${x - 12} 268V214Q${x - 12} 200 ${x} 190 ${x + 12} 200 ${x + 12} 214V268Z`} fill="#FFD76B" />)}<path className="fa-warm" d="M314 268V206Q314 188 336 174 358 188 358 206V268Z" fill="#FFE59A" /></g>
const Fanous = ({ c }: { c: string }) => <><circle className="fa-glow" r="42" cy="30" fill="#FFD23F" opacity=".22" /><path d="M-13 10Q0-12 13 10Z" fill="#E2A93B" /><path d="M-15 10H15L20 44H-20Z" fill={c} /><path d="M-6 10H6L8 44H-8Z" fill="#FFF0B8" className="fa-warm" /><path d="M-20 44H20L12 56H-12Z" fill="#E2A93B" /><circle cy="60" r="4" fill="#E2A93B" /></>
const Eid = () => <>
  <Stars color="#FFE9A8" pts={SKY} />
  <g transform={at(560, 80)}><circle className="fa-glow" r="66" fill="#FFE9A8" opacity=".14" /><g className="fa-rock"><path d="M14-42A44 44 0 1 0 42 16 36 36 0 1 1 14-42Z" fill="#FFE08A" /></g><path className="fa-twinkle" d="M20-16 23.6-7 33-6.4 25.8-.4 28.2 9 20 3.8 11.8 9 14.2-.4 7-6.4 16.4-7Z" fill="#fff" /></g>
  <Mosque /><path d="M0 262Q200 246 380 258T760 250V300H0Z" fill="#0F3A2A" />
  <Swing x={150} len={48}><Fanous c="#C1440E" /></Swing><Swing x={258} len={14} d={0.9}><Fanous c="#2B7FB8" /></Swing><Swing x={424} len={16} d={1.7}><Fanous c="#8B3FA8" /></Swing>
</>

/* ---------------- Catalogue ---------------- */
type Drift = 'snow' | 'petal' | 'spark' | 'powder'
const SCENES: Record<string, { Art: () => ReactElement; bg: string; drift: Drift; colors: string[] }> = {
  christmas: { Art: Christmas, bg: '#0A140E', drift: 'snow', colors: ['#fff'] },
  diwali: { Art: Diwali, bg: '#17110A', drift: 'spark', colors: ['#FFD23F', '#FF9F1C', '#FFE9A8'] },
  holi: { Art: Holi, bg: '#14101A', drift: 'powder', colors: ['#FF4D9D', '#3DA5FF', '#FFD23F', '#7FB800'] },
  onam: { Art: Onam, bg: '#0F1A12', drift: 'petal', colors: ['#FFD23F', '#FF8A3D', '#FFF3D0'] },
  pongal: { Art: Pongal, bg: '#16120A', drift: 'spark', colors: ['#FFC83C', '#FFE9A8'] },
  ganesh: { Art: Ganesh, bg: '#1A0F0A', drift: 'petal', colors: ['#FF6B35', '#FFD23F', '#E0283C'] },
  ugadi: { Art: Ugadi, bg: '#0F160A', drift: 'petal', colors: ['#7FB800', '#FFB400', '#fff'] },
  durga: { Art: Durga, bg: '#1A0A0C', drift: 'petal', colors: ['#D62828', '#FFD23F', '#FF8FB8'] },
  bihu: { Art: Bihu, bg: '#0F140A', drift: 'petal', colors: ['#C1440E', '#FFD23F', '#F6A6C8'] },
  eid: { Art: Eid, bg: '#0A1410', drift: 'spark', colors: ['#FFE9A8', '#9BD770'] },
}

const Scene = ({ k, fit }: { k: string; fit: string }) => {
  const { Art } = SCENES[k]
  return <svg viewBox="0 -56 720 326" preserveAspectRatio={fit} focusable="false"><Art /></svg>
}

/** The scene behind the page title, plus snow, petals, sparks or powder drifting across the whole header. */
export function FestivalScene({ festivalKey, paused }: { festivalKey: string; paused: boolean }) {
  const s = SCENES[festivalKey]
  if (!s) return null
  return (
    <div className={'fa' + (paused ? ' paused' : '')} aria-hidden="true" data-festival={festivalKey}>
      <div className="fa-scene"><Scene k={festivalKey} fit="xMaxYMax meet" /></div>
      {Array.from({ length: 26 }, (_, i) => {
        const size = s.drift === 'snow' ? 3 + (i % 4) * 1.5 : s.drift === 'petal' ? 9 + (i % 3) * 2 : 3 + (i % 3) * 1.5
        return <i key={i} className={`fa-drift ${s.drift}`} style={{ left: `${(i * 37.7) % 100}%`, width: size, height: s.drift === 'petal' ? size * 0.6 : size, background: s.colors[i % s.colors.length], ...wait((i * 1.83) % 13, 9 + (i % 6)) }} />
      })}
    </div>
  )
}

/** A still thumbnail for the holidays page. It plays when pointed at. */
export function FestivalThumb({ festivalKey }: { festivalKey: string }) {
  const s = SCENES[festivalKey]
  return s ? <div className="fa-thumb" aria-hidden="true" onClick={e => e.currentTarget.classList.toggle('on')} style={{ background: s.bg }}><Scene k={festivalKey} fit="xMidYMax slice" /></div> : null
}
