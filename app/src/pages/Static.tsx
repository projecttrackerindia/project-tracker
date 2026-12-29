import { useState, type ReactNode } from 'react'
import { Link, useParams } from 'react-router-dom'
import { Page } from '../Shell'
import { can, useAuth } from '../lib'
import { SearchBox, useParam } from '../settings-ui'
import { Empty, Icon, Logo, Section } from '../ui'
import { ClosedNotice } from './Account'

const FAQ: [string, [string, string][]][] = [
  ['Tasks and time', [
    ['How do I log time?', 'Open a task and press Start timer, or press New, then Log time, and type the hours. Both count the same.'],
    ['Who approves my timesheet?', 'Your manager in the org chart. If they are on leave, their backup approver, then the next manager up.'],
    ['Why did my target drop this week?', 'Holidays and approved leave lower the hours you are expected to log. Work from home does not.'],
    ['How do I bring tasks from Excel?', 'Open a project in Tasks, press Import, and choose a CSV saved from Excel or Google Sheets.'],
  ]],
  ['Messages and calls', [
    ['What files can I send?', 'Any kind, up to 99 MB each, in a chat or on a task. Drop them in, paste a screenshot, or press + or Add files. If the connection breaks or the page closes, the upload goes on where it stopped.'],
    ['Why was my file blocked, or marked “Be careful”?', 'We look inside every file before anyone else can open it. Dangerous ones are erased and you are told why. Programs are not allowed unless an admin changes that under Settings, General. “Be careful” means it is allowed but could do something when opened, like a document with macros.'],
    ['How do I send a file with a password?', 'In a chat, press +, pick the file, then Protect. It is locked on your device before it is sent, so tell the person the password on a call. We never receive it and cannot recover it.'],
    ['How do I start a call?', 'Open any chat, or a project in Tasks, and press Call. Google Meet opens for you, and everyone else in the chat gets a Join button.'],
  ]],
  ['Privacy and your account', [
    ['Can my manager see my screen?', 'No. Project Tracker never records screens, keystrokes, apps or location. It only knows what you log.'],
    ['How do I get my data out?', 'Open Settings, then Privacy & your data, and press Download. Admins can also export hours as CSV from Time.'],
    ['How do I leave, or change my email address?', 'Settings, Sign-in & devices changes the address. Settings, Privacy & your data asks for your account to be deleted: an owner approves it, and 7 days later it is done.'],
    ['What does the assistant see?', 'Only what you can already see: projects, tasks, comments and names. Never chats, files or leave reasons. It is off until an owner or admin turns it on, because it is processed outside India by Anthropic.'],
    ['Does it work on my phone?', 'Yes. Open the same address in your phone browser. On Android and iPhone you can add it to your home screen.'],
  ]],
]

/** A question that opens in place. */
function Answer({ q, a, open, onToggle }: { q: string; a: string; open: boolean; onToggle: () => void }) {
  const id = 'faq-' + q.replace(/\W+/g, '-').toLowerCase()
  return <div className={'faq' + (open ? ' open' : '')}><h3><button type="button" aria-expanded={open} aria-controls={id} onClick={onToggle}>{q}<Icon name="down" size={18} /></button></h3>
    <div className="faq-a" id={id} role="region" aria-label={q} inert={!open}><p>{a}</p></div></div>
}

export function Help() {
  const { me } = useAuth()
  const [q, setQ] = useParam('q')
  const [open, setOpen] = useState<string | null>(null)
  const words = q.trim().toLowerCase().split(/\s+/).filter(Boolean)
  const groups = FAQ.map(([t, list]) => [t, list.filter(([a, b]) => words.every(w => `${a} ${b}`.toLowerCase().includes(w)))] as const).filter(([, l]) => l.length)
  return (
    <Page back={{ to: '/', label: 'Home' }} title="How can we help?" subtitle="Quick answers, and a person if you need one.">
      <div className="help">
        <div className="help-main">
          <SearchBox label="Search help" placeholder="Search, e.g. timesheet" value={q} onChange={setQ} />
          {groups.length === 0 ? <Empty title={`Nothing about “${q.trim()}”`} action={<button className="btn ghost small" onClick={() => setQ('')}>See all questions</button>}>Try another word, or write to us.</Empty>
            : groups.map(([t, list]) => <section key={t}><h2>{t}</h2><div className="faqs">{list.map(([a, b]) => <Answer key={a} q={a} a={b} open={open === a} onToggle={() => setOpen(open === a ? null : a)} />)}</div></section>)}
        </div>
        <Section title="Talk to us">
          <p className="s-flat">Write to <b>support@projecttracker.in</b> and a person replies within one working day (Mon to Sat, 9 am to 7 pm).</p>
          <a className="btn" href="mailto:support@projecttracker.in"><Icon name="send" size={16} />Email support</a>
          <p className="small muted s-flat">Please don't send passwords or sign-in codes. We will never ask for them.</p>
          <ul className="help-links">
            {can(me, 'billing.manage') && <li><Link to="/settings/billing">Plan & billing<Icon name="right" size={15} /></Link></li>}
            <li><Link to="/settings/privacy">Privacy & your data<Icon name="right" size={15} /></Link></li>
            <li><Link to="/legal/privacy">Privacy policy<Icon name="right" size={15} /></Link></li>
            <li><Link to="/legal/terms">Terms<Icon name="right" size={15} /></Link></li>
          </ul>
        </Section>
      </div>
    </Page>
  )
}

const PRIVACY: [string, ReactNode][] = [
  ['Who we are', <>[COMPANY LEGAL NAME], [REGISTERED ADDRESS]. We act as a Data Processor for your company (the Data Fiduciary) under India's Digital Personal Data Protection Act, 2023.</>],
  ['What we collect', <>Your name, work email, optional mobile number, the tasks, messages, files, hours and leave you add, and basic security logs (sign-ins, admin actions, and the time, page address, browser and IP address of requests). We do not collect screenshots, keystrokes, app usage or location.</>],
  ['Why', <>Only to run the service your company signed up for: tracking projects and hours, sending the reports and reminders they set up, and keeping accounts secure. No ads, no selling data, no AI training on your content.</>],
  ['Where and how it is kept', <>In secure data centres in India. Messages, files, comments and leave reasons are encrypted with a key unique to your workspace, which is locked by a master key in Google Cloud KMS. Connections use TLS 1.3 with post-quantum key exchange where your browser supports it. Backups are encrypted and kept for 30 days. One optional feature sends data out of India: the assistant, described below. It is off unless an owner or admin of your workspace turns it on.</>],
  ['The assistant (optional)', <>If your workspace turns it on, what people type to the assistant and the projects, tasks, checklists, comments, names, job titles, time notes, hours and dates away needed to answer are sent to Anthropic, the company behind Claude, and processed outside India. It gets only what the person asking may already see. Chat messages, files, the type of leave and the reason for it, and the email addresses and phone numbers in people's profiles are not sent. Anthropic does not train its models on this data. It normally deletes it within 30 days, and keeps it longer if it suspects misuse or the law requires it. We do not store the questions or the answers, only how many requests each person made and their cost. The assistant only suggests: it makes no decisions about people and does not score them.</>],
  ['How long', <>Sign-in codes: 1 day. Delivered email copies: 30 days. Read notifications: 90 days. Activity logs and counts of assistant use: 1 year. Work data: as long as your company keeps its workspace. When an owner closes it, it is locked for 30 days and then deleted; backups are gone 30 days after that. Amounts and dates of payments stay in our books.</>],
  ['Your rights', <>You can see and download your data (Privacy & your data → Download), correct it (Your profile), ask for your account to be deleted, withdraw consent, and nominate someone to act for you. An owner of your workspace approves a deletion; 7 days later your personal details are erased and we email you. Work you did, and messages and files you sent, stay with your company under “Former member”. WhatsApp reminders are opt-in and you can turn them off any time.</>],
  ['Who else processes data', <>Google Cloud (hosting, in India), our email provider [EMAIL PROVIDER] (sending emails), Razorpay (payments for paid plans; card and UPI details go only to them), Meta WhatsApp Business (only if you opt in to reminders), Anthropic (only if your workspace turns on the assistant; processed outside India), Google Firebase (only if you turn on notifications in our Android app: Google brings them to your phone, also through servers outside India. The text is encrypted for your phone, so Google can&apos;t read it; it sees that your phone gets something, and when). Calls take place in Google Meet under Google&apos;s own terms. We only ask Google to make the meeting; Google isn&apos;t told your name or who is in the chat. If you connect your own Google account, we keep a permission that can only create meetings; you can remove it in any chat&apos;s details.</>],
  ['Grievance Officer', <>[NAME], support@projecttracker.in, [PHONE]. We reply within [7] days. If you are not satisfied, you may complain to the Data Protection Board of India.</>],
]
const TERMS: [string, ReactNode][] = [
  ['The service', <>[COMPANY LEGAL NAME] provides Project Tracker to your company. Your company decides who is invited and controls its workspace.</>],
  ['Who can use it', <>People aged 18 or over, invited by their company.</>],
  ['Acceptable use', <>Don't use the service to monitor people covertly, to store unlawful content, or to attempt to break its security.</>],
  ['Your content', <>Your company owns its data. We process it only to provide the service, as described in the Privacy policy.</>],
  ['Plans and payment', <>Plans and prices are listed on our pricing page, in Indian rupees plus GST. Workspace admins buy or change a plan under Settings, Plan & billing, and pay on Razorpay's secure page. Paid plans renew automatically until cancelled; after cancelling, the plan works until the end of the period already paid for. Refunds: [REFUND POLICY].</>],
  ['Liability and law', <>[LIABILITY TERMS]. These terms are governed by the laws of India; courts at [CITY] have jurisdiction.</>],
]

export function Legal() {
  const { doc } = useParams()
  const { me } = useAuth()
  const privacy = doc !== 'terms'
  const parts = privacy ? PRIVACY : TERMS
  const slug = (t: string) => t.toLowerCase().replace(/[^a-z]+/g, '-').replace(/^-|-$/g, '')
  return <Page back={me ? { to: '/help', label: 'Help & support' } : { to: '/sign-in', label: 'Sign in' }} title={privacy ? 'Privacy policy' : 'Terms'} subtitle={privacy ? 'What we collect, why, and what you can ask of us.' : 'The rules for using Project Tracker.'}
    actions={<Link to={privacy ? '/legal/terms' : '/legal/privacy'} className="btn on-dark-ghost">{privacy ? 'Read the Terms' : 'Read the Privacy policy'}</Link>}>
    <div className="legal">
      <nav aria-label="On this page"><h2>On this page</h2><ol>{parts.map(([t]) => <li key={t}><a href={'#' + slug(t)}>{t}</a></li>)}</ol></nav>
      <article><p className="legal-note"><b>Draft for legal review.</b> Replace the items in [brackets] before launch.</p>
        {parts.map(([t, text]) => <section key={t} id={slug(t)}><h2>{t}</h2><p>{text}</p></section>)}</article>
    </div>
  </Page>
}

/** The whole workspace was paused by the people who run the product, or closed by its owner. */
export function Paused() {
  const { me, workspaces, switchTo, signOut } = useAuth()
  const others = workspaces.filter(w => w.id !== me?.workspaceId)
  return <main id="main" className="s-notice"><div>
    <Logo size={48} />
    <ClosedNotice><h1>{me?.workspaceName} is paused</h1>
      <p>Nothing has been deleted. Write to us and we will help you get back in.</p>
      <div className="notice-acts"><a className="btn" href="mailto:support@projecttracker.in?subject=Our%20workspace%20is%20paused"><Icon name="send" size={16} />Email support</a></div></ClosedNotice>
    <button className="btn ghost small" onClick={() => signOut()}>Sign out</button>
    {others.length > 0 && <div className="notice-others"><h2>Your other workspaces</h2>{others.map(w => <button key={w.id} type="button" onClick={() => switchTo(w.id)}><span className="s-cut">{w.name}</span><Icon name="right" size={16} /></button>)}</div>}
    <p className="small muted">support@projecttracker.in</p>
  </div></main>
}

export function NotFound() {
  return <Page back={{ to: '/', label: 'Home' }} title="Page not found"><Empty title="This page doesn't exist" action={<div className="chips"><Link to="/" className="btn">Go home</Link><Link to="/tasks" className="btn ghost">See tasks</Link></div>}>The link may be old, or the item was deleted. You can also search from the top of the page.</Empty></Page>
}
