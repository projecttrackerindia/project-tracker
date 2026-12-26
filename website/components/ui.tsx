import Image from 'next/image'
import Link from 'next/link'
import type { ReactNode } from 'react'
import { mailSupport, SITE } from '@/lib/site'

const P: Record<string, ReactNode> = {
  list: <path d="M5 7h14M5 12h9M5 17h5" />,
  shield: <path d="M12 3 5 6v5c0 4.5 3 8.5 7 10 4-1.5 7-5.5 7-10V6z" />,
  lock: <><rect x="5" y="10.5" width="14" height="10" rx="2.5" /><path d="M8 10.5V8a4 4 0 0 1 8 0v2.5" /></>,
  eye: <><path d="M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12z" /><path d="M3 3l18 18" /></>,
  pin: <><path d="M12 21s-7-6.5-7-12a7 7 0 0 1 14 0c0 5.5-7 12-7 12z" /><circle cx="12" cy="9" r="2.5" /></>,
  clock: <><circle cx="12" cy="12" r="8.5" /><path d="M12 7.5V12l3 2" /></>,
  chat: <path d="M5 5h14a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2h-8l-5 4v-4H5a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2z" />,
  mail: <><rect x="3" y="5" width="18" height="14" rx="3" /><path d="m4 7 8 6 8-6" /></>,
  calendar: <><rect x="3.5" y="5" width="17" height="15" rx="3" /><path d="M3.5 10h17M8 3v4M16 3v4" /></>,
  rupee: <path d="M7 5h10M7 9h10M7 5c5 0 7 2 7 4s-2 4-7 4l7 7" />,
  whatsapp: <><path d="M4 20l1.3-4A8 8 0 1 1 8 18.7z" /><path d="M9 9.5c.5 2 2 3.5 4 4l1-1 2 1-.5 1.5c-3 .5-7-3.5-6.5-6.5L10.5 8l1 2z" /></>,
  sun: <><circle cx="12" cy="12" r="4" /><path d="M12 2v2M12 20v2M2 12h2M20 12h2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4" /></>,
  check: <path d="m5 12.5 4.5 4.5L19 7.5" />,
  arrow: <path d="M5 12h14m-5-5 5 5-5 5" />,
  users: <><circle cx="9" cy="8" r="3.5" /><path d="M2.5 20c1-3.5 3.5-5.5 6.5-5.5s5.5 2 6.5 5.5" /><path d="M16 4.5a3.5 3.5 0 0 1 0 7M18 14.5c2 .6 3.3 2.5 3.8 5.5" /></>,
  key: <><circle cx="8" cy="15" r="4" /><path d="m11 12 9-9M17 6l3 3" /></>,
  download: <path d="M12 4v11m-5-5 5 5 5-5M5 20h14" />,
  report: <path d="M5 19V10M12 19V5M19 19v-7" />,
}
export function Icon({ name, size = 20 }: { name: string; size?: number }) {
  return <svg width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">{P[name]}</svg>
}

export function Brand() {
  return <Link href="/" className="brand" aria-label="Project Tracker home"><Logo /><span>Project Tracker</span></Link>
}

export function Header({ current }: { current?: 'features' | 'pricing' | 'security' }) {
  return (
    <header className="top">
      <a href="#main" className="skip">Skip to content</a>
      <div className="wrap">
        <Brand />
        <nav aria-label="Main">
          <Link href="/#features" aria-current={current === 'features' ? 'page' : undefined}>Features</Link>
          <Link href="/pricing/" aria-current={current === 'pricing' ? 'page' : undefined}>Pricing</Link>
          <Link href="/security/" aria-current={current === 'security' ? 'page' : undefined}>Security</Link>
        </nav>
        <div className="right">
          <a className="signin" href={SITE.signIn}>Sign in</a>
          <a className="btn btn-light btn-sm" href={SITE.signUp}>Start free</a>
        </div>
      </div>
    </header>
  )
}

export function Footer() {
  const year = new Date().getFullYear()
  return (
    <footer>
      <div className="wrap">
        <div className="cols">
          <div style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
            <Brand />
            <p className="muted small" style={{ maxWidth: 320 }}>Projects, fair timesheets, team chat and a weekly report, for Indian teams. Your data is stored in India.</p>
            <a href={`mailto:${SITE.supportEmail}`} className="small" style={{ fontWeight: 600 }}>{SITE.supportEmail}</a>
          </div>
          <div><h4>Product</h4><ul><li><Link href="/#features">Features</Link></li><li><Link href="/pricing/">Pricing</Link></li><li><Link href="/security/">Security</Link></li><li><a href={SITE.signIn}>Sign in</a></li></ul></div>
          <div><h4>Contact</h4><ul><li><a href={mailSupport('Billing details')}>Billing and plans</a></li><li><a href={mailSupport('Help')}>Help and support</a></li><li><a href={`mailto:${SITE.supportEmail}`}>{SITE.supportEmail}</a></li></ul></div>
          <div><h4>Legal</h4><ul><li><a href={SITE.privacy}>Privacy policy</a></li><li><a href={SITE.terms}>Terms</a></li><li><Link href="/security/#dpdp">DPDP Act</Link></li></ul></div>
        </div>
        <div className="legal"><span>© {year} Project Tracker. Made in India.</span><span>Prices in INR, plus 18% GST.</span></div>
      </div>
    </footer>
  )
}

export function Browser({ src, alt, url = 'Project Tracker', light, priority }: { src: string; alt: string; url?: string; light?: boolean; priority?: boolean }) {
  return (
    <div className={'frame' + (light ? ' light' : '')}>
      <div className="bar" aria-hidden="true"><i /><i /><i /><span><Icon name="lock" size={12} />{url}</span></div>
      <Image src={src} alt={alt} width={1800} height={1125} priority={priority} sizes="(max-width: 1080px) 100vw, 1180px" />
    </div>
  )
}

export function BrowserFrame({ children, url = 'Project Tracker' }: { children: ReactNode; url?: string }) {
  return (
    <div className="frame">
      <div className="bar" aria-hidden="true"><i /><i /><i /><span><Icon name="lock" size={12} />{url}</span></div>
      <div className="film">{children}</div>
    </div>
  )
}

export function Phone({ src, alt }: { src: string; alt: string }) {
  return <div className="phone"><Image src={src} alt={alt} width={900} height={1948} sizes="(max-width: 760px) 45vw, 300px" /></div>
}

export function Ticks({ items, dark }: { items: ReactNode[]; dark?: boolean }) {
  return <ul className={'ticks' + (dark ? ' dark' : '')}>{items.map((t, i) => <li key={i}>{t}</li>)}</ul>
}

export function Faq({ items }: { items: [string, ReactNode][] }) {
  return <div className="faq">{items.map(([q, a]) => <details key={q}><summary>{q}</summary><p>{a}</p></details>)}</div>
}

export function Cta() {
  return (
    <section className="block" style={{ paddingTop: 0 }}>
      <div className="cta">
        <h2>See your whole team's week in one place.</h2>
        <p style={{ fontSize: 19, maxWidth: 560 }}>Free for up to 5 people. Upgrade inside the app when you grow. Questions? Write to <a href={mailSupport('Billing details')}><b>{SITE.supportEmail}</b></a>.</p>
        <div style={{ display: 'flex', gap: 12, flexWrap: 'wrap', justifyContent: 'center' }}>
          <a className="btn btn-dark" href={SITE.signUp}>Start free <Icon name="arrow" /></a>
          <a className="btn btn-ghost" href={mailSupport('Project Tracker demo')}>Contact support</a>
        </div>
      </div>
    </section>
  )
}

export function Logo({ size = 34 }: { size?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 64 64" aria-hidden="true" style={{ flex: 'none', display: 'block' }}>
      <defs><linearGradient id="pt-logo-g" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stopColor="#7B4FE8" /><stop offset="1" stopColor="#B78CF7" /></linearGradient></defs>
      <rect width="64" height="64" rx="16" fill="url(#pt-logo-g)" />
      <path d="M19 33.5l9 8.5 16-18" fill="none" stroke="#fff" strokeWidth="6.4" strokeLinecap="round" strokeLinejoin="round" />
      <circle cx="44.6" cy="23.2" r="4.6" fill="#fff" />
    </svg>
  )
}
