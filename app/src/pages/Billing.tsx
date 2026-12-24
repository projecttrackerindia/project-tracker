/* oxlint-disable react/jsx-key -- Table gives every cell its own key */
import { inApp } from '../phone'
import { useEffect, useRef, useState } from 'react'
import { ApiError, post, put } from '../api'
import { fmtMoment, inr, planName, useAction, useData } from '../lib'
import { NumberField, Segmented, useConfirm } from '../controls'
import { Table } from '../settings-ui'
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
type Period = 'yearly' | 'monthly'
/** How much cheaper a year is, in whole percent. */
const saving = (plans: Plan[]) => (plans.length ? Math.max(0, Math.min(...plans.map(p => Math.round((1 - p.yearly / p.monthly) * 100)))) : 0)
const periods = (off: number) => [{ value: 'yearly' as const, label: off > 0 ? `Yearly, save ${off}%` : 'Yearly' }, { value: 'monthly' as const, label: 'Monthly' }]
const live = (s: Sub) => ['active', 'pending', 'authenticated'].includes(s.status)

export default function Billing() {
  const { data: v, setData, error, reload } = useData<View>('/billing')
  const [choose, setChoose] = useState<Plan | null>(null)
  const [picked, setPeriod] = useState<Period | null>(null)
  const confirm = useConfirm()
  const { run, busy } = useAction()
  if (error && !v) return <ErrorState error={error} retry={reload} />
  if (!v) return <Loading rows={2} />
  const renewing = v.subscriptions.find(s => live(s) && !s.cancelAtPeriodEnd)
  const failed = v.subscriptions.find(s => s.status === 'pending' || s.status === 'halted')
  const seats = v.current.seats
  const app = inApp() // the app stores don't allow buying or prices here, nor a link to where to buy
  const stop = async () => {
    if (!await confirm({ title: 'Cancel renewal?', body: `You won't be charged again. Your plan keeps working until ${fmtMoment(v.current.until)}, then you move to Free. Nothing is deleted.`, confirm: 'Cancel renewal', cancel: 'Keep my plan', danger: true })) return
    const r = await run(() => post<View>('/billing/cancel'), 'Renewal cancelled.'); if (r) setData(r)
  }
  const off = saving(v.plans)
  // Someone who pays monthly sees monthly prices first.
  const period: Period = picked ?? (v.subscriptions.find(live)?.period === 'monthly' ? 'monthly' : 'yearly')
  const upcoming = renewing && renewing.startsAt && new Date(renewing.startsAt) > new Date() ? renewing : undefined

  return <>
    {v.testMode && <div className="card yellow"><b>Test mode.</b> No real money moves.</div>}
    {failed && <div className="card coral" role="alert"><b>The last renewal payment didn't go through.</b> {failed.status === 'pending' ? 'Razorpay is trying again and has emailed you a link to pay another way.' : (app ? 'Your plan ends if it is not paid.' : 'Choose a plan below to pay again.')}</div>}

    <Section title="Your plan" white action={<Pill tone={v.current.source === 'free' ? 'sand' : 'mint'}>{planName(v.current.plan)}</Pill>}>
      <div className="s-meter"><div className="spread"><b>{v.people} {v.people === 1 ? 'person' : 'people'}</b><span className="muted">{seats === null ? 'No limit' : `of ${seats}`}</span></div>
        {seats !== null && <Bar label="Seats used" grey value={(v.people / seats) * 100} />}</div>
      <p className="s-flat">
        {v.current.source === 'free' && `Free for up to ${v.freeSeats} people. Every feature is included.`}
        {v.current.source === 'granted' && (v.current.until ? `Given by Project Tracker until ${fmtMoment(v.current.until)}.` : 'Given by Project Tracker.')}
        {v.current.source === 'paid' && !upcoming && renewing && <>Renews on <b>{fmtMoment(renewing.paidThrough)}</b> for {inr(renewing.amountPaise)}, {renewing.period}.</>}
        {v.current.source === 'paid' && !renewing && <>Paid until <b>{fmtMoment(v.current.until)}</b>. It will not renew; after that you are on Free.</>}
        {upcoming && <>From <b>{fmtMoment(upcoming.startsAt)}</b>: {planName(upcoming.plan)} for {upcoming.seats} people, {inr(upcoming.amountPaise)} {upcoming.period}.</>}
      </p>
      {seats !== null && v.people > seats && <p className="s-flat"><b>You have more people than your plan covers.</b> Everyone can keep working, but you can't invite anyone until you add seats.</p>}
      {renewing && <button className="btn ghost small s-start" disabled={busy} onClick={stop}>Cancel renewal</button>}
    </Section>

    {app ? <p className="small muted s-flat">Plans can't be changed in this app.</p> : <Section title={v.current.source === 'paid' ? 'Change plan or seats' : 'Choose a plan'} white action={<Segmented label="Billing period" value={period} onChange={setPeriod} options={periods(off)} />}>
      <div className="s-plans">
        {v.plans.map(p => { const mine = v.current.plan === p.id && v.current.source === 'paid', pct = Math.round((1 - p.yearly / p.monthly) * 100); return <div key={p.id} className={'s-plan' + (p.id === 'team' ? ' best' : '')}>
          <div className="spread"><h3>{p.name}</h3>{mine && <span className="pill dark">Your plan</span>}</div>
          <p className="s-flat"><span className="plan-price">₹{period === 'yearly' ? p.yearly : p.monthly}</span> per person a month</p>
          <p className="small s-flat">{period === 'yearly' ? `₹${(p.yearly * 12).toLocaleString('en-IN')} per person, paid once a year.${pct > 0 ? ` You save ${pct}%.` : ''}` : `Paid every month.${pct > 0 ? ` Yearly is ₹${p.yearly}.` : ''}`}{v.gstPercent > 0 && ` Plus ${v.gstPercent}% GST.`}</p>
          <p className="small s-flat">{FOR[p.id]}</p>
          {v.online ? <button className={'btn' + (p.id === 'team' ? '' : ' ghost')} onClick={() => setChoose(p)}>{mine ? 'Change seats' : `Choose ${p.name}`}</button>
            : <a className="btn" href={`mailto:support@projecttracker.in?subject=${encodeURIComponent(p.name + ' plan')}`}>Email support</a>}
        </div> })}
      </div>
      <p className="small muted s-flat"><Icon name="lock" size={13} /> You pay on Razorpay's own page by UPI, card or net banking. Card and UPI details never reach us. More than 200 people or special needs? <a href="mailto:support@projecttracker.in?subject=Enterprise%20plan">Ask about Enterprise</a>.</p>
    </Section>}

    <Details v={v} onSaved={reload} />

    <Section title="Payments" white>
      {v.payments.length === 0 ? <p className="muted s-flat">No payments yet.</p>
        : <Table label="Payments" cols={[{ label: 'Paid on', width: '30%' }, { label: 'Reference', width: '45%' }, { label: 'Amount', num: true }]}
          rows={v.payments.map(p => ({ key: p.id, cells: [fmtMoment(p.paidAt), <span className="muted s-cut">{p.id}</span>, <b>{inr(p.amountPaise)}</b>] }))} />}
      {v.payments.length > 0 && <p className="small muted s-flat">Razorpay emails a receipt for each payment. For a tax invoice, write to <a href="mailto:support@projecttracker.in?subject=Invoice">support@projecttracker.in</a>.</p>}
    </Section>

    {choose && <Checkout plan={choose} v={v} start={period} onClose={() => setChoose(null)} onView={setData} />}
  </>
}

function Checkout({ plan, v, start, onClose, onView }: { plan: Plan; v: View; start: Period; onClose: () => void; onView: (v: View) => void }) {
  const cur = v.subscriptions.find(live)
  const [period, setPeriod] = useState<Period>(start)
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
    <p className="s-flat">Thank you. {quote && !quote.appliesNow ? `Your new plan starts on ${fmtMoment(quote.startsAt)}.` : `${plan.name} is on for ${seats} people.`}</p></Modal>

  if (url) return <Modal title="Pay on Razorpay" onClose={onClose} footer={<button className="btn ghost" onClick={onClose}>Close</button>}>
    <p className="s-flat">The payment page opens in a new tab. Come back here when you're done and your plan will update by itself.</p>
    <a className="btn" href={url} target="_blank" rel="noopener noreferrer">Open the payment page <Icon name="arrow" size={16} /></a>
    <p className="small muted s-flat" role="status">Waiting for your payment…</p></Modal>

  return <Modal title={`${plan.name} plan`} onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button>
    <button className="btn" disabled={busy || !quote} onClick={async () => { const r = await run(() => post<{ url: string }>('/billing/checkout', choice)); if (r) setUrl(r.url) }}>Continue to payment</button></>}>
    <Segmented label="Billing period" value={period} onChange={setPeriod} options={[{ value: 'yearly', label: `Yearly, ₹${plan.yearly} a month` }, { value: 'monthly', label: `Monthly, ₹${plan.monthly}` }]} />
    <Field label="How many people?" hint={`You have ${v.people} now, including invitations.`} error={problem}>{id => <NumberField id={id} value={seats} onChange={setSeats} min={v.people} max={v.maxSeats} suffix="people" />}</Field>
    <div className={'s-quote' + (quote ? '' : ' waiting')} aria-live="polite">
      {!quote ? <span className="muted">{problem ? 'Fix the number above to see the price.' : 'Working out the price…'}</span> : <>
        <div className="spread"><b>{quote.dueNowPaise > 0 ? 'To pay now' : 'Nothing to pay now'}</b><b className="quote-sum">{inr(quote.dueNowPaise)}</b></div>
        <p className="small s-flat">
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
    <div className="form-grid two">
      <Field label="Company name">{id => <input id={id} className="input" value={name} maxLength={160} onChange={e => setName(e.target.value)} />}</Field>
      <Field label="GSTIN" hint="Optional. Add it before you pay.">{id => <input id={id} className="input" value={gstin} maxLength={15} autoCapitalize="characters" onChange={e => setGstin(e.target.value.toUpperCase())} />}</Field>
    </div>
    <button className="btn small s-start" disabled={busy || (name === v.billingName && gstin === v.gstin)} onClick={() => run(async () => { await put('/billing/details', { name, gstin }); onSaved() }, 'Saved.')}>Save details</button>
  </Section>
}
