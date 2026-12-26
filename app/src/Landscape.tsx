import { useEffect, useRef, type CSSProperties, type ReactElement, type ReactNode } from 'react'

/* The picture behind the page title on festival days: one low landscape per festival, in one colour family, drawn here as SVG.
   It moves a little: lights, smoke, leaves, water. Only transform and opacity move, it stops when paused, and it is still for
   people who ask their device for less motion. Everything stands around x = 790; the ground runs on to both sides. */
const wait = (s: number, d?: number): CSSProperties => ({ animationDelay: `${-s}s`, ...(d ? { animationDuration: `${d}s` } : {}) })
const at = (x: number, y: number, s = 1, r = 0) => `translate(${x} ${y})${s !== 1 ? ` scale(${s})` : ''}${r ? ` rotate(${r})` : ''}`
const ring = (n: number) => Array.from({ length: n }, (_, i) => (360 / n) * i)
/** Comes up into place when the page opens; `far` things move less when the pointer does. */
const Rise = ({ n = 0, far = 1, children }: { n?: number; far?: number; children: ReactNode }) => <g style={{ transform: `translateX(calc(var(--sway, 0) * ${far * -5}px))` }}><g className="land-up" style={{ animationDelay: `${n * 90}ms` }}>{children}</g></g>
const Hill = ({ d, c }: { d: string; c: string }) => <path d={`M-3000 260V84${d}H4400V260Z`} fill={c} />
const BACK = 'L0 84C180 58 330 70 520 62S820 40 1010 58 1250 76 1360 60'
const FLAT = 'L0 84C200 66 380 78 560 70S900 62 1060 70 1260 82 1360 70'
const FRONT = 'L0 98C220 86 420 94 620 90S940 88 1100 92 1290 98 1360 92'
const Stars = ({ c = '#fff', at: pts }: { c?: string; at: [number, number, number][] }) => <>{pts.map(([x, y, r], i) => <circle key={i} className="fa-twinkle" style={wait(i * .8, 3 + i % 3)} cx={x} cy={y} r={r} fill={c} />)}</>
const NIGHT: [number, number, number][] = [[566, 8, 1.2], [612, 26, 1], [668, -6, 1.4], [716, 16, 1], [842, -8, 1.3], [900, 18, 1.1], [952, 0, 1.4], [1002, 28, 1]]
const Smoke = ({ x, y, c, d = 0 }: { x: number; y: number; c: string; d?: number }) => <>{[0, 1, 2].map(i => <circle key={i} className="fa-smoke" style={wait(d + i * 1.5)} cx={x} cy={y} r="4.5" fill={c} opacity="0" />)}</>
const Diya = ({ x, y, s = 1, d = 0, c = '#E08A50' }: { x: number; y: number; s?: number; d?: number; c?: string }) => <g transform={at(x, y, s)}>
  <circle className="fa-glow" style={wait(d)} cy="-7" r="13" fill="#FFC766" opacity=".14" /><path d="M-8-2H8C7 4 4 5 0 5S-7 4-8-2Z" fill={c} />
  <path className="fa-flame" style={wait(d, .9 + (d % 1) * .5)} d="M0-3C-4-6-2.5-10 0-14 2.5-10 4-6 0-3Z" fill="#FFD98A" /></g>

const Pine = ({ x, y, s, a, b, d = 0 }: { x: number; y: number; s: number; a: string; b: string; d?: number }) => <g transform={at(x, y, s)}><g className="land-lean" style={wait(d)}>
  <path d="M0-64 13-42H-13ZM0-50 18-24H-18ZM0-33 24 0H-24Z" fill={a} /><path d="M0-64 13-42H0ZM0-50 18-24H0ZM0-33 24 0H0Z" fill={b} /></g></g>
const Christmas = () => <>
  <Stars at={NIGHT} />
  <Rise far={.4}><Hill d={BACK} c="#163026" />{([[560, 66, .62], [596, 64, .8], [905, 55, .7], [940, 57, .9], [972, 60, .6]] as const).map(([x, y, s], i) => <Pine key={x} x={x} y={y} s={s} a="#1D3F32" b="#1A392D" d={i * 1.3} />)}</Rise>
  <Rise n={1}><Hill d="L0 100C220 76 420 92 620 82S940 74 1100 88 1290 96 1360 88" c="#1C3C30" />
    <Smoke x={862} y={36} c="#BFD0C7" />
    <g transform={at(836, 86)}><path d="M22-46h9v16h-9z" fill="#2B5A48" /><path d="M-28-24H34V2H-28Z" fill="#2B5A48" /><path d="M-36-22 3-48 42-22Z" fill="#37705A" /><path className="fa-warm" d="M-18-16h13v11h-13zM12-16h13v11H12z" fill="#FFD98A" /></g>
    <Pine x={690} y={86} s={.78} a="#2B5A48" b="#255040" d={2} /><Pine x={748} y={88} s={1.12} a="#37705A" b="#2F624E" />
    {[[737, 76], [752, 66], [762, 80], [743, 54], [753, 44]].map(([x, y], i) => <circle key={x} className="fa-twinkle" style={wait(i * .5, 2.2)} cx={x} cy={y} r="1.8" fill="#FFD98A" />)}
    <g transform={at(748, 14)}><circle className="fa-glow" r="16" fill="#FFD98A" opacity=".16" /><path className="fa-twinkle" style={wait(0, 3.6)} d="M0-9 2.7-3 9-2.6 4.2 1.6 5.7 8 0 4.6-5.7 8-4.2 1.6-9-2.6-2.7-3Z" fill="#FFD98A" /></g></Rise>
</>

const Cane = ({ x, l, r, d }: { x: number; l: number; r: number; d: number }) => <g transform={at(x, 98, 1, r)}><g className="fa-sway" style={wait(d)}>
  {([[l - 26, 1, 13, 17], [l - 20, -1, 13, 17], [l - 10, 1, 12, 20], [l - 5, -1, 11, 20], [l, 1, 6, 22], [l, -1, 3, 25]] as const).map(([h, k, w, t], i) => <path key={i} d={`M0-${h}Q${k * 5}-${h + 9} ${k * w}-${h + t}`} fill="none" stroke="#8E9A45" strokeWidth="2.8" strokeLinecap="round" />)}
  <path d={`M0 0V-${l}`} stroke="#B9784A" strokeWidth="5" />{Array.from({ length: Math.floor((l - 9) / 10) + 1 }, (_, i) => <path key={i} d={`M-2.5-${9 + i * 10}H2.5`} stroke="#6B3520" strokeWidth="1.8" />)}</g></g>
const Pongal = () => <>
  <Rise far={.3}><circle className="fa-glow" cx="790" cy="58" r="66" fill="#F6B95A" opacity=".12" /><circle cx="790" cy="58" r="50" fill="#F6B95A" /></Rise>
  <Rise n={1} far={.6}><Hill d={FLAT} c="#54281A" />{([[694, 52, -6], [709, 60, -1], [724, 50, 4], [856, 50, -4], [871, 60, 1], [886, 52, 6]] as const).map(([x, l, r], i) => <Cane key={x} x={x} l={l} r={r} d={i * .7} />)}</Rise>
  <Rise n={2}><Hill d={FRONT} c="#6B3520" /><Smoke x={786} y={36} c="#fff" /><Smoke x={798} y={34} c="#fff" d={.7} />
    <g transform={at(790, 98)}><path d="M-19-34H19C36-25 34 1 0 1S-36-25-19-34Z" fill="#C9652F" /><path d="M-21-42H21L18-33H-18Z" fill="#E2824A" />
      <path className="fa-boil" d="M-18-41C-23-52-11-57-6-52-3-60 9-59 10-52 19-55 23-45 18-41 21-38 19-31 15-32S11-41 6-41Z" fill="#FFF1DA" /><path d="M-28-17Q0-7 28-17" fill="none" stroke="#FFF1DA" strokeWidth="2.5" /></g></Rise>
</>

const LIT = '#FFC766'
const House = ({ x, w, h, c, win = [] }: { x: number; w: number; h: number; c: string; win?: [number, number][] }) => <g transform={at(x, 86)}><path d={`M0 0V-${h}H${w}V0Z`} fill={c} /><path d={`M-4-${h}H${w + 4}V-${h + 5}H-4Z`} fill={c} />
  {win.map(([a, b], i) => <path key={i} className="fa-warm" style={wait(x % 5 + i * 1.7, 4 + i)} d={`M${a}-${b}h8v11h-8z`} fill={LIT} />)}</g>
const Temple = ({ x, s, c, c2, door }: { x: number; s: number; c: string; c2: string; door?: boolean }) => <g transform={at(x, 86, s)}>
  <path d="M-34 0V-18H34V0ZM-28-18-25-30H25L28-18ZM-22-30-19-41H19L22-30ZM-16-41-13-51H13L16-41ZM-9-51C-9-60 9-60 9-51Z" fill={c} /><path d="M-28-18H28V-20H-28ZM-22-30H22V-32H-22ZM-16-41H16V-43H-16Z" fill={c2} /><path d="M-1-57V-65H1V-57Z" fill={LIT} />
  {door && <path className="fa-warm" d="M-7 0V-9Q0-17 7-9V0Z" fill={LIT} />}</g>
const Spark = ({ x, y, s, d }: { x: number; y: number; s: number; d: number }) => <g transform={at(x, y, s)}><g className="fa-burst" style={wait(d, 6)}>{ring(12).map((a, i) => <path key={a} transform={`rotate(${a})`} d={`M0-9V${i % 2 ? -17 : -22}`} stroke={i % 2 ? '#A99BEA' : LIT} strokeWidth="2" strokeLinecap="round" />)}</g></g>
const Diwali = () => <>
  <Stars at={NIGHT} c="#CDC6EC" /><Spark x={690} y={26} s={.8} d={0} /><Spark x={884} y={2} s={1.1} d={2.2} /><Spark x={948} y={22} s={.7} d={4.1} />
  <Rise far={.4}><Temple x={596} s={.7} c="#292155" c2="#312866" /><House x={536} w={34} h={20} c="#292155" /><Temple x={974} s={.62} c="#292155" c2="#312866" /><House x={908} w={34} h={26} c="#292155" /></Rise>
  <Rise n={1}><House x={652} w={44} h={30} c="#3A3072" win={[[9, 24], [27, 24]]} /><House x={706} w={34} h={20} c="#443986" win={[[13, 16]]} /><Temple x={784} s={1.08} c="#4E4192" c2="#6353B0" door /><House x={828} w={34} h={20} c="#443986" win={[[13, 16]]} /><House x={872} w={44} h={30} c="#3A3072" win={[[9, 24], [27, 24]]} />
    <path d="M-3000 86H4400V260H-3000Z" fill="#2A2259" />{[664, 704, 744, 784, 824, 864, 904].map((x, i) => <Diya key={x} x={x} y={102} d={i * .37} />)}</Rise>
</>

const Bowl = ({ x, y, s, c, d }: { x: number; y: number; s: number; c: string; d: number }) => <g transform={at(x, y, s)}>
  <g className="fa-puff" style={wait(d, 6)}><circle cx="-10" cy="-44" r="11" fill={c} opacity=".3" /><circle cx="6" cy="-54" r="15" fill={c} opacity=".3" /><circle cx="18" cy="-41" r="9" fill={c} opacity=".3" />{[[-22, -58], [24, -62], [2, -76], [-8, -68]].map(([a, b]) => <circle key={a} cx={a} cy={b} r="1.7" fill={c} />)}</g>
  <path d="M-19-22Q0-46 19-22Z" fill={c} /><path d="M-24-22H24C24-6 12 0 0 0S-24-6-24-22Z" fill="#7A3A80" /><path d="M-24-22H24V-18H-24Z" fill="#96509B" /></g>
const Holi = () => <>
  <Rise far={.4}><Hill d={BACK} c="#421B48" /></Rise>
  <Rise n={1}><Hill d={FRONT} c="#54265A" /><Bowl x={694} y={98} s={.8} c="#FFC766" d={0} /><Bowl x={756} y={100} s={1.05} c="#FF8CC6" d={1.6} /><Bowl x={828} y={100} s={1.05} c="#B99CFF" d={3} /><Bowl x={890} y={98} s={.8} c="#8FD8C4" d={4.3} /></Rise>
</>

const Palm = ({ x, y, s, d, c = '#1F5A54' }: { x: number; y: number; s: number; d: number; c?: string }) => <g transform={at(x, y, s)}><path d="M-3 0Q5-34 0-66L3-66Q10-32 4 0Z" fill={c} />
  <g transform={at(1, -66)}><g className="land-lean" style={wait(d)}>{[-168, -140, -100, -62, -28, 0].map(a => <path key={a} transform={`rotate(${a})`} d="M0 0Q15-10 32 5 15-1 0 0Z" fill={c} />)}</g></g></g>
const wave = (y: number) => `M-3080 ${y}${'q20-5 40 0t40 0'.repeat(96)}V260H-3080Z`
const Onam = () => <>
  <Rise far={.3}><circle className="fa-glow" cx="850" cy="50" r="42" fill="#FFCF70" opacity=".12" /><circle cx="850" cy="50" r="28" fill="#FFCF70" /></Rise>
  <Rise far={.5}><Hill d={BACK} c="#12393A" /><Palm x={602} y={68} s={.75} d={0} /><Palm x={634} y={68} s={.8} d={1.2} /><Palm x={946} y={62} s={.82} d={.6} /><Palm x={980} y={66} s={.7} d={2} /></Rise>
  <Rise n={1}><path className="fa-wave" d={wave(80)} fill="#17494B" />
    <g className="fa-boat"><path d="M660 78Q760 96 878 82 908 76 916 40 926 56 918 74 906 96 866 98H716Q676 94 660 78Z" fill="#8A5433" /><path d="M660 78Q760 96 878 82 908 76 916 40" stroke="#FFCF70" strokeWidth="2.2" fill="none" />
      {Array.from({ length: 7 }, (_, i) => <g key={i} transform={at(712 + i * 22, 84)}><circle cy="-18" r="3.8" fill="#C99569" /><path d="M-5 2Q-5-13 0-13T5 2Z" fill="#F3E6CC" /><path className="fa-row" d="M1-7-8 16" stroke="#E0B06A" strokeWidth="1.8" strokeLinecap="round" /></g>)}</g>
    <path className="fa-wave" style={wait(4, 7)} d={wave(96)} fill="#1E5B5C" /></Rise>
</>

const Modak = ({ x, y }: { x: number; y: number }) => <g transform={at(x, y)}><path d="M0-20C3-14 13-11 12-3 11 2-11 2-12-3-13-11-3-14 0-20Z" fill="#FFF1D6" /><path d="M0-18C-2-11-7-7-7-1M0-18V0M0-18C2-11 7-7 7-1" stroke="#DDB67C" strokeWidth="1.2" fill="none" /></g>
const Bell = ({ x, y, d }: { x: number; y: number; d: number }) => <g transform={at(x, 2)}><g className="fa-swing" style={wait(d)}><path d={`M0 0V${y}`} stroke="#E2A93B" strokeOpacity=".5" strokeWidth="1.2" /><g transform={at(0, y)}><path d="M0 0C9 1 9 12 13 18H-13C-9 12-9 1 0 0Z" fill="#E2A93B" /><path d="M-14 17H14V20H-14Z" fill="#B87F22" /><circle cy="23" r="2.8" fill="#B87F22" /></g></g></g>
const Ganesh = () => <>
  <Rise far={.3}><g transform={at(790, 62)}><circle className="fa-glow" r="62" fill="#FFBD66" opacity=".1" /><g className="fa-spin">{ring(20).map((a, i) => <path key={a} d={`M-3-43 0-${i % 2 ? 53 : 60} 3-43Z`} fill={i % 2 ? '#8A3A22' : '#B4562E'} transform={`rotate(${a})`} />)}</g><circle r="40" fill="#5A231A" /><circle r="40" fill="none" stroke="#B4562E" strokeWidth="2" /></g></Rise>
  <Rise far={.5}><Hill d={FLAT} c="#50201A" /></Rise>
  <Bell x={700} y={12} d={0} /><Bell x={880} y={12} d={1.4} />
  <Rise n={1}><Hill d={FRONT} c="#652C20" /><path d="M744 78H836Q828 94 812 95H768Q752 94 744 78Z" fill="#E2A93B" /><path d="M772 94H808L814 101H766Z" fill="#B87F22" />
    <Modak x={766} y={79} /><Modak x={790} y={79} /><Modak x={814} y={79} /><Modak x={778} y={63} /><Modak x={802} y={63} /><Modak x={790} y={47} /><Diya x={700} y={98} s={1.3} /><Diya x={880} y={98} s={1.3} d={.6} /></Rise>
</>

const Ugadi = () => <>
  <Rise far={.3}><circle className="fa-glow" cx="790" cy="56" r="60" fill="#D8E58A" opacity=".08" /><circle cx="790" cy="56" r="46" fill="#2A3F1C" /></Rise>
  <Rise far={.5}><Hill d={FLAT} c="#263A19" /></Rise>
  {Array.from({ length: 13 }, (_, i) => { const x = 646 + i * 24, y = 3 + Math.abs(i - 6) * 1.2; return i > 3 && i < 9 ? null : <g key={i} transform={at(x, y)}><g className="fa-swing" style={wait(i * .35)}><path d="M0 0C-8 9-6 22 0 33 6 22 8 9 0 0Z" fill={i % 2 ? '#7E9B3C' : '#658531'} /></g><circle r="4.5" fill="#F0B84A" /></g> })}
  <Rise n={1}><Hill d={FRONT} c="#314A20" />
    <g transform={at(790, 99)}><path d="M-16-36H16C34-24 30 0 0 0S-34-24-16-36Z" fill="#C98A33" /><path d="M-25-18H25" stroke="#8E3A2A" strokeWidth="3" /><circle cy="-18" r="5" fill="#8E3A2A" /><path d="M-19-41H19V-35H-19Z" fill="#E0A94A" />
      {[-66, -38, -13, 13, 38, 66].map((a, i) => <g key={a} transform={`translate(0 -40) rotate(${a})`}><path className="fa-sway" style={wait(i * .5)} d="M0 0C-7-10-5-25 0-33 5-25 7-10 0 0Z" fill={Math.abs(a) > 30 ? '#658531' : '#8FAE48'} /></g>)}<path d="M-13-47C-13-64-5-68 0-76 5-68 13-64 13-47 10-38-10-38-13-47Z" fill="#8A5A33" /></g>
    {[[716, 96], [735, 98], [848, 98], [868, 96]].map(([x, y], i) => <path key={x} transform={at(x, y, 1, i * 12 - 18)} d="M-10 0C-11-12 0-16 8-9 15-2 8 8-1 8-7 8-10 4-10 0Z" fill={i % 2 ? '#F0B84A' : '#8FAE48'} />)}<Diya x={672} y={98} s={1.2} /><Diya x={912} y={98} s={1.2} d={.7} /></Rise>
</>

const Durga = () => <>
  <Rise far={.3}><circle className="fa-glow" cx="790" cy="52" r="64" fill="#FFC2A6" opacity=".08" /><path d="M736 100V48Q736 4 790-10 844 4 844 48V100Z" fill="#591A2B" /><path d="M744 100V49Q744 12 790-1 836 12 836 49V100" fill="none" stroke="#B4485A" strokeWidth="2" strokeDasharray="1 6" strokeLinecap="round" /></Rise>
  <Rise far={.5}><Hill d={FLAT} c="#4C1525" /></Rise>
  <Rise n={1}><Hill d={FRONT} c="#631D31" />
    <g transform={at(790, 92)} fill="#F2B968"><path d="M-1.8-70H1.800V0H-1.800Z" /><path d="M0-92 5-80 2-72H-2L-5-80Z" /><path d="M-18-86Q-22-62 0-60 22-62 18-86L13-80Q14-67 0-67T-13-80Z" /></g>
    <g transform={at(790, 99)}>{[-74, -48, -24, 24, 48, 74, 0].map((a, i) => <path key={a} d="M0 0C-9-10-7-25 0-32 7-25 9-10 0 0Z" fill={i === 6 ? '#FFC2A6' : i % 2 ? '#E98A8F' : '#D66A78'} transform={`rotate(${a})`} />)}</g>
    {[702, 878].map((x, i) => <g key={x} transform={at(x, 99)}><Smoke x={0} y={-34} c="#FFC2A6" d={i} /><g transform={at(0, -20)}><path className="fa-flame" style={wait(i * .4)} d="M0 0C-6-5-4-12 0-18 4-12 6-5 0 0Z" fill="#FFC766" /></g><path d="M-14-22H14Q11-10 4-8L7 0H-7L-4-8Q-11-10-14-22Z" fill="#B4562E" /></g>)}</Rise>
</>

const Bihu = () => <>
  <Rise far={.3}><circle className="fa-glow" cx="872" cy="42" r="42" fill="#F0CF77" opacity=".11" /><circle cx="872" cy="42" r="26" fill="#F0CF77" /></Rise>
  <Rise far={.5}><Hill d={BACK} c="#1C3A20" /></Rise>
  <Rise n={1}><Hill d={FLAT} c="#25492A" />{Array.from({ length: 26 }, (_, i) => <g key={i} transform={at(570 + i * 17, 88 + (i % 3) * 5)}><path className="fa-sway" style={wait(i * .31)} d="M0 0Q-2-13-7-19M0 0V-24M0 0Q3-13 8-19" stroke={i % 2 ? '#8FAE48' : '#D9B85A'} strokeWidth="2" fill="none" strokeLinecap="round" /></g>)}</Rise>
  <Rise n={2}><Hill d={FRONT} c="#2F5A34" />
    <g transform={at(764, 62)}><path d="M-46 14Q-22 4-8-24 0-32 8-24 22 4 46 14 0 26-46 14Z" fill="#E8D3A2" /><path d="M-27 6Q0 17 27 6M-16-7Q0 0 16-7" stroke="#B4482E" strokeWidth="3" fill="none" /><path d="M-8-24Q0-32 8-24 0-18-8-24Z" fill="#B4482E" /></g>
    <g transform={at(838, 84, 1, -8)}><g className="fa-beat"><path d="M-24-13C-10-19 10-19 24-13V13C10 19-10 19-24 13Z" fill="#A6502F" /><path d="M-20-14-10 16 0-17 10 16 20-14" fill="none" stroke="#E8D3A2" strokeWidth="1.6" strokeLinejoin="round" /><ellipse cx="-24" rx="5" ry="13.5" fill="#E8D3A2" /><ellipse cx="24" rx="5" ry="13.5" fill="#CDB37C" /></g></g></Rise>
</>

const Lantern = ({ x, y, d }: { x: number; y: number; d: number }) => <g transform={at(x, 2)}><g className="fa-swing" style={wait(d)}><path d={`M0 0V${y}`} stroke="#FFE09A" strokeOpacity=".4" strokeWidth="1.2" /><g transform={at(0, y)}><circle className="fa-glow" cy="12" r="19" fill="#FFE09A" opacity=".14" /><path d="M-7 4Q0-7 7 4Z" fill="#C99A4A" /><path className="fa-warm" d="M-8 4H8L10 20H-10Z" fill="#FFE09A" /><path d="M-10 20H10L6 25H-6Z" fill="#C99A4A" /></g></g></g>
const Eid = () => <>
  <Stars at={NIGHT} c="#CFE3EC" />
  <Rise far={.3}><g transform={at(914, 18)}><circle className="fa-glow" r="32" fill="#FFE09A" opacity=".1" /><path className="fa-rock" d="M7-20A21 21 0 1 0 20 8 17 17 0 1 1 7-20Z" fill="#FFE09A" /></g></Rise>
  <Rise far={.5}><Hill d={FLAT} c="#11303F" /></Rise>
  <Rise n={1}>{[716, 852].map(x => <g key={x}><path d={`M${x - 5} 100V22H${x + 5}V100Z`} fill="#1F4D60" /><path d={`M${x - 8} 36H${x + 8}V40H${x - 8}ZM${x - 7} 23Q${x} 3 ${x + 7} 23Z`} fill="#2B6378" /><path d={`M${x} 13V6`} stroke="#FFE09A" strokeWidth="1.6" /></g>)}
    <path d="M751 56C745 32 774 24 784 8 794 24 823 32 817 56Z" fill="#2F6B81" /><path d="M784 10V0" stroke="#FFE09A" strokeWidth="2" /><path d="M733 66Q729 54 741 47 753 54 749 66ZM819 66Q815 54 827 47 839 54 835 66Z" fill="#285D72" /><path d="M728 55H840V104H728Z" fill="#23566A" />
    {[741, 762, 806, 827].map((x, i) => <path key={x} className="fa-warm" style={wait(i, 4 + i % 2)} d={`M${x - 5} 100V77Q${x - 5} 70 ${x} 65 ${x + 5} 70 ${x + 5} 77V100Z`} fill="#FFE09A" />)}<path className="fa-warm" d="M774 100V76Q774 66 784 59 794 66 794 76V100Z" fill="#FFE8B4" />
    <Hill d={FRONT} c="#173C4D" /></Rise>
  <Lantern x={636} y={34} d={0} /><Lantern x={672} y={16} d={1.2} /><Lantern x={972} y={28} d={2} />
</>

const SCENES: Record<string, () => ReactElement> = { christmas: Christmas, pongal: Pongal, diwali: Diwali, holi: Holi, onam: Onam, ganesh: Ganesh, ugadi: Ugadi, durga: Durga, bihu: Bihu, eid: Eid }

export function Landscape({ festival, paused }: { festival: string; paused: boolean }) {
  const box = useRef<HTMLDivElement>(null)
  // Near things follow the pointer a little more than far ones, which gives the picture depth.
  useEffect(() => {
    const el = box.current, hdr = el?.parentElement
    if (!el || !hdr || paused || !matchMedia('(hover: hover) and (prefers-reduced-motion: no-preference)').matches) return
    let frame = 0
    const move = (e: PointerEvent) => { cancelAnimationFrame(frame); frame = requestAnimationFrame(() => el.style.setProperty('--sway', String(Math.round((e.clientX / innerWidth - .5) * 200) / 100))) }
    const rest = () => { cancelAnimationFrame(frame); el.style.setProperty('--sway', '0') }
    hdr.addEventListener('pointermove', move); hdr.addEventListener('pointerleave', rest)
    return () => { cancelAnimationFrame(frame); hdr.removeEventListener('pointermove', move); hdr.removeEventListener('pointerleave', rest) }
  }, [paused])
  const Art = SCENES[festival]
  return Art ? <div ref={box} className={'fa land' + (paused ? ' paused' : '')} aria-hidden="true" data-festival={festival}><svg width="1360" height="110" viewBox="0 0 1360 110" focusable="false"><Art /></svg></div> : null
}
