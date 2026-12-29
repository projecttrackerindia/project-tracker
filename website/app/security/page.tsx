import type { Metadata } from 'next'
import { Cta, Faq, Footer, Header, Icon, Ticks } from '@/components/ui'
import { SITE } from '@/lib/site'

export const metadata: Metadata = {
  title: 'Security and privacy',
  description: 'Hosted in India, a separate encryption key for each company, post-quantum TLS, and DPDP Act rights built in. No screen or keystroke tracking.',
  alternates: { canonical: '/security/' },
}

const LAYERS: [string, string, string, string][] = [
  ['Your browser to our servers', 'TLS 1.3 with hybrid post-quantum key exchange (X25519 + ML-KEM-768), for browsers that support it', 'Quantum-safe', 'mint'],
  ['Password-locked files', 'AES-256-GCM in the sender\'s browser. We never receive the password and cannot open the file', 'Quantum-safe', 'mint'],
  ['Messages, files, comments, leave reasons', 'AES-256-GCM with a separate key for each company, bound to that company', 'Quantum-safe', 'mint'],
  ['Company encryption keys', 'Locked by a master key (AES-256) that never leaves Google Cloud KMS and gets a new version every 90 days', 'Quantum-safe', 'mint'],
  ['Database and backups', 'AES-256 encryption of the disks and the backup storage by Google Cloud. A backup every 6 hours, kept in India for 30 days', 'Quantum-safe', 'mint'],
  ['Sign-in sessions', 'One-time email codes, 15-minute tokens signed with HMAC-SHA-512, refresh tokens that rotate on every use', 'Quantum-safe', 'mint'],
  ['Website certificate', 'A classical signature, the only kind browsers accept today. Breaking it later would not open recorded traffic.', 'Upgrading when available', 'yellow'],
]

export default function Security() {
  return (
    <>
      <Header current="security" />
      <main id="main">
        <section className="page-hero">
          <div className="wrap">
            <span className="eyebrow"><i />Security and privacy</span>
            <h1 style={{ marginTop: 22 }}>Your team&apos;s data, protected like it&apos;s ours.</h1>
            <p>Hosted in India. Messages, files and comments encrypted with a key only your company uses. Connections built to stay private even against future quantum computers. And no tracking of screens or keystrokes, ever.</p>
          </div>
        </section>

        <section className="block" style={{ paddingTop: 72 }}>
          <div className="wrap promise" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(240px, 1fr))' }}>
            {[
              ['pin', 'Stored in India', 'Your database, files, backups and encryption keys are stored in India. The assistant sends what it needs for an answer outside India, and is off until you turn it on.', 'lavender'],
              ['users', 'Walled off per company', 'Every query our server makes is limited to your company, whatever the screen asks for, and automated tests check it.', 'mint'],
              ['eye', 'No surveillance', 'No screenshots, keystrokes, app tracking or location. Hours come only from the timer or what people type.', 'yellow'],
              ['key', 'No passwords to steal', 'Sign in with a one-time code by email. Codes lock after 5 wrong tries and expire in 10 minutes.', 'pink'],
            ].map(([i, t, d, c]) => (
              <div key={t} className={c} style={{ border: 0, color: 'var(--ink)' }}><span className="ico" style={{ background: '#fff', color: 'var(--ink)' }}><Icon name={i} /></span><h3>{t}</h3><p style={{ color: 'var(--ink)' }}>{d}</p></div>
            ))}
          </div>
        </section>

        <section className="block" style={{ paddingTop: 24 }}>
          <div className="wrap">
            <div className="head">
              <span className="kicker">Quantum-safe, explained honestly</span>
              <h2>What “quantum-safe” means here</h2>
              <p>Large quantum computers could one day break the maths that protects most internet traffic today. Someone could record encrypted traffic now and decrypt it later. We use <b>post-quantum cryptography</b>, the new algorithms standardised by NIST in 2024, so traffic from browsers that support it stays private even if it is recorded today. (This isn&apos;t &ldquo;quantum key distribution&rdquo;, which needs special fibre hardware and can&apos;t be used by websites.)</p>
            </div>
            <div className="layers">
              {LAYERS.map(([what, how, status, tone]) => (
                <div key={what} className="layer"><b>{what}</b><span className="muted">{how}</span><span className={`pill ${tone}`}>{status}</span></div>
              ))}
            </div>
          </div>
        </section>

        <section className="block" id="dpdp" style={{ paddingTop: 24 }}>
          <div className="dark-band">
            <div className="wrap feature" style={{ padding: 0 }}>
              <div className="copy">
                <span className="kicker">India&apos;s DPDP Act, 2023</span>
                <h3 style={{ color: '#fff' }}>Rights your people can use themselves.</h3>
                <p style={{ color: 'var(--muted-dark)' }}>Your company is the Data Fiduciary and we act as its Data Processor. The rights the Act gives your employees are buttons in the product, not emails to a lawyer.</p>
              </div>
              <Ticks dark items={[
                'Clear notice and recorded consent at sign-up',
                'Download all your data in one click',
                'Correct your details in your profile',
                'Ask for your account to be deleted; done 7 days after your workspace owner approves',
                'Old data deleted automatically: sign-in codes after 1 day, emails after 30 days, activity logs after 1 year',
                'Admin activity log for invites, removals, exports and settings',
                'Grievance Officer named in the Privacy policy',
              ]} />
            </div>
          </div>
        </section>

        <section className="block" style={{ paddingTop: 24 }}>
          <div className="wrap">
            <div className="head center"><span className="kicker">More detail</span><h2>Security FAQ</h2></div>
            <Faq items={[
              ['Can your staff read our messages?', 'Messages, files, comments and leave reasons are encrypted when stored. Decrypting them needs your company\'s key, which our service unlocks through Google Cloud KMS. No screen of ours shows them to our staff, and our staff don\'t browse customer data.'],
              ['Who can see someone\'s hours?', 'Your admins choose: only admins, managers for their own team (the default), or everyone. Each person always sees their own. The same rule applies to dashboards, reports and exports.'],
              ['What happens when someone leaves the company?', 'Remove them and they lose access on their very next click, on every device. Their past hours and tasks stay with the company.'],
              ['Do you sell data or use it for AI training?', 'No. We use your data only to run the service for your company. No ads, no selling, no training AI models on your content.'],
              ['How do we report a security issue?', <>Write to <a href={`mailto:${SITE.supportEmail}?subject=Security`}>{SITE.supportEmail}</a> with the subject “Security”. We reply within one working day.</>],
            ]} />
          </div>
        </section>
        <Cta />
      </main>
      <Footer />
    </>
  )
}
