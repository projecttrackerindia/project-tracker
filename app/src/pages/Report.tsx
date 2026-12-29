import { useState } from 'react'
import { Link } from 'react-router-dom'
import { post } from '../api'
import { useAi, WeekPanel } from '../ai'
import { matches, Menu, Segmented } from '../controls'
import { h, SHEET_LABEL, SHEET_TONE, usePhone, useWeekParam, weekLabel } from '../hours'
import { askWho, can, fmtDate, isLead, runsTeam, shortDay, todayIso, useAction, useAuth, useData, useDirectory, weekNumber, weekStartOf } from '../lib'
import { useShown } from '../lists'
import { SearchBox } from '../settings-ui'
import { Page } from '../Shell'
import type { PersonWeek, WeeklyReport } from '../types'
import { Avatar, Bar, Empty, ErrorState, Icon, Pill, Section } from '../ui'
import { Stat, WeekPicker } from '../week'

type Key = 'name' | 'hours' | 'done' | 'late' | 'timesheet'
const COLS: [Key, string][] = [['name', 'Person'], ['hours', 'Hours'], ['done', 'Done'], ['late', 'Late'], ['timesheet', 'Timesheet']]

export default function Report() {
  const { me } = useAuth()
  const { weekStart, setWeek, params, setParams } = useWeekParam()
  const { data, error, reload } = useData<{ report: WeeklyReport; html: string }>(`/reports/weekly?weekStart=${weekStart}`)
  const view = params.get('view') === 'email' ? 'email' : 'report'
  const setView = (v: string) => setParams(p => { const n = new URLSearchParams(p); if (v === 'email') n.set('view', v); else n.delete('view'); return n }, { replace: true })
  const { run } = useAction()
  const { on: assistant } = useAi()
  const [writing, setWriting] = useState(false)
  const r = data?.report
  if (!can(me, 'report.see')) return <Page title="Report"><Empty title="The report isn't part of your role" action={<Link to="/my-work" className="btn">See your own week</Link>}>{askWho(me)}</Empty></Page>
  const pct = r?.capacity ? Math.round((r.hours / r.capacity) * 100) : 0, diff = r ? r.done - r.doneLastWeek : 0

  return (
    <Page title="Weekly report" subtitle={`Week ${weekNumber(weekStart)}, ${weekLabel(weekStart)}`}
      actions={<><button className="btn light" onClick={() => { setView('report'); setTimeout(() => window.print(), 50) }}>Print or save as PDF</button>
        {assistant && isLead(me) && <button type="button" className="btn on-dark-ghost" onClick={() => { setView('report'); setWriting(true) }}><Icon name="spark" />AI summary</button>}
        {can(me, 'workspace.settings') && <Menu label="More" className="icon-btn" button={<Icon name="more" />} items={[
          { label: 'Send me a test email', hint: 'This week, to your inbox', icon: 'send', onClick: () => run(() => post('/reports/weekly/test'), 'Test report sent to your inbox.') },
          { label: 'Report settings', hint: 'Who gets it, and when', icon: 'settings', to: '/settings/report' }]} />}</>}>
      <div className="tm-tools report"><Segmented label="Report view" value={view} onChange={setView} options={[{ value: 'report', label: 'Report' }, { value: 'email', label: 'Email preview' }]} />
        <WeekPicker weekStart={weekStart} onChange={setWeek} /></div>
      {!r ? error ? <ErrorState error={error} retry={reload} /> : <div className="stack" role="group" aria-busy="true" aria-label="Loading"><div className="tm-stats">{[0, 1, 2, 3].map(i => <div key={i} className="skeleton" style={{ height: 92 }} />)}</div><div className="skeleton" style={{ height: 380 }} /></div>
        : view === 'email' ? <section className="panel tm-email" aria-label="Email preview"><p className="small muted tm-p">This is what people get in their inbox.</p>
          <iframe title="Weekly report email preview" srcDoc={data!.html} sandbox="" /></section>
          : <>
            <section className="tm-stats" aria-label="The week in numbers">
              <Stat tone="mint" to="/tasks?status=Done" label="Tasks done" value={r.done} note={diff === 0 ? 'Same as the week before' : `${Math.abs(diff)} ${diff > 0 ? 'more' : 'fewer'} than the week before`} />
              <Stat tone={r.late ? 'coral' : 'sand'} to="/tasks?overdue=1" label="Late tasks" value={r.late} note={r.late ? 'Open past their due date' : 'None right now'} />
              <Stat tone="lavender" to={`/time?${runsTeam(me) ? 'tab=team&' : ''}week=${weekStart}`} label="Hours" value={h(r.hours)} bar={pct} note={`of ${h(r.capacity)}`} />
              <Stat tone="yellow" to="/calendar" label={weekStart === weekStartOf(todayIso()) ? 'Due next week' : 'Due the week after'} value={r.dueNextWeek} note={r.dueNextWeek ? 'See them in the calendar' : 'Nothing planned yet'} />
            </section>
            <div className={r.summary.length && r.nextWeek.length ? 'tm-cols even' : 'tm-cols one'}>
              {r.summary.length > 0 && <Section title="In short"><ul className="plain tm-points">{r.summary.map((s, i) => <li key={i}>{s}</li>)}</ul></Section>}
              {r.nextWeek.length > 0 && <Section title="Coming up"><div className="tm-list">{r.nextWeek.map((n, i) => <div key={i} className="tm-row two"><span className="tm-name"><b>{n.title}</b><small>{n.person}</small></span><Pill tone="yellow">{shortDay(n.due)} {fmtDate(n.due)}</Pill></div>)}</div></Section>}
            </div>
            <People people={r.people} now={weekStart === weekStartOf(todayIso())} />
            {assistant && isLead(me) && <WeekPanel key={weekStart} weekStart={weekStart} go={writing} onGone={() => setWriting(false)} />}
          </>}
    </Page>
  )
}

/** `now`: in the week that is still running, a timesheet that isn't sent is normal, so it gets no colour. */
function People({ people, now }: { people: PersonWeek[]; now: boolean }) {
  const { byId } = useDirectory()
  const phone = usePhone()
  const [[key, up], setSort] = useState<[Key, boolean]>(['hours', false])
  const rows = [...people].sort((a, b) => {
    const x = a[key], y = b[key], d = typeof x === 'number' && typeof y === 'number' ? x - y : String(x).localeCompare(String(y))
    return (up ? d : -d) || a.name.localeCompare(b.name)
  })
  const [q, setQ] = useState('')
  const [some, more] = useShown(matches(rows, q, p => p.name), 50, q + key + up, 'people')
  const name = (p: PersonWeek) => <Link to={`/tasks?assignee=${p.memberId}`} className="tm-open"><Avatar name={p.name} color={byId(p.memberId)?.avatarColor} size={32} /><span>{p.name}</span></Link>
  const hours = (p: PersonWeek) => <span className="tm-goal"><Bar value={p.expected ? (p.hours / p.expected) * 100 : 0} grey label={`Hours of ${p.name}`} /><span className="small">{h(p.hours)} of {h(p.expected)}</span>{p.overtime && <Pill tone="coral">Overtime</Pill>}</span>
  const sheet = (p: PersonWeek) => <Pill tone={p.timesheet === 'Draft' && now ? 'plain' : SHEET_TONE[p.timesheet]}>{SHEET_LABEL[p.timesheet] ?? p.timesheet}</Pill>
  return <Section title="People" action={people.length > 9 && <SearchBox label="Find a person" placeholder="Find a person" value={q} onChange={setQ} />}>
    {people.length === 0 ? <Empty title="No hours to show">Under your privacy settings you can see only your own hours, or no one has logged time yet.</Empty>
      : some.length === 0 ? <p className="muted tm-p">No one matches “{q.trim()}”.</p>
      : phone ? <div className="tm-list">{some.map(p => <div key={p.memberId} className="tm-team-card">{name(p)}{hours(p)}<span className="spread"><span className="small muted">{p.done} done, {p.late} late</span>{sheet(p)}</span></div>)}</div>
        : <div className="tm-grid-wrap"><table className="tm-grid people"><thead><tr>{COLS.map(([k, label]) => <th key={k} scope="col" className={k} aria-sort={k === key ? (up ? 'ascending' : 'descending') : undefined}>
          <button type="button" onClick={() => setSort(([o, u]) => [k, o === k ? !u : k === 'name' || k === 'timesheet'])}>{label}<span className={'tm-sort' + (k === key ? ' on' : '') + (up ? ' up' : '')}><Icon name="down" size={14} /></span></button></th>)}</tr></thead>
          <tbody>{some.map(p => <tr key={p.memberId}><th scope="row">{name(p)}</th><td className="hours">{hours(p)}</td><td className="done">{p.done}</td><td className="late">{p.late ? <Link to={`/tasks?assignee=${p.memberId}&overdue=1`} className="pill coral tm-pill-link">{p.late}</Link> : 0}</td><td className="timesheet">{sheet(p)}</td></tr>)}</tbody></table></div>}
    {more}
  </Section>
}
