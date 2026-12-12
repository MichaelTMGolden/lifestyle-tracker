import { useState, type ReactNode } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import type { Habit, TodayBundle } from '../../api'
import { dateKey } from '../../dailyPlanning'
import { fmtElapsed, fmtMinutes, LOCALE } from '../../lib'
import type { SkillGoal } from '../../skillGoals'
import { useTimer } from '../../timer/useTimer'
import { Button, Icon, Sheet } from '../../ui'
import { useToast } from '../../ui/hooks'
import { loadTarget } from '../focus/alerts'
import { dublinDay } from '../work/briefDates'
import { youOwe } from '../work/briefQuestions'
import { useWorkBrief } from '../work/useWorkBrief'
import { agendaRows } from './agenda'
import { todaySuggestions, type FocusSuggestion, type TodaySuggestions } from './suggestions'
import './compactToday.css'

const clock = (iso: string) => new Date(iso).toLocaleTimeString(LOCALE, { hour: '2-digit', minute: '2-digit' })

export function CompactToday({ data, focus, goals, now, retry }: {
  data: TodayBundle; focus: Habit[]; goals: SkillGoal[]; now: number; retry: ReactNode
}) {
  const brief = useWorkBrief()
  const date = new Date()
  const current = brief.data?.day === dublinDay(date) ? brief.data : null
  const suggestions = todaySuggestions(data, focus, goals, date, current?.workCalendar?.meetings)
  const { nextEvent } = suggestions
  const routine = agendaRows(data.schedule.blocks, [], now).find(row => !row.current)
  const next = nextEvent ? { title: nextEvent.title, time: clock(nextEvent.startsAt),
    end: nextEvent.endsAt && clock(nextEvent.endsAt), location: nextEvent.location }
    : routine ? { title: routine.title, time: fmtMinutes(routine.start) } : null
  const [agendaOpen, setAgendaOpen] = useState(false)
  const owed = youOwe(current).length
  const done = focus.filter(h => h.doneToday).length
  const urgent = data.alerts.some(a => a.severity === 'Urgent')
  const progress = focus.length ? `${done} of ${focus.length} ${focus.length < data.habits.length ? 'focus ' : ''}${focus.length === 1 ? 'habit' : 'habits'} completed` : 'View habits'

  return <div className="ct-page">
    <header className="ct-head">
      <h1>{date.toLocaleDateString(LOCALE, { day: 'numeric', month: 'long' })}</h1>
      <div>
        <span>{date.toLocaleDateString(LOCALE, { weekday: 'long' })} · {fmtMinutes(now)}</span>
        <Link to="/day">{urgent && <i className="ct-dot" aria-label="Urgent alerts" />}Day details <Icon name="chevron" size={15} /></Link>
      </div>
    </header>
    {retry}
    <NextAction suggestions={suggestions} data={data} />
    <nav className="ct-links" aria-label="Day at a glance">
      {next ? <button className="ct-row" type="button" onClick={() => setAgendaOpen(true)} aria-haspopup="dialog">
        <Icon name="plan" size={21}/><span><b>{next.time}</b> · {next.title}</span><Icon name="chevron" size={17}/>
      </button> : <Link className="ct-row" to="/tasks?view=today">
        <Icon name="plan" size={21}/><span>Today’s plan</span><Icon name="chevron" size={17}/>
      </Link>}
      <Link className="ct-row" to="/brief" title="Open full brief">
        {owed ? <i className="ct-dot"/> : <Icon name="review" size={21}/>}
        <span>{owed === 1 ? '1 thing needs your attention' : owed ? `${owed} things need your attention` : 'Full daily brief'}</span>
        <Icon name="chevron" size={17}/>
      </Link>
      <Link className="ct-row" to="/habits">
        <svg width="22" height="22" viewBox="0 0 24 24" fill="none" strokeWidth="2.6" aria-hidden="true">
          <circle cx="12" cy="12" r="9" stroke="var(--rite-border-strong)" />
          {done > 0 && <circle cx="12" cy="12" r="9" stroke="currentColor" strokeLinecap="round" transform="rotate(-90 12 12)" pathLength={focus.length} strokeDasharray={`${done} ${focus.length - done}`} />}
        </svg><span>{progress}</span><Icon name="chevron" size={17}/>
      </Link>
    </nav>
    <Sheet title={next?.title ?? 'Today’s plan'} open={agendaOpen} onClose={() => setAgendaOpen(false)} labelledBy="ct-event">
      {next && <p className="ct-time">{next.time}{next.end && ` – ${next.end}`}{next.location && ` · ${next.location}`}</p>}
      <Link className="ui-btn ui-btn--primary" to="/tasks?view=today">Open Plan</Link>
      <Link className="ui-btn ui-btn--quiet" to="/brief">View full brief</Link>
    </Sheet>
  </div>
}

function GoalSummary({ goal }: { goal: SkillGoal }) {
  const completed = goal.steps.filter(s => s.doneOn).length
  const progress = goal.countTarget != null ? `${goal.countValue}/${goal.countTarget} ${goal.countUnit ?? ''}`
    : goal.steps.length ? `${completed}/${goal.steps.length}` : ''
  return <Link className="ct-goal" to={`/goals/${goal.id}`}>{goal.title}{progress && ` · ${progress}`}</Link>
}

function NextAction({ suggestions, data }: { suggestions: TodaySuggestions; data: TodayBundle }) {
  const { timers, start, stop, elapsedMs } = useTimer()
  const [selected, select] = useState<number>()
  const [busy, setBusy] = useState(false)
  const navigate = useNavigate()
  const toast = useToast()
  const { options, state, minutesUntil } = suggestions
  const index = Math.max(0, options.findIndex(item => item.habit.id === selected))
  const option = options[index]
  const timer = timers[0]
  const name = timer?.habitName ?? option?.habit.name ?? ''
  const guitar = /guitar/i.test(name)

  async function begin({ habit, goal }: FocusSuggestion, minutes: number) {
    if (busy) return
    setBusy(true)
    try {
      await start(habit.id, habit.name, goal?.id, minutes)
      navigate(`/focus/${habit.id}`)
    } catch (e) {
      toast.show({ tone: 'error', message: e instanceof Error ? e.message : 'Couldn’t start focus. Try again.' })
    } finally { setBusy(false) }
  }

  if (timer) return <section className={`ct-lead${guitar ? ' ct-guitar' : ''}`} aria-label="Running timer">
    <div className="ct-kicker"><Icon name="play" size={17}/>In focus</div>
    <h2>{name}</h2><div className="ct-clock" role="timer">{fmtElapsed(elapsedMs(timer.habitId))}</div>
    <div className="ct-buttons">
      <Link className="ui-btn ui-btn--primary" to={`/focus/${timer.habitId}`}>Open timer</Link>
      <Button variant="quiet" disabled={busy || !timer.id} onClick={() => {
        setBusy(true)
        void stop(timer.habitId).catch(() => { /* TimerProvider shows save errors. */ }).finally(() => setBusy(false))
      }}>Finish</Button>
    </div>
  </section>

  if (!option) {
    const [title, detail] = state === 'light' ? ['Take it easy', 'Optional practice can wait.']
      : state === 'busy' ? ['Keep this time free', 'Pick up practice after your appointment.']
      : state === 'done' ? ['Take a break', 'You’ve finished your focus practice for today.']
      : ['Choose a habit', 'Pick a habit to work on today.']
    return <section className="ct-lead">
      <div className="ct-kicker"><Icon name="schedule" size={18}/>{data.lightDayMode ?
        { sick: 'Sick day', travel: 'Travel day', light: 'Light day' }[data.lightDayMode] : 'Up next'}</div>
      <h2>{title}</h2><p>{detail}</p>
      <div className="ct-buttons"><Link className="ui-btn ui-btn--ghost" to={state === 'empty' ? '/habits' : '/tasks?view=today'}>{state === 'empty' ? 'Open habits' : 'View plan'}</Link></div>
    </section>
  }

  const stored = loadTarget(option.habit.id)
  // minutesUntil rounds up for display. Only offer a saved length that leaves
  // the same five-minute buffer as the presets, even with a partial minute.
  const fits = stored && (minutesUntil == null ? stored.minutes <= 60 : stored.minutes + 5 < minutesUntil)
  const minutes = stored && !stored.rolled && fits
    ? stored.minutes : option.minutes
  const weekStart = new Date()
  weekStart.setDate(weekStart.getDate() - 6)
  const since = dateKey(weekStart)
  const recent = data.heatmap.find(row => row.id === option.habit.id)?.days
    .filter(day => day.date >= since).reduce((sum, day) => sum + day.minutes, 0)
  const heading = name === 'Writing' ? 'Write' : name === 'Work' ? 'Work' : `Practise ${name.toLocaleLowerCase()}`
  return <section className={`ct-lead${guitar ? ' ct-guitar' : ''}`} aria-label="Up next">
    <div className="ct-kicker"><Icon name="focus" size={18}/>Up next · {minutes} min</div>
    <h2>{heading}</h2>
    <p>{option.goal ? <GoalSummary goal={option.goal}/> : <Link className="ct-goal" to={`/habits/${option.habit.id}`}>
      {recent == null ? 'View habit' : recent ? `${recent} min in the last 7 days` : 'No time logged in the last 7 days'}
    </Link>}
      {minutesUntil != null && minutesUntil <= 90 && <span>Next event in {minutesUntil} min.</span>}
    </p>
    <div className="ct-buttons">
      <Button icon="play" variant="primary" disabled={busy} onClick={() => void begin(option, minutes)}>Start focus</Button>
      {options.length > 1 ? <Button variant="quiet" disabled={busy} onClick={() => select(options[(index + 1) % options.length].habit.id)}>Something else</Button>
        : <Link className="ui-btn ui-btn--quiet" to="/?quick=1">Log time</Link>}
    </div>
  </section>
}
