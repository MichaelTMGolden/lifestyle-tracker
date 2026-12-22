// Today keeps the chosen action and the flexible plan ahead of the rest of the day.
import { useEffect, useRef, useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Link, useSearchParams } from 'react-router-dom'
import { api, type DailyTodo, type Habit, type Todo } from '../api'
import { CarryForwardPanel, type PlanningAction } from '../components/DailyPlanning'
import { Collapsible } from '../components/Collapsible'
import { dailyPlanning, dateKey, nextDateKey } from '../dailyPlanning'
import { useNowMinutes } from '../hooks'
import { useContrast } from '../contrast/release'
import { fmtMinutes, LOCALE } from '../lib'
import { taskIsOverdue } from '../taskViews'
import { useTimer } from '../timer/useTimer'
import { useTodayBundle, useTodayWrites } from '../todayData'
import { Button, Icon, Ring, SectionHead, Skeleton, Tabs } from '../ui'
import { useToast } from '../ui/hooks'
import { addMinutes, QUEUED } from '../offline/habitSync'
import { alternatives, nextCommitment, previewOwed } from './today/dayLayout'
import { useTodayLayout } from './today/useTodayLayout'
import { useStreakMilestones } from './habits/milestones'
import { useLevels } from './habits/useLevels'
import { titleFor } from './habits/levels'
import { Celebration } from '../components/Celebration'
import { useSeasons } from './habits/useSeasons'
import { useSkillGoals } from './habits/useSkillGoals'
import { stepCount, type SkillGoal } from '../skillGoals'
import { habitStyle } from '../habitColor'
import { useChallenges, useChallengeCache, isRunning as isRunningChallenge } from '../challengesData'
import { CheckIn } from './today/CheckIn'
import { TodayChains } from './today/TodayChains'
import { WritingEntry } from '../ghostie/writing/WritingEntry'
import { AdaptiveFocus, AdaptiveList, PlanCalendar } from './today/AdaptivePlan'
import { useDayPlan } from './today/useDayPlan'
import { dublinDay } from './work/briefDates'
import { youOwe } from './work/briefQuestions'
import { useWorkBrief } from './work/useWorkBrief'
import { BriefPreview } from './work/WorkBriefSection'
import { splitByFocus } from '../seasons'
import { eventOnDay, PLAN_DAYS } from './plan/days'
import { Alerts, ComingUp, HabitTiles, LogTimeSheet, RunningTimers, TodayList } from './today/parts'
import '../dailyPlanning.css'
import './work/workBrief.css'
import './today/compactToday.css'

const NO_HABITS: Habit[] = []
const message = (e: unknown) => e instanceof Error ? e.message : String(e)

const clock = (iso: string) => new Date(iso).toLocaleTimeString(LOCALE, { hour: '2-digit', minute: '2-digit' })

export default function TodayPage() {
  const contrast = useContrast()
  const [params] = useSearchParams()
  const forcedCheckIn = params.get('checkin') === '1'
  const quickParams = new URLSearchParams(params)
  quickParams.set('quick', '1')
  const { layout, setLayout } = useTodayLayout()
  const bundle = useTodayBundle()
  const writes = useTodayWrites()
  const brief = useWorkBrief()
  const plan = useDayPlan(bundle.data, brief.data)
  const toast = useToast()
  const now = useNowMinutes()
  const { timers, isRunning, start, stop, elapsedMs, dataTick } = useTimer()
  const [busy, setBusy] = useState(false)
  const [logging, setLogging] = useState<number | null>(null)
  const inFlight = useRef(false)
  // Goals only matter for the running-timer card; fetch them while a timer runs.
  const goals = useQuery({ queryKey: ['goals'], queryFn: api.goals, enabled: timers.length > 0 })
  const qc = useQueryClient()
  const milestone = useStreakMilestones(bundle.data?.habits ?? NO_HABITS)
  const { levels, celebrate: levelUp, dismiss: dismissLevelUp } = useLevels(bundle.data?.habits ?? NO_HABITS, !!bundle.data)
  const { current: season } = useSeasons()
  const skillGoals = useSkillGoals().all
  const challenges = useChallenges()
  const challengeCache = useChallengeCache()
  const runningChains = (challenges.data ?? []).filter(c => c.mode === 'Daily' && isRunningChallenge(c))
  // Once today has nothing left, the header previews tomorrow. Same cache as Plan.
  const date = new Date()
  const currentBrief = brief.data?.day === dublinDay(date) ? brief.data : null
  const next = nextCommitment(date, plan.data?.events, bundle.data?.schedule.events ?? [], currentBrief?.workCalendar?.meetings)
  const upcoming = useQuery({ queryKey: ['calendar', PLAN_DAYS], queryFn: () => api.calendarDays(PLAN_DAYS), enabled: !!bundle.data && !next })

  // A timer stopped here, in the action bar or on another device logged minutes:
  // re-sync once, goals included so other running timers' cards stay accurate.
  const refresh = writes.refresh
  useEffect(() => {
    if (!dataTick) return
    void refresh()
    void qc.invalidateQueries({ queryKey: ['goals'] })
  }, [dataTick, refresh, qc])

  const failed = (e: unknown) => toast.show({ message: `Couldn't save: ${message(e)}`, tone: 'error' })
  // Planning actions change several sections at once, so they re-sync the bundle.
  const onAction: PlanningAction = async (operation, done) => {
    if (inFlight.current) return
    inFlight.current = true; setBusy(true)
    try { await operation(); toast.show({ message: done }) }
    catch (e) { failed(e) }
    finally { await writes.refresh(); inFlight.current = false; setBusy(false) }
  }
  // Single taps update at once and never lock the page.
  const quick = (operation: () => Promise<void>) => { operation().catch(failed) }

  const data = bundle.data
  if (!data) {
    if (bundle.error) return <div className="td-page ct-page"><p className="td-error" role="alert">Couldn't load your day. {message(bundle.error)} <Button size="sm" variant="quiet" onClick={() => void bundle.refetch()}>Retry</Button></p></div>
    return <div className="td-page ct-page" aria-busy="true">
      <p className="ui-sr-only" role="status">Loading your day…</p>
      <div className="td-head" aria-hidden="true">
        <div className="td-head__text"><Skeleton height={12} width={72} /><Skeleton height={38} width={200} /><Skeleton height={14} width={170} /></div>
        <Skeleton width={56} height={56} radius={28} />
      </div>
      <section aria-hidden="true"><Skeleton height={24} width={90} />
        <div className="td-tiles">{Array.from({ length: 6 }, (_, i) => <Skeleton key={i} height={60} radius={14} />)}</div>
      </section>
      <section aria-hidden="true"><Skeleton height={24} width={70} /><Skeleton lines={3} height={44} /></section>
    </div>
  }

  const { habits, todos: tasks, dailyTodos: daily, pending, alerts } = data
  const day = dateKey()
  // This season's habits are the day's tiles and ring; the rest sit below as chips.
  const { focus, others } = splitByFocus(habits, season)
  const celebration = levelUp && logging === null && <Celebration eyebrow={levelUp.newTitle ? 'New title' : 'Level up'} title={levelUp.newTitle ? levelUp.title : `Level ${levelUp.level}`}
    figure={String(levelUp.level)} note={levelUp.newTitle ? `You're now ${levelUp.title} · level ${levelUp.level}.` : `${levelUp.title} · keep going.`} onDone={dismissLevelUp} />
  const retry = bundle.error && <p className="td-error" role="alert">Couldn't refresh. Showing what was last loaded. <Button size="sm" variant="quiet" onClick={() => void bundle.refetch()}>Retry</Button></p>
  const doneCount = focus.filter(h => h.doneToday).length
  const planned = tasks.filter(t => t.plannedFor === day)
  const owed = youOwe(currentBrief)
  const suggested = plan.data?.current
  const preview = previewOwed(owed, [suggested,
    ...alternatives(plan.data?.later ?? [], suggested), ...(plan.data?.aside ?? [])])
  const quiet = !next
  const tomorrow = nextDateKey()
  const tomorrowEvent = quiet ? (upcoming.data ?? []).filter(e => eventOnDay(e, tomorrow))
    .filter(e => e.allDay || Date.parse(e.startsAt) >= new Date(`${tomorrow}T00:00:00`).getTime())
    .sort((a, b) => Number(a.allDay) - Number(b.allDay) || Date.parse(a.startsAt) - Date.parse(b.startsAt))[0] : undefined
  const tomorrowTasks = quiet ? tasks.filter(t => !t.completedAt && t.plannedFor === tomorrow).length : 0
  const candidates = [
    ...tasks.filter(t => taskIsOverdue(t, day) && t.plannedFor !== day),
    ...tasks.filter(t => !t.completedAt && !taskIsOverdue(t, day) && t.plannedFor !== day)
      .sort((a, b) => (a.dueAt ?? '9999').localeCompare(b.dueAt ?? '9999')).slice(0, 4),
  ]

  function tapHabit(h: Habit) {
    if (h.tracksTime) {
      if (isRunning(h.id)) void stop(h.id).catch(() => { /* TimerProvider shows the error. */ })
      else setLogging(h.id)
      return
    }
    // Offer Undo only once the change is saved; a failed write has already rolled back.
    writes.toggleHabit(h).then(() => {
      const saved = { ...h, doneToday: !h.doneToday }
      toast.show({ message: h.doneToday ? `${h.name} unmarked` : `${h.name} done`, action: { label: 'Undo', onClick: () => quick(() => writes.toggleHabit(saved)) } })
    }, failed)
  }
  async function logPast(h: Habit, mins: number) {
    if (await addMinutes(h, dateKey(), mins) === QUEUED) { toast.show({ message: `${h.name} · ${mins} min: saved on this device · syncs when you are back online` }); return }
    toast.show({ message: `${h.name} · ${mins} min logged` })
    await Promise.all([writes.refresh(), qc.invalidateQueries({ queryKey: ['goals'] })])
  }
  const completeTask = (t: Todo) => void onAction(() => api.toggleTodo(t.id), t.completedAt ? 'Task reopened.' : 'Task done.')
  const laterDaily = (d: DailyTodo) => void onAction(() => dailyPlanning.carry(d.id, nextDateKey()), 'Moved to tomorrow.')

  const addDaily = (title: string) => quick(async () => {
    await writes.addDaily(title)
    toast.show({ message: 'Added to today.' })
  })
  const setChainToday = (c: { id: number }, state: 'done' | 'clean' | 'slip' | 'none') =>
    quick(async () => { challengeCache.put(await api.setChallengeDay(c.id, day, state)) })
  const checkIn = <CheckIn openHabits={contrast ? focus : focus.filter(h => !h.doneToday)} tasks={planned.filter(t => !t.completedAt)} daily={daily.filter(d => !d.done)}
    chains={runningChains} onSetChain={setChainToday}
    busy={busy} onAction={onAction} onTapHabit={tapHabit} forced={forcedCheckIn} />
  const focusSection = <section key="focus" className="td-focus" aria-label="Focus">
    <SectionHead title="Focus" aside={<Link to="/focus">Choose habit</Link>} />
    {timers.length > 0
      ? <RunningTimers timers={timers} goals={goals.data} elapsedMs={elapsedMs}
          onStop={id => { void stop(id).catch(() => { /* TimerProvider shows the error. */ }) }} />
      : <AdaptiveFocus plan={plan} data={data} />}
    {timers.length > 0 && suggested && <button className="dp-link dp-after"
      onClick={() => plan.show({ id: suggested.id })}>
      <Icon name="ghost" size={18} />After this · {suggested.title} · {suggested.minutes} min
    </button>}
  </section>
  const planSection = <AdaptiveList key="plan" plan={plan} data={data} onAdd={addDaily} />

  if (contrast && forcedCheckIn) return <div data-page="checkin">
    <div className="heading"><h1>Close the day</h1></div>
    {retry}
    {checkIn}
    <Alerts alerts={alerts} onDismiss={id => quick(() => writes.dismissAlert(id))} />
    <CarryForwardPanel items={pending} busy={busy} onAction={onAction} />
    <details className="sep">
      <summary>Manage today’s tasks</summary>
      <TodayList planned={planned} daily={daily} busy={busy} onAction={onAction}
        onCompleteTask={completeTask} onToggleDaily={d => quick(() => writes.toggleDaily(d))}
        onRemoveDaily={d => quick(() => writes.removeDaily(d))} onLaterDaily={laterDaily}
        onReorderDaily={ids => quick(() => writes.reorderDaily(ids))} onAdd={addDaily} />
      <ComingUp agenda={[]} tasks={candidates} busy={busy} onAction={onAction} />
    </details>
    {logging !== null && <LogTimeSheet initialHabit={logging} habits={habits} onClose={() => setLogging(null)} onLog={logPast}
      onStart={h => { setLogging(null); void start(h.id, h.name).catch(() => undefined) }} />}
    {celebration}
  </div>

  return <div className="td-page ct-page">
    <header className="td-head">
      <div className="td-head__top">
        <span className="td-head__day">{date.toLocaleDateString(LOCALE, { weekday: 'long' })} · {fmtMinutes(now)}</span>
        <Tabs label="Today layout for this device" value={layout} onChange={setLayout}
          options={[{ value: 'focus', label: 'Focus first' }, { value: 'plan', label: 'Plan first' }]} />
      </div>
      <h1>{date.toLocaleDateString(LOCALE, { day: 'numeric', month: 'long' })}</h1>
      <Link to={tomorrowEvent || tomorrowTasks ? `/tasks?day=${tomorrow}` : '/tasks?view=day-plan'} className="td-head__next">
        {next ? <>{Date.parse(next.startsAt) <= date.getTime() ? 'Now' : 'Next'} · <b>{Date.parse(next.startsAt) > date.getTime() && clock(next.startsAt) + ' '}{next.title}</b></>
          : tomorrowEvent ? <>Tomorrow · <b>{tomorrowEvent.allDay ? '' : clock(tomorrowEvent.startsAt) + ' '}{tomorrowEvent.title}</b></>
          : tomorrowTasks ? <>Tomorrow · <b>{tomorrowTasks} {tomorrowTasks === 1 ? 'task' : 'tasks'} planned</b></>
          : plan.isPending ? 'Checking your calendar…' : plan.data?.calendarNotice || plan.error ? 'Check calendar availability' : 'No upcoming appointments today'}
      </Link>
      {habits.length > 0 && <Link to="/stats#levels" className="td-head__level">Level {levels.player.level} · {titleFor(levels.player.level)}</Link>}
      {focus.length > 0 && <Link to="/habits" className="td-head__progress">
        <span aria-hidden="true"><b>{season && others.length ? 'Focus habits' : 'Habits'}</b><small>{doneCount} of {focus.length} done</small></span>
        <Ring size={50} value={doneCount} max={focus.length} label={`${doneCount} of ${focus.length} ${season && others.length ? 'focus ' : ''}habits done today`} />
      </Link>}
      <Link className="td-head__brief" to="/brief"><Icon name="review" size={17} />Daily brief{owed.length > 0 && ` · ${owed.length} open`}</Link>
    </header>

    {retry}
    {forcedCheckIn && checkIn}
    <div className="td-grid td-grid--top">
      {layout === 'focus' ? [focusSection, planSection] : [planSection, focusSection]}
    </div>

    <div className="td-grid">
      <section className="td-habits" aria-labelledby="td-habits">
        <SectionHead id="td-habits" title="Habits" aside={<Link to={{ search: quickParams.toString() }} aria-haspopup="dialog">Tap to log</Link>} />
        {focus.length > 0 ? <HabitTiles habits={focus} milestone={milestone} isRunning={isRunning} elapsedMs={elapsedMs} onTap={tapHabit} />
          : <Link className="td-link" to="/habits">Choose your habits</Link>}
        {others.length > 0 && <div className="td-others">
          <span className="td-others__label">Also tracking</span>
          <HabitTiles compact habits={others} milestone={milestone} isRunning={isRunning} elapsedMs={elapsedMs} onTap={tapHabit} />
        </div>}
      </section>
      <PlanCalendar plan={plan} data={data} />
      <Aims habits={focus} goals={skillGoals} />
      <section className="td-brief" aria-labelledby="td-brief">
        <SectionHead id="td-brief" title="Daily brief" aside={<Link to="/brief">Full brief</Link>} />
        {preview.length ? <BriefPreview items={preview} /> : <p className="td-hint">
          {brief.isPending ? 'Loading the brief…' : brief.error ? 'Couldn’t refresh the brief.' : !currentBrief ? 'Today’s brief hasn’t arrived yet.'
            : owed.length ? 'See the full brief for your remaining follow-ups.' : 'No outstanding follow-ups.'}
        </p>}
      </section>
    </div>

    <Alerts alerts={alerts} onDismiss={id => quick(() => writes.dismissAlert(id))} />
    <WritingEntry />
    <TodayChains chains={runningChains} today={day} />
    {!forcedCheckIn && checkIn}
    <CarryForwardPanel items={pending} busy={busy} onAction={onAction} />
    <Collapsible title="Manage today’s tasks" storageKey="today.manage-tasks">
      <TodayList planned={planned} daily={daily} busy={busy} onAction={onAction}
        onCompleteTask={completeTask}
        onToggleDaily={d => quick(() => writes.toggleDaily(d))}
        onRemoveDaily={d => quick(() => writes.removeDaily(d))}
        onLaterDaily={laterDaily}
        onReorderDaily={ids => quick(() => writes.reorderDaily(ids))}
        onAdd={addDaily} />
    </Collapsible>
    <Collapsible title={<>Coming up <span className="td-count">{candidates.length}</span></>} storageKey="today.coming-up">
      <ComingUp agenda={[]} tasks={candidates} busy={busy} onAction={onAction} />
    </Collapsible>

    {logging !== null && <LogTimeSheet initialHabit={logging} habits={habits} onClose={() => setLogging(null)} onLog={logPast}
      onStart={h => {
        setLogging(null)
        const goal = skillGoals.find(g => g.habitId === h.id && g.placement === 'focus' && !g.doneOn)
        void start(h.id, h.name, goal?.id).catch(() => { /* TimerProvider shows the error. */ })
      }} />}
    {celebration}
  </div>
}

function Aims({ habits, goals }: { habits: Habit[]; goals: SkillGoal[] }) {
  const rows = habits.flatMap(h => {
    const goal = goals.find(g => g.habitId === h.id && g.placement === 'focus' && !g.doneOn)
    return goal ? [{ h, goal }] : []
  })
  if (!rows.length) return null
  return <section className="td-aims" aria-labelledby="td-aims">
    <SectionHead id="td-aims" title="Working toward" aside={<Link to="/goals">All goals</Link>} />
    <ul>
      {rows.map(({ h, goal }) => {
        const { done, total } = stepCount(goal)
        return <li key={h.id} style={habitStyle(h)}>
          <Link to={`/goals/${goal.id}`} className="td-aims__row">
            <b>{h.name}</b><span>{goal.title}</span>
            <small>{goal.countTarget != null ? `${goal.countValue}/${goal.countTarget} ${goal.countUnit ?? ''}` : total ? `${done}/${total}` : ''}</small>
            <Icon name="chevron" size={15} />
          </Link>
        </li>
      })}
    </ul>
  </section>
}
