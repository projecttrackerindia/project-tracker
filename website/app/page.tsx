import Link from 'next/link'
import { FestivalFilm } from '@/components/FestivalFilm'
import { Browser, BrowserFrame, Cta, Faq, Footer, Header, Icon, Phone, Ticks } from '@/components/ui'
import { mailSupport, PLANS, SITE } from '@/lib/site'

const FESTIVALS: [string, string[]][] = [
  ['Diwali', ['#FF9F1C', '#FFD23F', '#E8457A']], ['Holi', ['#FF4D9D', '#3DA5FF', '#FFD23F']], ['Onam', ['#FFD23F', '#FF8A3D', '#9BD770']],
  ['Pongal', ['#FFC83C', '#7FB800', '#C1440E']], ['Ganesh Chaturthi', ['#FF6B35', '#FFD23F', '#C1121F']], ['Durga Puja', ['#D62828', '#FFD23F', '#FFFFFF']],
  ['Bihu', ['#C1440E', '#FFD23F', '#2E8B57']], ['Ugadi', ['#7FB800', '#FFB400', '#F25C54']], ['Eid', ['#2E8B57', '#FFD23F', '#FFFFFF']], ['Christmas', ['#1F8A4C', '#D62828', '#FFFFFF']],
]

export default function Home() {
  const team = PLANS.find(p => p.id === 'team')!
  const jsonLd = {
    '@context': 'https://schema.org', '@type': 'SoftwareApplication', name: SITE.name, applicationCategory: 'BusinessApplication',
    operatingSystem: 'Web, Android, iOS (browser)', description: SITE.description,
    offers: PLANS.filter(p => p.yearly !== null).map(p => ({ '@type': 'Offer', name: p.name, price: p.yearly, priceCurrency: 'INR' })),
  }
  return (
    <>
      <script type="application/ld+json" dangerouslySetInnerHTML={{ __html: JSON.stringify(jsonLd) }} />
      <Header />
      <main id="main">
        <section className="hero">
          <div className="wrap reveal">
            <span className="eyebrow"><i />Built for Indian teams · Data stored in India</span>
            <h1>Know who&apos;s doing what, and who needs help.</h1>
            <p className="sub">Projects, tasks, fair timesheets, team chat and a weekly report in everyone&apos;s inbox. One simple app your whole team will actually use.</p>
            <div className="ctas">
              <a className="btn btn-light" href={SITE.signUp}>Start free <Icon name="arrow" /></a>
              <a className="btn btn-ghost-dark" href={mailSupport('Project Tracker demo')}>Contact support</a>
            </div>
            <p className="note">Free for up to 5 people · No card needed · Questions? {SITE.supportEmail}</p>
          </div>
          <div className="hero-shot wrap reveal desk-only" style={{ animationDelay: '.15s' }}>
            <Browser src="/screens/home.webp" alt="Project Tracker home: 4 late tasks, tasks due this week, hours logged against capacity, and what needs the manager today" priority />
          </div>
          <div className="hero-phone phone-only reveal">
            <Phone src="/screens/phone-home.webp" alt="Project Tracker home on a phone: late tasks and tasks due this week" />
          </div>
        </section>

        <section className="block" style={{ paddingTop: 72, paddingBottom: 40 }}>
          <div className="wrap strip">
            <div className="lavender"><span className="ico"><Icon name="pin" /></span><h3>Your data is stored in India</h3><p>Database, backups and encryption keys are kept in secure data centres in India.</p></div>
            <div className="mint"><span className="ico"><Icon name="eye" /></span><h3>No spying, ever</h3><p>No screenshots, keystrokes or app tracking. Hours come only from what people log.</p></div>
            <div className="yellow"><span className="ico"><Icon name="rupee" /></span><h3>Priced in rupees</h3><p>Plans from ₹{team.yearly} per person a month, plus GST.</p></div>
            <div className="pink"><span className="ico"><Icon name="sun" /></span><h3>Knows Indian holidays</h3><p>National and state holidays, leave and festivals, by office.</p></div>
          </div>
        </section>

        <section className="block" id="features" style={{ paddingTop: 72 }}>
          <div className="wrap">
            <div className="head center">
              <span className="kicker">Everything in one place</span>
              <h2>From the plan to the Friday report.</h2>
              <p>No more chasing people on WhatsApp for updates, or filling spreadsheets on Friday evening.</p>
            </div>

            <div className="feature">
              <div className="copy">
                <span className="pill coral" style={{ alignSelf: 'flex-start' }}>Plan & track</span>
                <h3>See what&apos;s late before it&apos;s a problem.</h3>
                <p>Every task has an owner, a due date and an estimate. Drag cards across the board, or tick them off from the list.</p>
                <Ticks items={['Board and list views, with “Only my tasks”', 'Checklists, comments and dependencies', 'Project health and budget warnings at 80%', 'Bring tasks in from Excel in one step']} />
              </div>
              <Browser light src="/screens/board.webp" alt="Board for the Mobile app v2 project, with To do, In progress, In review and Done columns" />
            </div>

            <div className="feature flip">
              <div className="copy">
                <span className="pill lavender" style={{ alignSelf: 'flex-start' }}>Fair hours</span>
                <h3>Timesheets that are fair to everyone.</h3>
                <p>Start a timer on a task, or type the hours. Holidays and approved leave lower the weekly target automatically, so nobody looks behind for taking a day off.</p>
                <Ticks items={['One-tap timer, or quick 1h / 2h / 4h entries', 'Part-timers get their own target', 'Overtime shows in coral, so managers can step in early', 'Export hours to Excel any time']} />
              </div>
              <Browser light src="/screens/time-team.webp" alt="Team hours for the week, per person per day, with expected hours and timesheet status" />
            </div>

            <div className="feature">
              <div className="copy">
                <span className="pill yellow" style={{ alignSelf: 'flex-start' }}>Approvals</span>
                <h3>Approvals that follow your org chart.</h3>
                <p>Timesheets and leave go to each person&apos;s manager. When the manager is away, their backup approves, then the next manager up. Nothing gets stuck.</p>
                <Ticks items={['Org chart with managers and backup approvers', 'Approve or send back with a note', 'Approved weeks are locked', 'Reminders in the app and on WhatsApp']} />
              </div>
              <Browser light src="/screens/review.webp" alt="Timesheet review: the week's hours for one person, with approve and send back buttons" />
            </div>

            <div className="feature flip">
              <div className="copy">
                <span className="pill pink" style={{ alignSelf: 'flex-start' }}>Team chat</span>
                <h3>Talk where the work is.</h3>
                <p>Every project gets its own chat. Share any kind of file up to 99 MB, react, send a sticker, or start a Google Meet call in a tap or two. Messages and files are encrypted when stored.</p>
                <Ticks items={['Lock a file with a password only you two know', 'Paste JSON or code and send it as a proper file', 'Google Meet calls from any chat or project', 'Fresh stickers every day, and for every festival']} />
              </div>
              <Browser light src="/screens/messages.webp" alt="Mobile app v2 project chat with a reply thread open" />
            </div>

            <div className="feature">
              <div className="copy">
                <span className="pill mint" style={{ alignSelf: 'flex-start' }}>Weekly report</span>
                <h3>Friday&apos;s report writes itself.</h3>
                <p>Every week, managers get a short email: hours against capacity, tasks done, what&apos;s late and who is overloaded. Everyone else gets a summary of their own week.</p>
                <Ticks items={['Sent automatically, on the day and time you choose', 'Respects who can see whose hours', 'Plain-language summary at the top', 'Preview it any time in the app']} />
              </div>
              <Browser light src="/screens/report.webp" alt="Weekly report: tasks done, late, hours and due next week, with a per-person table" />
            </div>
          </div>
        </section>

        <section className="block" style={{ paddingTop: 0 }}>
          <div className="wrap">
            <div className="tiles">
              <div className="tile sand"><span className="ico"><Icon name="calendar" /></span><h3>Leave calendar</h3><p>Leave, sick days, half days and work from home, with approvals. See who&apos;s away at a glance.</p></div>
              <div className="tile sand"><span className="ico"><Icon name="users" /></span><h3>Org chart</h3><p>Managers, teams and offices. Loops are blocked, and removed people lose access instantly.</p></div>
              <div className="tile sand"><span className="ico"><Icon name="whatsapp" /></span><h3>WhatsApp reminders</h3><p>Opt-in timesheet reminders on WhatsApp, two hours before they&apos;re due.</p></div>
            </div>
          </div>
        </section>

        <section className="block" style={{ paddingTop: 24 }}>
          <div className="wrap festive">
            <div style={{ display: 'flex', flexDirection: 'column', gap: 18 }}>
              <span className="kicker">A little joy</span>
              <h2 style={{ fontSize: 'clamp(34px, 4.4vw, 54px)', fontWeight: 800 }}>Your app celebrates with you.</h2>
              <p className="muted" style={{ fontSize: 18 }}>On festival days the app dresses up, with its own animated scene, for each office&apos;s state: Onam in Kochi, Pongal in Chennai, Durga Puja in Kolkata. Late, due and done colours never change, so nothing gets confusing. Anyone can turn it off.</p>
              <div className="swatches">{FESTIVALS.map(([n, c]) => <span key={n}><b>{c.map(x => <i key={x} style={{ background: x }} />)}</b>{n}</span>)}</div>
            </div>
            <BrowserFrame><FestivalFilm /></BrowserFrame>
          </div>
        </section>

        <section className="block sand" style={{ borderRadius: 48, margin: '0 16px' }}>
          <div className="wrap">
            <div className="head center">
              <span className="kicker">Phone first</span>
              <h2>Made for the phone in your pocket.</h2>
              <p>Log time from the site, approve leave from a cab, check the board between meetings. It works in any phone browser, with nothing to install.</p>
            </div>
            <div className="phones">
              <Phone src="/screens/phone-mywork.webp" alt="My work on a phone: the two tasks to do first and this week's hours" />
              <Phone src="/screens/phone-home.webp" alt="Home on a phone: late tasks and tasks due this week" />
              <Phone src="/screens/phone-time.webp" alt="Time on a phone with a running timer" />
            </div>
          </div>
        </section>

        <section className="block">
          <div className="dark-band">
            <div className="wrap">
              <div className="head">
                <span className="kicker">Privacy and trust, built in</span>
                <h2>Your team&apos;s data is safe here.</h2>
                <p>Not as an add-on: it&apos;s how the product is built.</p>
              </div>
              <div className="promise">
                <div><span className="ico"><Icon name="pin" /></span><h3>Stored in India</h3><p>Secure data centres in India, with an encrypted backup every 6 hours, kept for 30 days.</p></div>
                <div><span className="ico"><Icon name="key" /></span><h3>Encrypted, per company</h3><p>Messages, files, comments and leave reasons are encrypted with a key only your workspace uses.</p></div>
                <div><span className="ico"><Icon name="shield" /></span><h3>Quantum-safe connections</h3><p>Post-quantum key exchange (ML-KEM) with every browser that supports it, as current ones do.</p></div>
                <div><span className="ico"><Icon name="download" /></span><h3>DPDP Act ready</h3><p>Consent, data download, correction and deletion are built into the product.</p></div>
              </div>
              <div style={{ marginTop: 36 }}><Link href="/security/" className="btn btn-light">How we protect your data <Icon name="arrow" /></Link></div>
            </div>
          </div>
        </section>

        <section className="block" style={{ paddingTop: 24 }}>
          <div className="wrap">
            <div className="head center">
              <span className="kicker">Questions</span>
              <h2>Good to know</h2>
            </div>
            <Faq items={[
              ['How long does setup take?', 'About ten minutes. Create your workspace, invite people by email, and start a project, or open a ready-made sample to look around first. Nobody needs a password; they sign in with a code sent to their email.'],
              ['Will my team find it hard to use?', 'Each person sees "My work" first: the three things to do, and their hours. Logging time takes one tap. It works in any phone browser, so there is nothing to install.'],
              ['Does it track screens or keystrokes?', 'No, never. Hours come only from the timer people start or the hours they type. We think trust makes teams faster than surveillance.'],
              ['Can we bring our data from Excel?', 'Yes. Import tasks from a spreadsheet (saved as CSV from Excel or Google Sheets), and export hours back to Excel whenever you need to.'],
              ['Where is our data stored?', 'In secure data centres in India: the database, files, backups and encryption keys. Two optional features are off until someone turns them on: WhatsApp reminders go through Meta, and the assistant sends the work details it needs to Anthropic, outside India.'],
              ['How do we buy a paid plan?', `Start free, then choose a plan inside the app under Settings, Plan & billing. Pay by UPI, card or net banking on Razorpay. Prices are in rupees, before 18% GST.`],
            ]} />
          </div>
        </section>

        <Cta />
      </main>
      <Footer />
    </>
  )
}
