import { useEffect, useRef, useState } from 'react'
import { ApiError, post, put } from '../api'
import { fmtMoment, inr, planName, useAction, useData } from '../lib'
import { Bar, ErrorState, Field, Icon, Loading, Modal, Pill, Section } from '../ui'

interface Plan { id: string; name: string; monthly: number; yearly: number }
export interface Sub { id: string; plan: string; period: string; seats: number; amountPaise: number; status: string; startsAt: string | null; paidThrough: string | null; cancelAtPeriodEnd: boolean }
interface View {
  online: boolean; testMode: boolean; gstPercent: number; sellerGstin: string; plans: Plan[]; freeSeats: number; maxSeats: number
  current: { plan: string; seats: number | null; until: string | null; source: 'free' | 'paid' | 'granted' }
  people: number; billingName: string; gstin: string; subscriptions: Sub[]; payments: { id: string; amountPaise: number; paidAt: string }[]
}
interface Quote { cyclePaise: number; dueNowPaise: number; startsAt: string | null; appliesNow: boolean }

const FOR: Record<string, string> = { team: 'For growing teams that track hours. Email support.', business: 'For companies with managers and offices. Priority support, same working day.' }
const live = (s: Sub) => ['active', 'pending', 'authenticated'].includes(s.status)

export default function Billing() {
  const { data: v, setData, error, reload } = useData<View>('/billing')
  const [choose, setChoose] = useState<Plan | null>(null)
  const [stopping, setStopping] = useState(false)
  const { run, busy } = useAction()
  if (error && !v) return <ErrorState error={error} retry={reload} />
  if (!v) return <Loading rows={2} />
  const renewing = v.subscriptions.find(s => live(s) && !s.cancelAtPeriodEnd)
  const failed = v.subscriptions.find(s => s.status === 'pending' || s.status === 'halted')
  const seats = v.current.seats
  const upcoming = renewing && renewing.startsAt && new Date(renewing.startsAt) > new Date() ? renewing : undefined

  return <>
    {v.testMode && <div className="card" style={{ background: 'var(--yellow)' }}><b>Test mode.</b> No real money moves.</div>}
    {failed && <div className="card" role="alert" style={{ background: 'var(--coral)' }}><b>The last renewal payment didn't go through.</b> {failed.status === 'pending' ? 'Razorpay is trying again and has emailed you a link to pay another way.' : 'Choose a plan below to pay again.'}</div>}

    <Section title="Your plan" white action={<Pill tone={v.current.source === 'free' ? 'sand' : 'mint'}>{planName(v.current.plan)}</Pill>}>
      <div><div className="spread" style={{ marginBottom: 8 }}><b>{v.people} {v.people === 1 ? 'person' : 'people'}</b><span className="muted">{seats === null ? 'No limit' : `of ${seats}`}</span></div>
        {seats !== null && <Bar label="Seats used" value={(v.people / seats) * 100} />}</div>
      <p style={{ margin: 0 }}>
        {v.current.source === 'free' && `Free for up to ${v.freeSeats} people. Every feature is included.`}
        {v.current.source === 'granted' && (v.current.until ? `Given by Project Tracker until ${fmtMoment(v.current.until)}.` : 'Given by Project Tracker.')}
        {v.current.source === 'paid' && !upcoming && renewing && <>Renews on <b>{fmtMoment(renewing.paidThrough)}</b> for {inr(renewing.amountPaise)}, {renewing.period}.</>}
        {v.current.source === 'paid' && !renewing && <>Paid until <b>{fmtMoment(v.current.until)}</b>. It will not renew; after that you are on Free.</>}
        {upcoming && <>From <b>{fmtMoment(upcoming.startsAt)}</b>: {planName(upcoming.plan)} for {upcoming.seats} people, {inr(upcoming.amountPaise)} {upcoming.period}.</>}
      </p>
      {seats !== null && v.people > seats && <p style={{ margin: 0 }}><b>You have more people than your plan covers.</b> Everyone can keep working, but you can't invite anyone until you add seats.</p>}
      {renewing && <button className="link-btn" style={{ alignSelf: 'flex-start' }} onClick={() => setStopping(true)}>Cancel renewal</button>}
    </Section>

    <Section title={v.current.source === 'paid' ? 'Change plan or seats' : 'Choose a plan'} white>
      <div className="row">
        {v.plans.map(p => <div key={p.id} className="card plan-card" style={{ background: p.id === 'team' ? 'var(--lavender)' : 'var(--mint)' }}>
          <h3>{p.name}</h3>
          <div><span className="plan-price">₹{p.yearly}</span> per person a month, billed yearly</div>
          <div className="small">or ₹{p.monthly} billed monthly{v.gstPercent > 0 && `, plus ${v.gstPercent}% GST`}</div>
          <p className="small" style={{ margin: 0 }}>{FOR[p.id]}</p>
          {v.online ? <button className="btn" onClick={() => setChoose(p)}>{v.current.plan === p.id && v.current.source === 'paid' ? 'Change seats' : `Choose ${p.name}`}</button>
            : <a className="btn" href={`mailto:support@projecttracker.in?subject=${encodeURIComponent(p.name + ' plan')}`}>Email support</a>}
        </div>)}
      </div>
      <p className="small muted" style={{ margin: 0 }}><Icon name="lock" size={13} /> You pay on Razorpay's own page by UPI, card or net banking. Card and UPI details never reach us. More than 200 people or special needs? <a href="mailto:support@projecttracker.in?subject=Enterprise%20plan">Ask about Enterprise</a>.</p>
    </Section>

    <Details v={v} onSaved={reload} />

    <Section title="Payments" white>
      {v.payments.length === 0 ? <p className="muted" style={{ margin: 0 }}>No payments yet.</p>
        : v.payments.map(p => <div key={p.id} className="spread card" style={{ border: '1px solid var(--line)' }}><span>{fmtMoment(p.paidAt)}<span className="small muted" style={{ display: 'block' }}>{p.id}</span></span><b>{inr(p.amountPaise)}</b></div>)}
      {v.payments.length > 0 && <p className="small muted" style={{ margin: 0 }}>Razorpay emails a receipt for each payment. For a tax invoice, write to <a href="mailto:support@projecttracker.in?subject=Invoice">support@projecttracker.in</a>.</p>}
    </Section>

    {choose && <Checkout plan={choose} v={v} onClose={() => setChoose(null)} onView={setData} />}
    {stopping && <Modal title="Cancel renewal?" onClose={() => setStopping(false)} footer={<><button className="btn ghost" onClick={() => setStopping(false)}>Keep my plan</button>
      <button className="btn danger" disabled={busy} onClick={async () => { const r = await run(() => post<View>('/billing/cancel'), 'Renewal cancelled.'); if (r) { setData(r); setStopping(false) } }}>Cancel renewal</button></>}>
      <p style={{ margin: 0 }}>You won't be charged again. Your plan keeps working until {fmtMoment(v.current.until)}, then you move to Free. Nothing is deleted.</p></Modal>}
  </>
}

function Checkout({ plan, v, onClose, onView }: { plan: Plan; v: View; onClose: () => void; onView: (v: View) => void }) {
  const cur = v.subscriptions.find(live)
  const [period, setPeriod] = useState<'yearly' | 'monthly'>(cur?.period === 'monthly' ? 'monthly' : 'yearly')
  const [seats, setSeats] = useState(String(Math.max(v.people, cur?.seats ?? 0, v.freeSeats + (v.current.source === 'free' ? 1 : 0))))
  const [quote, setQuote] = useState<Quote | null>(null)
  const [problem, setProblem] = useState('')
  const [url, setUrl] = useState('')
  const [done, setDone] = useState(false)
  const before = useRef(JSON.stringify(v.subscriptions))
  const { run, busy } = useAction()
  const choice = { plan: plan.id, period, seats: Number(seats) || 0 }

  useEffect(() => {
    let on = true
    setQuote(null); setProblem('')
    const t = setTimeout(() => post<Quote>('/billing/quote', choice).then(q => { if (on) setQuote(q) }).catch((e: ApiError) => { if (on) setProblem(e.message) }), 250)
    return () => { on = false; clearTimeout(t) }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [plan.id, period, seats])

  // While they pay in the other tab, ask every few seconds whether it went through.
  useEffect(() => {
    if (!url || done) return
    let on = true
    const started = Date.now()
    const check = async () => {
      try {
        const r = await post<View>('/billing/refresh')
        if (on && JSON.stringify(r.subscriptions) !== before.current && r.subscriptions.some(s => live(s))) { setDone(true); onView(r) }
      } catch { /* the next round tries again */ }
    }
    const t = setInterval(() => { if (document.visibilityState === 'visible' && Date.now() - started < 30 * 60_000) check() }, 6000)
    return () => { on = false; clearInterval(t) }
  }, [url, done, onView])

  if (done) return <Modal title="Payment received" onClose={onClose} footer={<button className="btn" onClick={onClose}>Done</button>}>
    <p style={{ margin: 0 }}>Thank you. {quote && !quote.appliesNow ? `Your new plan starts on ${fmtMoment(quote.startsAt)}.` : `${plan.name} is on for ${seats} people.`}</p></Modal>

  if (url) return <Modal title="Pay on Razorpay" onClose={onClose} footer={<button className="btn ghost" onClick={onClose}>Close</button>}>
    <p style={{ margin: 0 }}>The payment page opens in a new tab. Come back here when you're done and your plan will update by itself.</p>
    <a className="btn" href={url} target="_blank" rel="noopener noreferrer">Open the payment page <Icon name="arrow" size={16} /></a>
    <p className="small muted" role="status" style={{ margin: 0 }}>Waiting for your payment…</p></Modal>

  return <Modal title={`${plan.name} plan`} onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button>
    <button className="btn" disabled={busy || !quote} onClick={async () => { const r = await run(() => post<{ url: string }>('/billing/checkout', choice)); if (r) setUrl(r.url) }}>Continue to payment</button></>}>
    <div className="chips" role="group" aria-label="Billing period">
      {(['yearly', 'monthly'] as const).map(p => <button key={p} type="button" className={'chip' + (period === p ? ' on' : '')} aria-pressed={period === p} onClick={() => setPeriod(p)}>{p === 'yearly' ? `Yearly · ₹${plan.yearly}` : `Monthly · ₹${plan.monthly}`}</button>)}
    </div>
    <Field label="How many people?" hint={`You have ${v.people} now, including invitations.`} error={problem}>{id => <input id={id} className="input" type="number" min={v.people} max={v.maxSeats} value={seats} onChange={e => setSeats(e.target.value)} />}</Field>
    <div className="card" style={{ background: 'var(--sand)' }} aria-live="polite">
      {!quote ? <span className="muted">{problem ? 'Fix the number above to see the price.' : 'Working out the price…'}</span> : <>
        <div className="spread"><b>{quote.dueNowPaise > 0 ? 'To pay now' : 'Nothing to pay now'}</b><b style={{ fontSize: 24 }}>{inr(quote.dueNowPaise)}</b></div>
        <p className="small" style={{ margin: '6px 0 0' }}>
          {quote.startsAt ? <>{quote.appliesNow ? 'That is the difference for the days left in your current period. ' : `You keep your current plan until ${fmtMoment(quote.startsAt)}. `}Then {inr(quote.cyclePaise)} {period} from {fmtMoment(quote.startsAt)}.</>
            : <>Then {inr(quote.cyclePaise)} every {period === 'yearly' ? 'year' : 'month'}, automatically, until you cancel.</>}
          {v.gstPercent > 0 && ` Includes ${v.gstPercent}% GST.`}</p></>}
    </div>
  </Modal>
}

function Details({ v, onSaved }: { v: View; onSaved: () => void }) {
  const [name, setName] = useState(v.billingName)
  const [gstin, setGstin] = useState(v.gstin)
  const { run, busy } = useAction()
  return <Section title="Invoice details" white>
    <div className="form-grid">
      <Field label="Company name">{id => <input id={id} className="input" value={name} maxLength={160} onChange={e => setName(e.target.value)} />}</Field>
      <Field label="GSTIN" hint="Optional. Add it before you pay.">{id => <input id={id} className="input" value={gstin} maxLength={15} autoCapitalize="characters" onChange={e => setGstin(e.target.value.toUpperCase())} />}</Field>
    </div>
    <button className="btn ghost" style={{ alignSelf: 'flex-start' }} disabled={busy} onClick={() => run(async () => { await put('/billing/details', { name, gstin }); onSaved() }, 'Saved.')}>Save details</button>
  </Section>
}
