import { useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { post } from '../api'
import { useAi, WeekPanel } from '../ai'
import { Page } from '../Shell'
import { addDays, fmtDate, hrs, isAdmin, isLead, todayIso, useAction, useAuth, useData, useDirectory, weekNumber, weekStartOf } from '../lib'
import type { WeeklyReport } from '../types'
import { Avatar, Bar, Empty, ErrorState, Icon, Loading, Pill, Section } from '../ui'

export default function Report() {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const [params, setParams] = useSearchParams()
  const weekStart = params.get('week') ?? weekStartOf(todayIso())
  const { data, error, loading, reload } = useData<{ report: WeeklyReport; html: string }>(`/reports/weekly?weekStart=${weekStart}`)
  const [view, setView] = useState<'report' | 'email'>('report')
  const { run, busy } = useAction()
  const { on: assistant } = useAi()
  const r = data?.report
  const pct = r?.capacity ? Math.round((r.hours / r.capacity) * 100) : 0

  return (
    <Page eyebrow={`Weekly report · Week ${weekNumber(weekStart)}`} title={r ? `${r.done} done, ${r.late} late, ${hrs(r.hours)} logged.` : 'Weekly report'}
      subtitle={`${fmtDate(weekStart)} – ${fmtDate(addDays(weekStart, 6))} · sent by email every week. Change when in Settings.`}
      actions={<>
        {isAdmin(me) && <button className="btn light" disabled={busy} onClick={() => run(() => post('/reports/weekly/test'), 'Test report sent to your inbox.')}><Icon name="send" />Send me a test</button>}
        <Link to="/settings/report" className="btn on-dark-ghost">Report settings</Link>
      </>}>
      <div className="spread">
        <div className="chips">
          <button className={'chip' + (view === 'report' ? ' on' : '')} onClick={() => setView('report')}>Report</button>
          <button className={'chip' + (view === 'email' ? ' on' : '')} onClick={() => setView('email')}>Email preview</button>
        </div>
        <div className="chips">
          <button className="chip" onClick={() => setParams({ week: addDays(weekStart, -7) })}>← Prev</button>
          <button className="chip" disabled={weekStart >= weekStartOf(todayIso())} onClick={() => setParams({ week: addDays(weekStart, 7) })}>Next →</button>
        </div>
      </div>
      {loading && !data ? <Loading /> : error ? <ErrorState error={error} retry={reload} /> : r && (view === 'email' ? (
        <section className="panel" style={{ alignItems: 'center' }}>
          <iframe title="Weekly report email preview" srcDoc={data!.html} sandbox="" style={{ width: '100%', maxWidth: 680, height: 1100, border: 0, borderRadius: 20, background: '#fff' }} />
        </section>
      ) : <>
        <div className="row">
          <div className="tile mint" style={{ minHeight: 0 }}><div className="label">Tasks done</div><div className="big-num">{r.done}</div><div className="small">{r.done - r.doneLastWeek >= 0 ? '+' : ''}{r.done - r.doneLastWeek} vs last week</div></div>
          <div className={`tile ${r.late ? 'coral' : 'sand'}`} style={{ minHeight: 0 }}><div className="label">Late</div><div className="big-num">{r.late}</div><div className="small">open past their due date</div></div>
          <div className="tile lavender" style={{ minHeight: 0 }}><div className="label">Hours</div><Bar value={pct} label="Hours of capacity" /><div className="big-num">{hrs(r.hours)}</div><div className="small">of {hrs(r.capacity)} ({pct}%)</div></div>
          <div className="tile yellow" style={{ minHeight: 0 }}><div className="label">Due next week</div><div className="big-num">{r.dueNextWeek}</div></div>
        </div>
        {r.summary.length > 0 && <Section title="In short">{r.summary.map((s, i) => <p key={i} style={{ margin: 0 }}>• {s}</p>)}</Section>}
        {assistant && isLead(me) && <WeekPanel key={weekStart} weekStart={weekStart} />}
        <Section title="People" white>
          {r.people.length === 0 ? <Empty title="No hours to show">Under your privacy settings you can see only your own hours, or no one has logged time yet.</Empty> : (
            <div style={{ overflowX: 'auto' }} tabIndex={0} role="region" aria-label="Hours by person, scrolls sideways">
              <p className="small muted phone-only" style={{ margin: 0, position: 'sticky', left: 0 }}>Swipe the table sideways to see more.</p>
              <table className="grid-week">
                <thead><tr><th>Person</th><th className="num">Hours</th><th className="num">Done</th><th className="num">Late</th><th>Timesheet</th></tr></thead>
                <tbody>{r.people.map(p => { const m = byId(p.memberId); return (
                  <tr key={p.memberId}>
                    <td><span style={{ display: 'flex', gap: 10, alignItems: 'center' }}><Avatar name={p.name} color={m?.avatarColor} size={28} />{p.name}</span></td>
                    <td className="num"><Pill tone={p.overtime ? 'coral' : 'lavender'}>{hrs(p.hours)} / {hrs(p.expected)}</Pill></td>
                    <td className="num">{p.done}</td><td className="num">{p.late ? <Pill tone="coral">{p.late}</Pill> : 0}</td>
                    <td><Pill tone={p.timesheet === 'Approved' ? 'mint' : p.timesheet === 'Submitted' ? 'lavender' : p.timesheet === 'Returned' ? 'coral' : 'yellow'}>{p.timesheet === 'Draft' ? 'Not sent' : p.timesheet}</Pill></td>
                  </tr>)})}</tbody>
              </table>
            </div>)}
          <p className="small muted" style={{ margin: 0 }}>Overtime is shown in coral, so managers can step in before people burn out. The limit is set in Settings.</p>
        </Section>
        {r.nextWeek.length > 0 && <Section title="Coming up next week">{r.nextWeek.map((n, i) => <div key={i} className="card spread"><span>{n.title} <span className="small muted">· {n.person}</span></span><Pill tone="yellow">{fmtDate(n.due)}</Pill></div>)}</Section>}
      </>)}
    </Page>
  )
}
