import { Link, useNavigate } from 'react-router-dom'
import { post } from '../api'
import { useAi } from '../ai'
import { Page } from '../Shell'
import { fmtDay, fmtRange, firstName, hrs, isAdmin, isLead, shortDay, useAction, useAuth, useData, useDirectory, weekNumber } from '../lib'
import type { Dashboard, Project } from '../types'
import { Avatar, Bar, Empty, ErrorState, Icon, Loading, Pill, Section, Tile } from '../ui'

export function healthPill(p: Project) {
  if (p.health === 'Late') return <Pill tone="coral">Late</Pill>
  if (p.health === 'AtRisk') return <Pill tone="yellow">At risk</Pill>
  return <Pill tone="mint">On track</Pill>
}

export default function Home() {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const { data: d, error, loading, reload } = useData<Dashboard>('/dashboard')
  const { run, busy } = useAction()
  const nav = useNavigate()
  const { on: assistant } = useAi()

  const day = assistant && <Link to="/assistant?do=day" state={{ go: true }} className="btn on-dark-ghost"><Icon name="sun" />Start my day</Link>
  const actions = isLead(me) ? <>
    <Link to="/tasks/new" className="btn light"><Icon name="plus" />New task</Link>
    <Link to="/report" className="btn on-dark-ghost">Weekly report</Link>
    {day}
  </> : <><Link to="/time" className="btn light"><Icon name="clock" />Log time</Link>{day}</>

  if (loading && !d) return <Page eyebrow="Loading" title="Good to see you." compact><Loading rows={2} /></Page>
  if (error || !d) return <Page title="Home" compact>{error && <ErrorState error={error} retry={reload} />}</Page>

  const pct = d.capacity ? Math.round((d.hours / d.capacity) * 100) : 0
  const noProjects = d.projects.length === 0

  return (
    <Page eyebrow={`${fmtDay(d.today)} · Week ${weekNumber(d.today)}`} title={d.headline}
      subtitle={`${hrs(d.hours)} of ${hrs(d.capacity)} logged · ${d.done} tasks done this week`} actions={actions}>
      {noProjects && !isLead(me) && (
        <Empty title="No projects yet">Once a lead adds you to a project, your tasks show up here and in My work. Meanwhile you can log time and message your team.</Empty>
      )}
      {noProjects && isLead(me) && (
        <Empty title="Let's set up your first project"
          action={<div className="chips">
            {isLead(me) && <Link to="/projects/new" className="btn"><Icon name="plus" />Create a project</Link>}
            {isLead(me) && <button className="btn ghost" disabled={busy} onClick={() => run(async () => { const r = await post<{ id: string }>('/sample-project'); nav(`/tasks?project=${r.id}`) }, 'Sample project added. Explore, then archive it when you are done.')}>Try a sample project</button>}
            {isAdmin(me) && <Link to="/settings/team" className="btn ghost">Invite your team</Link>}
          </div>}>
          A project holds tasks, the people working on them, and the hours they log. Start with a real one, or look around a sample first.
        </Empty>
      )}

      <section aria-label="This week at a glance" className="row">
        <Tile tone={d.overdueCount ? 'coral' : 'sand'} to="/tasks?overdue=1" icon="alert" wide badge={d.overdueCount ? `Oldest: ${d.oldestOverdueDays} day${d.oldestOverdueDays === 1 ? '' : 's'}` : 'All on time'}>
          {d.overdue.length > 0 && <div className="stack" style={{ gap: 8 }}>
            {d.overdue.map(t => <span key={t.id} className="tile-line">{t.title}<b>{firstName(byId(t.assigneeMemberId)?.name) || 'No one'} · {t.daysLate}d</b></span>)}
          </div>}
          <div><div className="big-num">{d.overdueCount} overdue</div>
            <div className="small" style={{ marginTop: 6 }}>{d.overdueCount > 3 ? `+ ${d.overdueCount - 3} more · see all` : d.overdueCount ? 'See all' : 'Nothing is late. Nice.'}</div></div>
        </Tile>
        <Tile tone="yellow" to="/tasks?dueThisWeek=1" icon="calendar" badge={d.nextDue ? `Next: ${shortDay(d.nextDue)}` : 'Clear week'}>
          <div><div className="big-num">{d.dueThisWeek}</div><div style={{ fontWeight: 500, marginTop: 6 }}>due this week</div></div>
        </Tile>
        <Tile tone="lavender" to="/time" icon="clock" badge={`${pct}% of capacity`}>
          <div className="stack"><Bar value={pct} label="Hours logged this week" />
            <div><div className="big-num">{hrs(d.hours)}</div><div style={{ fontWeight: 500, marginTop: 6 }}>logged of {hrs(d.capacity)}</div></div></div>
        </Tile>
        <Tile tone="mint" to="/tasks?status=Done" icon="check" badge={`${d.doneDiff >= 0 ? '+' : ''}${d.doneDiff} vs last week`}>
          <div><div className="big-num">{d.done}</div><div style={{ fontWeight: 500, marginTop: 6 }}>tasks done</div></div>
        </Tile>
      </section>

      <div className="row">
        <Section title="Projects" style={{ flex: '1.6 1 520px' }} action={<span className="chips">{isLead(me) && <Link to="/projects/new" className="small" style={{ fontWeight: 600 }}>+ New project</Link>}<Link to="/tasks" className="small">All tasks</Link></span>}>
          {noProjects && <p className="muted" style={{ margin: 0 }}>No projects yet.</p>}
          {d.projects.map(p => (
            <Link key={p.id} to={`/tasks?project=${p.id}`} className="list-row project-line">
              <span className="stack" style={{ gap: 2 }}><span style={{ fontWeight: 600, display: 'flex', alignItems: 'center', gap: 8 }}><span style={{ width: 10, height: 10, borderRadius: 3, background: p.color, flex: 'none' }} />{p.name}</span>
                <span className="small muted">{firstName(byId(p.leadMemberId)?.name)} · {p.openTasks} open{p.budgetWarning ? ' · budget 80% used' : ''}</span></span>
              <span className="small muted hide-phone">{fmtRange(p.startDate, p.endDate)}</span>
              <span className="hide-phone"><Bar value={p.progress} grey label={`${p.name} progress`} /></span>
              {healthPill(p)}
            </Link>
          ))}
        </Section>

        <Section title="Needs you today" style={{ flex: '1 1 340px' }}>
          {d.needs.length === 0 && <p className="muted" style={{ margin: 0 }}>Nothing waiting on you. 🎉</p>}
          {d.needs.map((n, i) => (
            <div key={i} className={`card ${n.tone}`} style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
              <span style={{ fontWeight: 600 }}>{n.text}</span>
              <Link to={n.link} className="btn small" style={{ alignSelf: 'flex-start' }}>{n.action}</Link>
            </div>
          ))}
          {d.summary.length > 0 && <div className="card stack" style={{ gap: 6 }}>
            <span className="label">This week in short</span>
            {d.summary.map((s, i) => <span key={i} className="small">{s}</span>)}
          </div>}
        </Section>
      </div>

      {d.team.length > 0 && (
        <Section title="Who's doing what" action={<Link to="/time" className="small">Team hours</Link>}>
          <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(260px, 1fr))', gap: 12 }}>
            {d.team.map(t => {
              const m = byId(t.memberId)
              return (
                <Link key={t.memberId} to={`/tasks?assignee=${t.memberId}`} className="card" style={{ display: 'flex', gap: 12, alignItems: 'center', border: t.overtime ? '2px solid var(--coral)' : undefined }}>
                  <Avatar name={t.name} color={m?.avatarColor} size={40} />
                  <span className="stack" style={{ gap: 2, minWidth: 0, flex: 1 }}>
                    <span style={{ fontWeight: 600 }}>{t.name}</span>
                    <span className="small muted" style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                      {t.timerRunning && <span className="timer-live"><span className="pulse" /> </span>}{t.working ?? 'Nothing in progress'}
                    </span>
                  </span>
                  <Pill tone={t.overtime ? 'coral' : 'lavender'}>{hrs(t.hours)}</Pill>
                </Link>
              )
            })}
          </div>
        </Section>
      )}
    </Page>
  )
}
