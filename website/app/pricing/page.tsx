import type { Metadata } from 'next'
import { Cta, Faq, Footer, Header } from '@/components/ui'
import { Calculator, Plans } from '@/components/Pricing'
import { mailSupport, PLANS, SITE } from '@/lib/site'

export const metadata: Metadata = {
  title: 'Pricing',
  description: `Free for up to 5 people. Team from ₹${PLANS[1].yearly} and Business from ₹${PLANS[2].yearly} per person a month, billed yearly, plus GST.`,
  alternates: { canonical: '/pricing/' },
}

type Cell = boolean | string
const ROWS: [string, [string, Cell, Cell, Cell, Cell][]][] = [
  ['Plan and track', [
    ['People', 'Up to 5', 'Unlimited', 'Unlimited', 'Unlimited'],
    ['Projects and tasks', 'Unlimited', 'Unlimited', 'Unlimited', 'Unlimited'],
    ['Board, list, checklists, dependencies', true, true, true, true],
    ['Import tasks from Excel (CSV)', false, true, true, true],
  ]],
  ['Time', [
    ['Timer and typed hours', true, true, true, true],
    ['Weekly timesheets', true, true, true, true],
    ['Manager approvals', false, true, true, true],
    ['Backup approvers and org chart routing', false, false, true, true],
    ['Targets adjust for leave and holidays', false, true, true, true],
    ['Company-wide hours export', false, false, true, true],
  ]],
  ['Team', [
    ['Project chat, direct messages, threads', true, true, true, true],
    ['Weekly report by email', true, true, true, true],
    ['Leave and holiday calendar', false, true, true, true],
    ['Multiple offices and teams', false, false, true, true],
    ['WhatsApp reminders', false, false, true, true],
  ]],
  ['Security and admin', [
    ['Data hosted in India', true, true, true, true],
    ['Encryption and post-quantum TLS', true, true, true, true],
    ['DPDP data download and deletion', true, true, true, true],
    ['Hours privacy controls', false, false, true, true],
    ['Admin activity log', false, false, true, true],
    ['Single sign-on', false, false, false, 'Coming soon'],
    ['Data processing agreement', false, false, false, true],
  ]],
  ['Support', [
    ['Help centre and email', true, true, true, true],
    ['Response time', 'Best effort', '2 working days', 'Same working day', 'Dedicated contact'],
  ]],
]

function C({ v }: { v: Cell }) {
  if (v === true) return <span className="yes" aria-label="Included"><svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="#111" strokeWidth="3" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="m6 12.5 4 4 8-9" /></svg></span>
  if (v === false) return <span className="no" aria-label="Not included">—</span>
  return <span>{v}</span>
}

export default function Pricing() {
  return (
    <>
      <Header current="pricing" />
      <main id="main">
        <section className="page-hero" style={{ textAlign: 'center' }}>
          <div className="wrap" style={{ display: 'flex', flexDirection: 'column', alignItems: 'center' }}>
            <span className="eyebrow"><i />Simple, per-person pricing in rupees</span>
            <h1 style={{ marginTop: 22 }}>Pay for people, not features you&apos;ll never use.</h1>
            <p>Start free with up to 5 people. Upgrade inside the app whenever you need more people. Questions? Email <a href={mailSupport('Billing details')} style={{ color: '#fff', fontWeight: 600 }}>{SITE.supportEmail}</a>.</p>
          </div>
        </section>
        <section className="block" style={{ paddingTop: 72 }}><div className="wrap"><Plans /></div></section>
        <section className="block" style={{ paddingTop: 0 }}><div className="wrap"><Calculator /></div></section>
        <section className="block" style={{ paddingTop: 24 }}>
          <div className="wrap">
            <div className="head center"><span className="kicker">Compare plans</span><h2>Every detail, side by side</h2></div>
            <div style={{ overflowX: 'auto' }}>
              <table className="compare">
                <thead><tr><th scope="col"><span className="sr-only">Feature</span></th>{PLANS.map(p => <th key={p.id} scope="col">{p.name}</th>)}</tr></thead>
                <tbody>
                  {ROWS.map(([group, rows]) => [
                    <tr key={group} className="grp"><td colSpan={5}>{group}</td></tr>,
                    ...rows.map(([label, ...cells]) => <tr key={label}><td>{label}</td>{cells.map((c, i) => <td key={i}><C v={c} /></td>)}</tr>),
                  ])}
                </tbody>
              </table>
            </div>
          </div>
        </section>
        <section className="block" style={{ paddingTop: 24 }}>
          <div className="wrap">
            <div className="head center"><span className="kicker">Billing questions</span><h2>Pricing FAQ</h2></div>
            <Faq items={[
              ['Who counts as a person?', 'Anyone who can sign in to your workspace. People you remove stop counting from the next billing cycle, and their past hours and tasks stay.'],
              ['Is GST included?', 'No. Prices are shown before 18% GST, which is added at checkout. Add your GSTIN in Plan and billing, and write to support@projecttracker.in for your GST invoice.'],
              ['How do we pay?', 'Inside the app, under Settings, Plan & billing: UPI, card or net banking on Razorpay\'s secure page. Card and UPI details never reach us. Enterprise customers can pay against a purchase order.'],
              ['Can we try the paid features first?', `Yes. Write to ${SITE.supportEmail} and we will turn on the plan for your workspace so your team can try it before you pay.`],
              ['Can we switch plans later?', 'Yes, any time. Upgrades apply straight away and you pay the difference for the rest of the period. Downgrades apply at the next renewal.'],
              ['Do you offer discounts?', `Yearly billing gives you two months free. We also offer discounts for registered non-profits and educational institutions. Write to ${SITE.supportEmail}.`],
            ]} />
          </div>
        </section>
        <Cta />
      </main>
      <Footer />
    </>
  )
}
