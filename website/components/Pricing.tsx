'use client'
import { useState } from 'react'
import { GST, mailSupport, PLANS, SITE } from '@/lib/site'
import { Icon, Ticks } from './ui'

const inr = (n: number) => '₹' + Math.round(n).toLocaleString('en-IN')

export function Plans() {
  const [yearly, setYearly] = useState(true)
  return (
    <>
      <div style={{ display: 'flex', justifyContent: 'center', marginBottom: 36 }}>
        <div className="toggle" role="group" aria-label="Billing period">
          <button aria-pressed={!yearly} onClick={() => setYearly(false)}>Monthly</button>
          <button aria-pressed={yearly} onClick={() => setYearly(true)}>Yearly <span className="save">2 months free</span></button>
        </div>
      </div>
      <div className="plans">
        {PLANS.map(p => {
          const price = yearly ? p.yearly : p.monthly
          const href = p.id === 'free' ? SITE.signUp : mailSupport(`Billing details: ${p.name} plan`)
          return (
            <article key={p.id} className={'plan' + (p.highlight ? ' hl' : '')}>
              {p.highlight && <span className="pill yellow badge" style={{ color: '#111' }}>Most popular</span>}
              <div><h3>{p.name}</h3><p className="muted small" style={{ marginTop: 6 }}>{p.for}</p></div>
              <div>
                {price === null ? <div className="price"><b style={{ fontSize: 40 }}>Custom</b></div> : (
                  <div className="price"><b>{inr(price)}</b><span className="muted small">{price ? 'per person / month' : 'forever'}</span></div>
                )}
                <p className="muted small" style={{ marginTop: 8, minHeight: 20 }}>
                  {p.limit ?? (price ? (yearly ? `Billed yearly · ${inr(price * 12)} per person` : 'Billed monthly') + ' · plus GST' : price === null ? 'For larger organisations' : '')}
                </p>
              </div>
              <a className={'btn ' + (p.highlight ? 'btn-light' : 'btn-dark')} href={href}>{p.cta}</a>
              {p.everythingIn && <p className="small" style={{ fontWeight: 600 }}>Everything in {p.everythingIn}, plus:</p>}
              <Ticks items={p.features} dark={p.highlight} />
            </article>
          )
        })}
      </div>
      <p className="muted small" style={{ textAlign: 'center', marginTop: 24 }}>All prices in Indian rupees, before 18% GST. For paid plans, email <a href={mailSupport('Billing details')}><b>{SITE.supportEmail}</b></a> and we&apos;ll send the billing details.</p>
    </>
  )
}

export function Calculator() {
  const [people, setPeople] = useState(20)
  const [plan, setPlan] = useState<'team' | 'business'>('business')
  const [yearly, setYearly] = useState(true)
  const p = PLANS.find(x => x.id === plan)!
  const perMonth = (yearly ? p.yearly! : p.monthly!) * people
  const free = people <= 5
  return (
    <div className="calc">
      <div style={{ display: 'flex', flexDirection: 'column', gap: 22 }}>
        <h3 style={{ fontSize: 32, fontWeight: 800 }}>What will it cost us?</h3>
        <label style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
          <span style={{ display: 'flex', justifyContent: 'space-between', fontWeight: 600 }}>Team size <span>{people} people</span></span>
          <input type="range" min={1} max={300} value={people} onChange={e => setPeople(Number(e.target.value))} aria-label="Number of people" />
        </label>
        <div style={{ display: 'flex', gap: 10, flexWrap: 'wrap' }}>
          <div className="toggle" role="group" aria-label="Plan">
            <button aria-pressed={plan === 'team'} onClick={() => setPlan('team')}>Team</button>
            <button aria-pressed={plan === 'business'} onClick={() => setPlan('business')}>Business</button>
          </div>
          <div className="toggle" role="group" aria-label="Billing">
            <button aria-pressed={!yearly} onClick={() => setYearly(false)}>Monthly</button>
            <button aria-pressed={yearly} onClick={() => setYearly(true)}>Yearly</button>
          </div>
        </div>
      </div>
      <div className="out" aria-live="polite">
        {free ? <>
          <span className="muted">Up to 5 people</span>
          <span className="total">Free</span>
          <span className="small muted">The Free plan covers your team. Upgrade when you need approvals, leave and more.</span>
        </> : <>
          <div className="row"><span>{people} × {inr(yearly ? p.yearly! : p.monthly!)} per month</span><b>{inr(perMonth)}</b></div>
          <div className="row muted"><span>GST 18%</span><span>{inr(perMonth * GST)}</span></div>
          <div className="row" style={{ borderTop: '1px solid #eee', paddingTop: 10 }}><span>Per month, with GST</span><b>{inr(perMonth * (1 + GST))}</b></div>
          <span className="total">{inr(perMonth * 12 * (1 + GST))}<span className="muted small" style={{ fontFamily: 'var(--body)', fontWeight: 500, letterSpacing: 0 }}> a year</span></span>
          {yearly && <span className="small" style={{ background: 'var(--mint)', padding: '6px 12px', borderRadius: 999, alignSelf: 'flex-start' }}>You save {inr((p.monthly! - p.yearly!) * people * 12 * (1 + GST))} a year vs monthly</span>}
          <a className="btn btn-dark" style={{ marginTop: 6 }} href={mailSupport(`Billing details: ${p.name} plan for ${people} people`)}>Get billing details <Icon name="arrow" /></a>
          <span className="small muted">Opens an email to {SITE.supportEmail}</span>
        </>}
      </div>
    </div>
  )
}
