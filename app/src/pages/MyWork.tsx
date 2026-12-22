import { useState } from 'react'
import { Link } from 'react-router-dom'
import { post } from '../api'
import { Page } from '../Shell'
import { addDays, ago, dueLabel, firstName, fmtDay, hrs, shortDay, useAction, useAuth, useData } from '../lib'
import type { MyWork as MyWorkData } from '../types'
import { Bar, Empty, ErrorState, Icon, Loading, Pill, Section } from '../ui'
import { LogTimeModal } from './TaskDetail'

export default function MyWork() {
  const { me } = useAuth()
  const { data: d, error, loading, reload } = useData<MyWorkData>('/my-work')
  const [logOpen, setLogOpen] = useState(false)
  const { run, busy } = useAction()

  if (loading && !d) return <Page compact title="My work"><Loading /></Page>
  if (error || !d) return <Page compact title="My work">{error && <ErrorState error={error} retry={reload} />}</Page>

  const pct = d.week.expected ? Math.round((d.week.logged / d.week.expected) * 100) : 0
  const max = Math.max(8, ...d.week.perDay)
  const sheet = d.timesheet.status

  return (
    <Page eyebrow={fmtDay(d.today)} title={`${d.greeting}, ${firstName(me?.name)}.`}
      subtitle={d.today3.length ? `${d.allOpen} open task${d.allOpen === 1 ? '' : 's'}. Here's what to do first.` : 'Nothing assigned to you right now.'}
      actions={<><button className="btn light" onClick={() => setLogOpen(true)}><Icon name="clock" />Log time</button><Link to="/tasks?mine=1" className="btn on-dark-ghost">All my tasks</Link></>}>
      <div className="row">
        <Section title="Do these first" style={{ flex: '1.6 1 520px' }}>
          {d.today3.length === 0 && <Empty title="You're clear">When someone gives you a task, it shows up here, most urgent first.</Empty>}
          {d.today3.map((t, i) => { const due = dueLabel(t); return (
            <Link key={t.id} to={`/tasks/${t.id}`} className="list-row" style={{ gridTemplateColumns: 'auto minmax(0,1fr) auto' }}>
              <span className="big-num" style={{ fontSize: 28, width: 32 }}>{i + 1}</span>
              <span><b>{t.title}</b><div className="small muted"><span style={{ display: 'inline-block', width: 8, height: 8, borderRadius: 2, background: t.projectColor, marginRight: 6 }} />{t.projectName}{t.checklistTotal ? ` · ${t.checklistDone}/${t.checklistTotal} steps` : ''}</div></span>
              <Pill tone={due.tone}>{due.text}</Pill>
            </Link>)})}
        </Section>
        <div className="stack" style={{ flex: '1 1 340px', gap: 16 }}>
          <div className="tile lavender" style={{ minHeight: 0 }}>
            <div className="tile-top"><span className="tile-icon"><Icon name="clock" /></span><span className="pill dark">{pct}% of your week</span></div>
            <div style={{ display: 'grid', gridTemplateColumns: 'repeat(7,1fr)', gap: 6, alignItems: 'end', height: 90 }} aria-label="Hours per day">
              {d.week.perDay.map((h, i) => (
                <div key={i} style={{ display: 'flex', flexDirection: 'column', alignItems: 'center', gap: 4 }} title={`${hrs(h)}`}>
                  <div style={{ width: '100%', height: Math.max(4, (h / max) * 70), borderRadius: 8, background: h ? 'var(--ink)' : 'rgba(255,255,255,.55)' }} />
                  <span className="small">{shortDay(addDays(d.weekStart, i)).slice(0, 2)}</span>
                </div>))}
            </div>
            <div><div className="big-num" style={{ fontSize: 36 }}>{hrs(d.week.logged)}</div><div>of {hrs(d.week.expected)}{d.week.daysAway ? ` (${d.week.daysAway} day${d.week.daysAway === 1 ? '' : 's'} off)` : ''}</div></div>
          </div>
          <div className="row">
            <div className="tile mint" style={{ minHeight: 0, flex: '1 1 140px' }}><div className="label">Done this week</div><div className="big-num">{d.doneThisWeek}</div></div>
            <div className="tile sand" style={{ minHeight: 0, flex: '1 1 140px' }}><div className="label">On time</div><div className="big-num">{d.onTimePercent}%</div><Bar value={d.onTimePercent} grey label="Tasks finished on time" /></div>
          </div>
          <div className={`card ${sheet === 'Approved' ? 'mint' : sheet === 'Returned' ? 'coral' : sheet === 'Submitted' ? 'lavender' : 'yellow'}`} style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
            <b>{sheet === 'Approved' ? 'Timesheet approved' : sheet === 'Submitted' ? 'Timesheet sent, waiting for approval' : sheet === 'Returned' ? 'Timesheet sent back' : "This week's timesheet isn't sent yet"}</b>
            {d.timesheet.note && <span className="small">“{d.timesheet.note}”</span>}
            {(sheet === 'Draft' || sheet === 'Returned') && d.week.logged > 0 && <button className="btn small" style={{ alignSelf: 'flex-start' }} disabled={busy}
              onClick={() => run(async () => { await post('/timesheets/submit', { weekStart: d.weekStart }); reload() }, 'Timesheet sent.')}>Send timesheet</button>}
          </div>
        </div>
      </div>
      <Section title="For you" action={<Link to="/notifications" className="small">All notifications</Link>}>
        {d.forYou.length === 0 ? <p className="muted" style={{ margin: 0 }}>No new mentions or comments.</p> : d.forYou.map(n => (
          <Link key={n.id} to={n.link || '/notifications'} className="card" style={{ display: 'flex', justifyContent: 'space-between', gap: 12 }}>
            <span><b>{n.title}</b>{n.body && <div className="small muted">{n.body}</div>}</span><span className="small muted">{ago(n.createdAt)}</span>
          </Link>))}
      </Section>
      {logOpen && <LogTimeModal onClose={() => setLogOpen(false)} onSaved={reload} />}
    </Page>
  )
}
