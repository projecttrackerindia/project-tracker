import { useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { del, post, put } from '../api'
import { MONTHS, useOfficeName } from '../calendar/data'
import { Checkbox, DatePicker, matches, Select, useConfirm } from '../controls'
import { FestivalThumb } from '../FestivalArt'
import { changed, fmtDate, fmtDay, can, parseDate, shortDay, todayIso, useAction, useAuth, useData } from '../lib'
import { SearchBox } from '../settings-ui'
import { Page } from '../Shell'
import type { Festival, Holiday, HolidayList, Office, WorkspaceSettings } from '../types'
import { Empty, ErrorState, Field, Icon, Loading, Modal, Pill, Section, SwitchRow } from '../ui'

export default function Holidays() {
  const { me } = useAuth()
  const admin = can(me, 'places.manage'), today = todayIso(), now = Number(today.slice(0, 4))
  const [params, setParams] = useSearchParams()
  const asked = Number(params.get('year')), year = asked > 1999 && asked < 2101 ? asked : now
  const setYear = (y: number) => setParams(y === now ? {} : { year: String(y) }, { replace: true })
  const { data, error, loading, reload } = useData<Holiday[]>(`/holidays?year=${year}`)
  const { data: thisYear } = useData<Holiday[]>(`/holidays?year=${now}`)
  const { data: offices } = useData<Office[]>('/offices')
  const { data: festivals, reload: reloadThemes } = useData<Festival[]>('/festivals')
  const { data: ws, setData: setWs } = useData<WorkspaceSettings>('/workspace')
  const [adding, setAdding] = useState(false), [picking, setPicking] = useState(false)
  const { run } = useAction()
  const confirm = useConfirm(), office = useOfficeName()
  // Until another year arrives the last one is still here; its months must not show under the new heading.
  const list = data && (data.length === 0 || data[0].date.startsWith(String(year))) ? data : null
  const [q, setQ] = useState('')
  const next = thisYear?.find(h => h.date >= today)
  const remove = async (h: Holiday) => {
    if (await confirm({ title: `Remove ${h.name}?`, body: `${fmtDay(h.date)} becomes a normal day for ${h.officeId ? office(h.officeId) : 'everyone'}.`, confirm: 'Remove', danger: true }))
      run(async () => { await del(`/holidays/${h.id}`); changed() }, `${h.name} removed.`)
  }
  const states = (f: Festival) => (f.stateCodes.length ? `Offices in ${f.stateCodes.join(', ')}` : 'All offices')

  return (
    <Page back={{ to: '/calendar', label: 'Calendar' }} title="Holidays & festivals" subtitle={next ? `Next: ${next.name}, ${fmtDay(next.date)}` : 'Days off lower the hours target by themselves'}
      actions={admin && <><button className="btn light" onClick={() => setAdding(true)}><Icon name="plus" />Add holiday</button><button className="btn on-dark-ghost" onClick={() => setPicking(true)}>Pick from a list</button></>}>
      <Section title={String(year)} white action={<span className="lv-nav">
        {list && <span className="small muted">{list.filter(h => h.isDayOff).length} days off</span>}
        <button type="button" className="round-btn" aria-label={`Show ${year - 1}`} onClick={() => setYear(year - 1)}><Icon name="left" /></button>
        <button type="button" className="round-btn" aria-label={`Show ${year + 1}`} onClick={() => setYear(year + 1)}><Icon name="right" /></button></span>}>
        {(list?.length ?? 0) > 20 && <SearchBox label="Find a holiday" placeholder="Find a holiday or office" value={q} onChange={setQ} />}
        {error && !list ? <ErrorState error={error} retry={reload} /> : list?.length === 0 && !loading ? <Empty title={`No holidays in ${year} yet`} action={admin && <button className="btn" onClick={() => setAdding(true)}><Icon name="plus" />Add holiday</button>}>{admin ? 'Add your holiday list so nobody looks behind on a day off.' : 'An admin adds the holiday list for the year.'}</Empty>
          : <div className="hol-year" aria-busy={!list || undefined}>{MONTHS.map((name, m) => { const here = (list && matches(list, q, h => `${h.name} ${h.officeId ? office(h.officeId) : ''}`))?.filter(h => parseDate(h.date).getMonth() === m).sort((a, b) => (a.date < b.date ? -1 : 1)) ?? []; if (q.trim() && !here.length) return null; return (
            <section key={name} className={'hol-month' + (here.length ? '' : ' none')} aria-label={`${name} ${year}`}>
              <h3>{name}</h3>
              {here.map(h => { const wd = parseDate(h.date).getDay(); return (
                <div key={h.id} className={'hol-row' + (h.date < today ? ' past' : '') + (h.isDayOff ? '' : ' optional')}>
                  <Link className="hol-date" to={`/calendar?view=month&date=${h.date}`} aria-label={`${fmtDay(h.date)}, open in calendar`}><b>{parseDate(h.date).getDate()}</b><small>{shortDay(h.date)}</small></Link>
                  <span className="lv-text"><b>{h.name}</b><small>{h.officeId ? office(h.officeId) : 'All offices'}{h.isDayOff ? wd === 1 || wd === 5 ? ' · Long weekend' : '' : ' · Optional'}</small></span>
                  {admin && <button type="button" className="round-btn hol-x" aria-label={`Remove ${h.name}`} title="Remove" onClick={() => remove(h)}><Icon name="x" size={14} /></button>}
                </div>) })}
              {!here.length && <p className="small muted">{list ? 'No holidays' : ' '}</p>}
            </section>) })}</div>}
      </Section>

      <Section title="Festival themes">
        <p className="muted hol-intro">On the day and the day before, the header wears the festival's scene for offices in those states. Point at a picture, or tap it, to see it move.</p>
        {!festivals ? <Loading rows={2} /> : <div className="fest-grid">{festivals.map(f => (
          <div key={f.key} className={'card hol-fest' + (f.enabled ? '' : ' off')}>
            <FestivalThumb festivalKey={f.key} />
            <div className="hol-garland" aria-hidden="true">{f.garland.map((c, i) => <span key={i} style={{ background: c }} />)}</div>
            {admin && ws ? <SwitchRow title={f.name} desc={states(f)} checked={f.enabled} onChange={on => run(async () => {
              setWs(await put('/workspace', { ...ws, disabledFestivals: on ? ws.disabledFestivals.filter(k => k !== f.key) : [...ws.disabledFestivals, f.key] })); reloadThemes()
            })} /> : <div className="hol-fest-name"><span><b>{f.name}</b><small>{states(f)}</small></span>{!f.enabled && <Pill tone="sand">Off</Pill>}</div>}
          </div>))}</div>}
      </Section>
      {picking && <PickHolidays offices={offices ?? []} onClose={() => setPicking(false)} onDone={y => { changed(); setYear(y) }} />}
      {adding && <AddHoliday first={year === now ? today : `${year}-01-01`} offices={offices ?? []} festivals={festivals ?? []} onClose={() => setAdding(false)} onDone={d => { changed(); setYear(Number(d.slice(0, 4))) }} />}
    </Page>
  )
}

/** Government lists by state. Dates that move are marked, and days someone already has are left out. */
function PickHolidays({ offices, onClose, onDone }: { offices: Office[]; onClose: () => void; onDone: (year: number) => void }) {
  const { data: lists, error, reload } = useData<HolidayList[]>('/holidays/lists')
  const { run, busy } = useAction()
  const [officeId, setOffice] = useState(offices[0]?.id ?? ''), [code, setCode] = useState<string | null>(null)
  const [off, setOff] = useState<Set<string>>(new Set())
  const state = offices.find(o => o.id === officeId)?.stateCode
  const list = lists?.find(l => l.code === (code ?? state)) ?? (code ? undefined : lists?.[0])
  const { data: had } = useData<Holiday[]>(list ? `/holidays?year=${list.year}` : null)
  const taken = new Set((had ?? []).filter(h => h.isDayOff && (!h.officeId || h.officeId === officeId)).map(h => h.date))
  const id = (d: HolidayList['days'][number]) => d.date + d.name
  const chosen = list?.days.filter(d => !taken.has(d.date) && !off.has(id(d))) ?? []
  return <Modal title="Pick holidays from a list" onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>Cancel</button>
    <button className="btn" disabled={busy || !list || !had || !chosen.length} onClick={() => run(async () => { await post('/holidays/many', { officeId: officeId || null, days: chosen }); onDone(list!.year); onClose() }, 'Holidays added.')}>Add {chosen.length || ''} {chosen.length === 1 ? 'day' : 'days'}</button></>}>
    {error ? <ErrorState error={error} retry={reload} /> : !lists ? <Loading rows={3} /> : <>
      <div className="form-grid two"><Field label="Government list">{i => <Select id={i} value={list?.code ?? ''} onChange={c => { setCode(c); setOff(new Set()) }} options={lists.map(l => ({ value: l.code, label: l.name, hint: String(l.year) }))} />}</Field>
        <Field label="Applies to">{i => <Select id={i} value={officeId} onChange={setOffice} options={[{ value: '', label: 'All offices' }, ...offices.map(o => ({ value: o.id, label: o.city }))]} />}</Field></div>
      {list && <><p className="small muted hol-intro">{list.source}. Festivals follow the moon or a notice: compare the marked days with your state's order before you rely on them. States whose list we couldn't confirm are not here.</p>
        <ul className="hol-pick">{list.days.map(d => { const has = taken.has(d.date); return <li key={id(d)}><Checkbox disabled={has} checked={!has && !off.has(id(d))} onChange={on => setOff(o => { const n = new Set(o); if (on) n.delete(id(d)); else n.add(id(d)); return n })}><b>{d.name}</b> <span className="muted">{fmtDay(d.date)}</span></Checkbox>{has ? <Pill>Already there</Pill> : d.check && <Pill tone="yellow">Check the date</Pill>}</li> })}</ul></>}
    </>}
  </Modal>
}

function AddHoliday({ first, offices, festivals, onClose, onDone }: { first: string; offices: Office[]; festivals: Festival[]; onClose: () => void; onDone: (date: string) => void }) {
  const [v, setV] = useState({ name: '', date: first, officeId: '', isDayOff: true, festivalKey: '' })
  const { run, busy } = useAction()
  const theme = (key: string) => setV(o => ({ ...o, festivalKey: key, name: !o.name.trim() || festivals.some(f => f.name === o.name) ? festivals.find(f => f.key === key)?.name ?? '' : o.name }))
  return (
    <Modal title="Add a holiday" onClose={onClose} guard footer={<><button type="button" className="btn ghost" onClick={onClose}>Cancel</button><button className="btn" form="holiday-form" disabled={busy || !v.name.trim() || !v.date}>Add</button></>}>
      <form id="holiday-form" className="stack hol-form" onSubmit={e => { e.preventDefault(); run(async () => { await post('/holidays', { ...v, name: v.name.trim(), officeId: v.officeId || null, festivalKey: v.festivalKey || null }); onDone(v.date); onClose() }, `${v.name.trim()} added for ${fmtDate(v.date)}.`) }}>
        <Field label="Name">{id => <input id={id} className="input big" value={v.name} maxLength={80} autoFocus onChange={e => setV({ ...v, name: e.target.value })} placeholder="e.g. Diwali" />}</Field>
        <div className="form-grid two">
          <Field label="Date" hint={v.date ? fmtDay(v.date) : undefined}>{id => <DatePicker id={id} value={v.date} required onChange={date => setV({ ...v, date })} />}</Field>
          <Field label="Applies to">{id => <Select id={id} value={v.officeId} onChange={officeId => setV({ ...v, officeId })} options={[{ value: '', label: 'All offices' }, ...offices.map(o => ({ value: o.id, label: o.city }))]} />}</Field>
        </div>
        <Field label="Festival theme" hint="Optional. Dresses up the header on the day.">{id => <Select id={id} value={v.festivalKey} onChange={theme} options={[{ value: '', label: 'No theme' }, ...festivals.map(f => ({ value: f.key, label: f.name, hint: f.stateCodes.join(', ') || undefined }))]} />}</Field>
        <SwitchRow title="Day off" desc="Turn off for an optional holiday that doesn't lower the hours target." checked={v.isDayOff} onChange={x => setV({ ...v, isDayOff: x })} />
      </form>
    </Modal>
  )
}
