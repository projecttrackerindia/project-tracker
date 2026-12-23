import { Link, useNavigate } from 'react-router-dom'
import { post } from '../api'
import { AiForYou } from '../agents'
import { useAi } from '../ai'
import { h, useRemind } from '../hours'
import { dueLabel, firstName, fmtDay, fmtRange, can, runsTeam, shortDay, useAction, useAuth, useData, useDirectory, weekNumber } from '../lib'
import { useCreate } from '../popups'
import { Page } from '../Shell'
import { Face } from '../presence'
import type { Dashboard, Project, Task } from '../types'
import { Avatar, Bar, Empty, ErrorState, Icon, Pill, Section } from '../ui'
import { Stat } from '../week'

const HEALTH: Record<Project['health'], [string, string, number]> = { Late: ['coral', 'Late', 0], AtRisk: ['yellow', 'At risk', 1], OnTrack: ['mint', 'On track', 2] }

export default function Home() {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const { data: d, error, reload } = useData<Dashboard>('/dashboard')
  const { data: late } = useData<Task[]>('/tasks?overdue=true&take=6')
  const { data: soon } = useData<Task[]>('/tasks?dueThisWeek=true&take=6')
  const { run, busy } = useAction()
  const nav = useNavigate()
  const { remind, busy: reminding } = useRemind()
  const create = useCreate()
  const { on: assistant } = useAi()
  const lead = runsTeam(me), starts = can(me, 'projects.create')

  const actions = <>
    {lead && can(me, 'tasks.create') ? <button className="btn light" onClick={() => create.task()}><Icon name="plus" />New task</button>
      : <button className="btn light" onClick={() => create.time()}><Icon name="clock" />Log time</button>}
    {assistant ? <Link to="/assistant?do=day" state={{ go: true }} className="btn on-dark-ghost"><Icon name="sun" />Start my day</Link>
      : <Link to="/my-work" className="btn on-dark-ghost">My work</Link>}
  </>

  if (!d) return <Page title={error ? 'Home' : undefined} actions={actions}>{error ? <ErrorState error={error} retry={reload} /> : <HomeWait />}</Page>

  const pct = d.capacity ? Math.round((d.hours / d.capacity) * 100) : 0
  const noProjects = d.projects.length === 0, people = d.teamCount ?? d.team.length, team = people > 1, all = d.projectCount ?? d.projects.length
  const ROWS = team ? Math.min(6, Math.max(4, d.team.length)) : 6 // both lists the same length, so neither panel is half empty
  const urgent = [...(late ?? d.overdue), ...(soon ?? [])].sort((a, b) => (a.dueDate ?? '').localeCompare(b.dueDate ?? ''))
  const total = d.overdueCount + d.dueThisWeek
  const projects = [...d.projects].sort((a, b) => HEALTH[a.health][2] - HEALTH[b.health][2] || (a.endDate ?? '9').localeCompare(b.endDate ?? '9'))
  // The reminder and approval cards lead to the exact list, not just to the Time page.
  const needs = d.needs.map(n => n.kind === 'timesheets' ? { ...n, link: '/time?tab=approve' } : n.kind === 'missing' ? { ...n, action: 'See who', link: '/time?tab=team' } : n)

  return (
    <Page eyebrow={`${fmtDay(d.today)} · Week ${weekNumber(d.today)}`} title={d.headline}
      subtitle={noProjects ? 'Set up your first project and it all starts here.' : `${h(d.hours)} of ${h(d.capacity)} logged this week.`} actions={actions}>
      {noProjects ? (starts ? <Empty title="Let's set up your first project" action={<div className="chips">
        <button className="btn" onClick={create.project}><Icon name="plus" />Create a project</button>
        <button className="btn ghost" disabled={busy} onClick={() => run(async () => { const r = await post<{ id: string }>('/sample-project'); nav(`/tasks?project=${r.id}`) }, 'Sample project added. Archive it when you are done.')}>Try a sample project</button>
        {can(me, 'people.invite') && <Link to="/settings/team" className="btn ghost">Invite your team</Link>}</div>}>
        A project holds tasks, the people working on them, and the hours they log. Start with a real one, or look around a sample first.</Empty>
        : <Empty title="No projects yet" action={<Link to="/messages" className="btn">Message your team</Link>}>Once a lead adds you to a project, your tasks show up here and in My work. Meanwhile you can log time and message your team.</Empty>)
        : <section aria-label="This week at a glance" className="tm-stats">
          <Stat tone={d.overdueCount ? 'coral' : 'sand'} to="/tasks?overdue=1" label="Late" value={d.overdueCount} note={d.overdueCount ? `Oldest by ${d.oldestOverdueDays} day${d.oldestOverdueDays === 1 ? '' : 's'}` : 'Everything is on time'} />
          <Stat tone="yellow" to="/tasks?dueThisWeek=1" label="Due this week" value={d.dueThisWeek} note={d.nextDue ? (d.nextDue === d.today ? 'Next one is today' : `Next on ${shortDay(d.nextDue)}`) : 'Nothing more due'} />
          <Stat tone="lavender" to={lead ? '/time?tab=team' : '/time'} label="Hours logged" value={h(d.hours)} bar={pct} note={`of ${h(d.capacity)}`} />
          <Stat tone="mint" to="/tasks?status=Done" label="Done this week" value={d.done} note={d.doneDiff === 0 ? 'Same as last week' : `${Math.abs(d.doneDiff)} ${d.doneDiff > 0 ? 'more' : 'fewer'} than last week`} />
        </section>}

      {needs.length > 0 && <section className="tm-needs" aria-label="Needs you">
        {needs.map((n, i) => n.remind?.length ? <div key={i} className={`tm-need ${n.tone}`}><b>{n.text}</b><span className="tm-need-do">
          <button type="button" className="btn small" disabled={reminding} onClick={() => remind(d.weekStart, n.remind!)}>Send reminder</button><Link to={n.link} className="btn ghost small">{n.action}</Link></span></div>
          : <Link key={i} to={n.link} className={`tm-need ${n.tone}`}><b>{n.text}</b><span className="btn small">{n.action}</span></Link>)}</section>}

      <AiForYou />

      {!noProjects && <div className={team ? 'tm-cols' : 'tm-cols one'}>
        <Section title="Late and due this week" action={total > 0 && <Link to={d.overdueCount ? '/tasks?overdue=1' : '/tasks?dueThisWeek=1'} className="btn ghost small">See all</Link>}>
          {total === 0 ? <div className="tm-calm"><span className="tile-icon mint"><Icon name="check" /></span><b>Nothing is late or due this week</b><span className="muted">Good time to plan what comes next.</span>
            {can(me, 'tasks.create') && <button className="btn small" onClick={() => create.task()}><Icon name="plus" size={16} />New task</button>}</div>
            : <div className="tm-list">{urgent.slice(0, ROWS).map(t => { const due = dueLabel(t), who = byId(t.assigneeMemberId); return (
              <Link key={t.id} to={`/tasks/${t.id}`} className="tm-row">
                <span className="tm-name"><b>{t.title}</b><small><i className="dot-sq" style={{ background: t.projectColor }} /><span>{t.projectName}</span></small></span>
                <span className="tm-who">{who ? <><Avatar name={who.name} color={who.avatarColor} size={24} /><span>{firstName(who.name)}</span></> : <span className="muted">No one yet</span>}</span>
                <span className="tm-end"><Pill tone={due.tone}>{due.text}</Pill></span>
              </Link>) })}
              {total > ROWS && <span className="small muted tm-more">{total - ROWS} more</span>}</div>}
        </Section>
        {team && <Section title="Who's doing what" action={lead && <Link to="/time?tab=team" className="btn ghost small">Team hours</Link>}>
          <div className="tm-list">
            {d.team.slice(0, ROWS).map(t => { const m = byId(t.memberId); return (
              <Link key={t.memberId} to={`/tasks?assignee=${t.memberId}`} className="tm-person">
                <Face id={t.memberId} name={t.name} color={m?.avatarColor} size={36} />
                <span className="tm-name"><b>{t.name}</b><small>{t.timerRunning && <span className="timer-live" title="Timer running"><span className="pulse" /></span>}<span>{t.working ?? 'Nothing in progress'}</span></small></span>
                <span className="tm-person-h"><b>{h(t.hours)}</b><small>{t.overtime ? <span className="pill coral">Overtime</span> : `of ${h(t.expected)}`}</small></span>
              </Link>) })}
            {people > ROWS && <span className="small muted tm-more">{people - ROWS} more</span>}
          </div>
        </Section>}
      </div>}

      {!noProjects && <Section title="Projects" action={<span className="chips">{starts && <button className="btn ghost small" onClick={create.project}><Icon name="plus" size={16} />New project</button>}<Link to="/projects" className="btn ghost small">All projects</Link></span>}>
        <div className="tm-list">{projects.slice(0, 8).map(p => { const [tone, label] = HEALTH[p.health]; return (
          <Link key={p.id} to={`/tasks?project=${p.id}`} className="tm-row tm-proj">
            <span className="tm-name"><b><i className="dot-sq" style={{ background: p.color }} />{p.name}</b><small>{p.openTasks} open{p.leadMemberId && byId(p.leadMemberId) ? ` · led by ${firstName(byId(p.leadMemberId)?.name)}` : ''}{p.budgetWarning ? ' · over 80% of the hours used' : ''}</small></span>
            <span className="small muted tm-dates">{fmtRange(p.startDate, p.endDate)}</span>
            <span className="tm-prog"><Bar value={p.progress} grey label={`${p.name} progress`} /><span className="small num">{p.progress}%</span></span>
            <span className="tm-end"><Pill tone={tone}>{label}</Pill></span>
          </Link>) })}
          {all > 8 && <span className="small muted tm-more">{all - 8} more</span>}</div>
      </Section>}
    </Page>
  )
}

const HomeWait = () => <div className="stack tm-wait" role="group" aria-busy="true" aria-label="Loading"><div className="tm-stats">{[0, 1, 2, 3].map(i => <div key={i} className="skeleton" style={{ height: 156 }} />)}</div>
  <div className="tm-cols"><div className="skeleton" style={{ height: 420 }} /><div className="skeleton" style={{ height: 420 }} /></div></div>
