import { Link, useNavigate } from 'react-router-dom'
import { post } from '../api'
import { AiForYou } from '../agents'
import { useAi } from '../ai'
import { h, useRemind } from '../hours'
import { dueLabel, firstName, fmtDay, can, runsTeam, shortDay, useAction, useAuth, useData, useDirectory } from '../lib'
import { useCreate } from '../popups'
import { useAskHours } from '../week-card'
import { Page } from '../Shell'
import { Face } from '../presence'
import type { Dashboard, Task } from '../types'
import { Avatar, Bar, Empty, ErrorState, Icon, Pill, Section } from '../ui'
import { clearTitles, finished, Stat, When } from '../week'

const RANK = { Late: 0, AtRisk: 1, OnTrack: 2 }

export default function Home() {
  const { me } = useAuth()
  const { byId } = useDirectory()
  const { data: d, error, reload } = useData<Dashboard>('/dashboard')
  const ask = useAskHours()
  const { data: late } = useData<Task[]>('/tasks?overdue=true&take=6')
  const { data: soon } = useData<Task[]>('/tasks?dueThisWeek=true&take=6')
  const { run, busy } = useAction()
  const nav = useNavigate()
  const { remind, busy: reminding } = useRemind()
  const create = useCreate()
  const { on: assistant } = useAi()
  const lead = runsTeam(me), starts = can(me, 'projects.create')

  const actions = <>
    <button className="btn light" onClick={() => create.time()}><Icon name="clock" />Log time</button>
    {assistant ? <Link to="/assistant?do=day" state={{ go: true }} className="btn on-dark-ghost"><Icon name="sun" />Start my day</Link>
      : null}
  </>

  if (!d || (!ask.ready && !error)) return <Page title={error ? 'Home' : undefined} actions={actions}>{error ? <ErrorState error={error} retry={reload} /> : <HomeWait />}</Page>

  const pct = d.capacity ? Math.round((d.hours / d.capacity) * 100) : 0
  const noProjects = d.projects.length === 0, people = d.teamCount ?? d.team.length, team = people > 1, all = d.projectCount ?? d.projects.length
  const urgent = [...(late ?? d.overdue), ...(soon ?? [])].sort((a, b) => (a.dueDate ?? '').localeCompare(b.dueDate ?? '')).slice(0, 6)
  const total = d.overdueCount + d.dueThisWeek, clear = clearTitles(urgent), lateProjects = d.lateProjectCount ?? 0
  const projects = d.projects.filter(p => !finished(p)).sort((a, b) => RANK[a.health] - RANK[b.health] || (a.endDate ?? '9').localeCompare(b.endDate ?? '9'))
  const shown = projects.slice(0, total ? 5 : 8)
  // The reminder and approval cards lead to the exact list, not just to the Time page.
  const needs = d.needs.map(n => n.kind === 'timesheets' ? { ...n, link: '/time?tab=approve' } : n.kind === 'missing' ? { ...n, action: 'See who', link: '/time?tab=team' } : n)
  // Late work is settled in one place, tasks and projects together.
  const act = d.overdueCount + lateProjects > 0 ? <Link to="/late">Settle late work</Link> : d.headlineLink && <Link to={d.headlineLink}>{d.headlineAction}</Link>

  return (
    <Page eyebrow={fmtDay(d.today)} title={noProjects ? "Let's get started" : d.headline}
      subtitle={noProjects ? (starts ? 'Set up your first project and it all starts here.' : 'Your projects will show up here.') : <>{h(d.hours)} of {h(d.capacity)} logged this week{act && <> · {act}</>}</>} actions={actions}>
      {ask.card}
      {noProjects ? (starts ? <Empty title="Let's set up your first project" action={<div className="chips">
        <button className="btn" onClick={create.project}><Icon name="plus" />Create a project</button>
        <button className="btn ghost" disabled={busy} onClick={() => run(async () => { const r = await post<{ id: string }>('/sample-project'); nav(`/tasks?project=${r.id}`) }, 'Sample project added. Archive it when you are done.')}>Try a sample project</button>
        {can(me, 'people.invite') && <Link to="/settings/team" className="btn ghost">Invite your team</Link>}</div>}>
        A project holds tasks, the people working on them, and the hours they log. Start with a real one, or look around a sample first.</Empty>
        : <Empty title="No projects yet" action={<Link to="/messages" className="btn">Message your team</Link>}>Once a lead adds you to a project, your tasks show up here and in My work. Meanwhile you can log time and message your team.</Empty>)
        : <section aria-label="This week at a glance" className="tm-stats">
          {d.overdueCount || !lateProjects ? <Stat tone="coral" to="/tasks?overdue=1" label="Late tasks" value={d.overdueCount} note={d.overdueCount ? `Oldest by ${d.oldestOverdueDays} day${d.oldestOverdueDays === 1 ? '' : 's'}${lateProjects ? `, ${lateProjects} project${lateProjects === 1 ? '' : 's'} late` : ''}` : 'Everything is on time'} />
            : <Stat tone="coral" to="/projects?show=late" label="Late projects" value={lateProjects} note="No single task is late" />}
          <Stat tone="yellow" to="/tasks?dueThisWeek=1" label="Due this week" value={d.dueThisWeek} note={d.nextDue ? (d.nextDue === d.today ? 'Next one is today' : `Next on ${shortDay(d.nextDue)}`) : 'Nothing more due'} />
          <Stat tone="lavender" to={lead ? '/time?tab=team' : '/time'} label="Hours" value={h(d.hours)} bar={pct} note={`of ${h(d.capacity)}`} />
          <Stat tone="mint" to="/tasks?status=Done" label="Done this week" value={d.done} note={d.doneDiff === 0 ? 'Same as last week' : `${Math.abs(d.doneDiff)} ${d.doneDiff > 0 ? 'more' : 'fewer'} than last week`} />
        </section>}

      {needs.length > 0 && <section className="tm-needs" aria-label="Needs you">
        {needs.map((n, i) => <div key={i} className="tm-need"><i className={n.tone} aria-hidden="true" /><b>{n.text}</b>
          {!!n.remind?.length && <button type="button" className="btn small" disabled={reminding} onClick={() => remind(d.weekStart, n.remind!)}>Send reminder</button>}
          <Link to={n.link} className="btn ghost small">{n.action}</Link></div>)}</section>}

      {!noProjects && <div className={team ? 'tm-cols top' : 'tm-cols one'}>
        <div className="stack tm-side">
          {total > 0 && <Section title="Late and due this week" action={<Link to={d.overdueCount ? '/tasks?overdue=1' : '/tasks?dueThisWeek=1'} className="tm-all">See all{total > urgent.length && ` ${total}`}</Link>}>
            <div className="tm-list">{urgent.map(t => { const due = dueLabel(t), who = byId(t.assigneeMemberId), say = clear(t); return (
              <Link key={t.id} to={`/tasks/${t.id}`} className="tm-row">
                <span className="tm-name"><b>{say.title}</b><small><i className="dot-sq" style={{ background: t.projectColor }} /><span>{say.small}</span></small></span>
                <span className="tm-who">{who ? <><Avatar name={who.name} color={who.avatarColor} size={24} /><span>{firstName(who.name)}</span></> : <span className="muted">No one yet</span>}</span>
                <span className="tm-end"><Pill tone={due.tone}>{due.text}</Pill></span>
              </Link>) })}</div>
          </Section>}
          <Section title="Projects" action={<Link to="/projects" className="tm-all">See all{all > shown.length && ` ${all}`}</Link>}>
            {shown.length === 0 ? <p className="muted tm-p">Every project is finished. {starts && <button type="button" className="link-btn" onClick={create.project}>Start a new one</button>}</p>
              : <div className="tm-list">{shown.map(p => { const lead = byId(p.leadMemberId); return (
                <Link key={p.id} to={`/tasks?project=${p.id}`} className="tm-row tm-proj">
                  <span className="tm-name"><b><i className="dot-sq" style={{ background: p.color }} />{p.name}</b></span>
                  <span className="tm-lead">{lead ? firstName(lead.name) : 'No lead yet'}</span>
                  <span className="tm-prog">{p.openTasks + p.doneTasks > 0 ? <><Bar value={p.progress} grey label={`${p.name} progress`} /><span className="num">{p.progress}%</span></> : <span className="muted">No tasks yet</span>}</span>
                  <span className="tm-when-end"><When p={p} /></span>
                </Link>) })}</div>}
          </Section>
        </div>
        <div className="stack tm-side">
          {team && <Section title="Team" action={lead && <Link to="/time?tab=team" className="tm-all">Hours</Link>}>
            <div className="tm-list">{d.team.slice(0, 6).map(t => { const m = byId(t.memberId); return (
              <Link key={t.memberId} to={`/tasks?assignee=${t.memberId}`} className="tm-person">
                <Face id={t.memberId} name={t.name} color={m?.avatarColor} size={32} />
                <span className="tm-name"><b>{t.name}</b><small>{t.timerRunning && <span className="timer-live" title="Timer running"><span className="pulse" /></span>}<span>{t.working ?? 'Nothing in progress'}</span></small></span>
                <span className="tm-person-h"><b>{h(t.hours)}</b><small>{t.overtime ? <span className="when-late">Overtime</span> : `of ${h(t.expected)}`}</small></span>
              </Link>) })}</div>
            {people > 6 && <Link to="/org" className="tm-all">All {people} people</Link>}
          </Section>}
          <AiForYou />
        </div>
      </div>}
    </Page>
  )
}

const HomeWait = () => <div className="stack tm-wait" role="group" aria-busy="true" aria-label="Loading"><div className="tm-stats">{[0, 1, 2, 3].map(i => <div key={i} className="skeleton" style={{ height: 96 }} />)}</div>
  <div className="tm-cols"><div className="skeleton" style={{ height: 380 }} /><div className="skeleton" style={{ height: 380 }} /></div></div>
