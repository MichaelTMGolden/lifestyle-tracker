import { useEffect, useState, useSyncExternalStore } from 'react'
import { habitIcon } from './present'
import { Link } from 'react-router-dom'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { api, type Habit, type TodayBundle } from '../api'
import { dateKey } from '../dailyPlanning'
import { LOCALE } from '../lib'
import { useOpenQuestions, openQuestionsApi, type OpenQuestionItem } from '../openQuestions'
import { useToast } from '../ui/hooks'
import { splitByFocus } from '../seasons'
import { useSeasons } from '../pages/habits/useSeasons'
import { useSkillGoals } from '../pages/habits/useSkillGoals'
import { useTodayBundle, useTodayWrites } from '../todayData'
import { GhostMark, GmailMark, Ico, SlackMark } from './icons'
import { eligibleFollowUps, formatMinutes, formatPercent, hourPin, providerMark, skillPin, taskContext, todayTaskRows, type PinMeter } from './present'
import { startTaskTimer, subscribeTaskTimer, taskTimerSnapshot } from './taskTimer'

function dayHeading(now = new Date()) {
  const weekday = now.toLocaleDateString(LOCALE, { weekday: 'long' }).toUpperCase()
  const date = now.toLocaleDateString(LOCALE, { day: 'numeric', month: 'long' }).toUpperCase()
  return weekday + ' · ' + date
}

function clock(iso: string) {
  return new Date(iso).toLocaleTimeString(LOCALE, { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
}

function Rail({ value, max, label }: { value: number; max: number; label: string }) {
  if (!(max > 0)) return null
  const width = Math.min(100, (value / max) * 100)
  return <div className="rail" role="progressbar" aria-label={label} aria-valuemin={0} aria-valuemax={max} aria-valuenow={Math.min(value, max)}><i style={{ width: width + '%' }} /></div>
}

function GoalLine({ pin }: { pin: PinMeter }) {
  return <Link className="goalline" to={pin.href} aria-label={pin.label}>
    <span className="goaltop"><b>{pin.title}</b><span className="meta num">{pin.valueLabel} <Ico name="right" size={13} /></span></span>
    <Rail value={pin.value} max={pin.max} label={pin.title} />
    <span className="goalcontext"><span>{pin.context}</span>{pin.max > 0 ? <span className="num">{formatPercent(pin.value, pin.max)}%</span> : null}</span>
  </Link>
}

export default function ContrastToday() {
  const bundle = useTodayBundle()
  const writes = useTodayWrites()
  const goals = useQuery({ queryKey: ['goals'], queryFn: api.goals })
  const skills = useSkillGoals()
  const questions = useOpenQuestions()
  const seasons = useSeasons()
  const habits = bundle.data?.habits ?? []
  const season = seasons.current && habits.some(habit => seasons.current?.habitIds.includes(habit.id)) ? seasons.current : null
  const shown = splitByFocus(habits, season).focus.slice(0, 3)
  const today = dateKey()
  const tasks = todayTaskRows(bundle.data?.todos ?? [], bundle.data?.dailyTodos ?? [], today)
  const done = tasks.filter(task => task.done)
  const [showDone, setShowDone] = useState(false)
  const visible = tasks.filter(task => !task.done || showDone)
  const pins = [
    ...(goals.data ?? []).map(hourPin).filter((pin): pin is PinMeter => !!pin),
    ...skills.all.map(goal => skillPin(goal, habits.find(habit => habit.id === goal.habitId)?.name ?? 'Habit')).filter((pin): pin is PinMeter => !!pin),
  ]
  const followUps = eligibleFollowUps(questions.data?.items ?? [], today)
  const checked = (questions.data?.providers ?? [])
    .filter(provider => provider.provider === 'slack' || provider.provider === 'work_gmail' || provider.provider === 'personal_gmail')
    .map(provider => provider.lastCheckedAt)
    .filter((value): value is string => !!value)
    .sort()
    .at(0)
  const events = (bundle.data?.schedule.events ?? []).filter(event => !event.allDay).sort((a, b) => a.startsAt.localeCompare(b.startsAt))
  const [now, setNow] = useState(Date.now)
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 30_000)
    return () => window.clearInterval(timer)
  }, [])
  const meeting = events.find(event => new Date(event.endsAt).getTime() >= now)
  const qc = useQueryClient()
  const [taskError, setTaskError] = useState('')

  async function complete(kind: 'todo' | 'daily', id: number, next: boolean) {
    setTaskError('')
    if (kind === 'daily') {
      const item = bundle.data?.dailyTodos.find(row => row.id === id)
      try {
        if (item) await writes.toggleDaily(item)
      } catch (reason) {
        setTaskError(reason instanceof Error ? reason.message : 'Could not update that task.')
      }
      return
    }
    const key = ['today-bundle', today] as const
    const previous = qc.getQueryData<TodayBundle>(key)?.todos.find(t => t.id === id)
    qc.setQueryData<TodayBundle>(key, current => current ? {
      ...current,
      todos: current.todos.map(todo => todo.id === id ? { ...todo, completedAt: next ? new Date().toISOString() : null } : todo),
    } : current)
    try {
      const saved = await api.setTodoDone(id, next)
      qc.setQueryData<TodayBundle>(key, current => current ? { ...current, todos: current.todos.map(todo => todo.id === saved.id ? saved : todo) } : current)
    } catch (reason) {
      if (previous) qc.setQueryData<TodayBundle>(key, current => current ? { ...current, todos: current.todos.map(t => t.id === id ? previous : t) } : current)
      setTaskError(reason instanceof Error ? reason.message : 'Could not update that task.')
    } finally {
      for (const key of ['today-bundle', 'todos', 'day-plan', 'daily-pending']) void qc.invalidateQueries({ queryKey: [key] })
    }
  }

  return <div data-page="today">
    <div className="space topline homeTop">
      <div className="dayIntro">
        <div>
          <div className="label">{dayHeading()}</div>
          <h1>Today</h1>
        </div>
        {meeting && <div className="calendar"><Ico name="cal" size={15} /><b>{clock(meeting.startsAt)}</b>{` ${meeting.title} · until ${clock(meeting.endsAt)}`}</div>}
      </div>
      <Link className="primary" to="/tasks?new=1"><Ico name="plus" size={16} />Add task</Link>
    </div>
    {(bundle.isPending && !bundle.data) || (goals.isPending && !goals.data) ? <p role="status">Loading your dashboard…</p> : null}
    {bundle.isError && <p role="alert">Couldn't load today. <button type="button" className="link" onClick={() => void bundle.refetch()}>Retry</button></p>}
    {goals.isError && <p role="alert">Couldn't load goals. Tasks are still here. <button type="button" className="link" onClick={() => void goals.refetch()}>Retry</button></p>}
    <div className="board">
      <section data-zone="plan" aria-label="My tasks">
        <div className="heading"><div className="line"><h2><Ico name="list" size={20} />My tasks</h2><span className="ms">{`${done.length} of ${tasks.length}`}</span></div><Link className="link" to="/tasks">Plan <Ico name="arrow" size={14} /></Link></div>
        {taskError && <p className="warn" role="alert">{taskError}</p>}
        {visible.length === 0 && <div className="meta">{tasks.length === 0 ? 'All clear for today.' : 'Open tasks are done.'}</div>}
        {visible.map(task => <TaskRow key={task.kind + task.id} task={task} onComplete={next => void complete(task.kind, task.id, next)} />)}
        <div className="space rule">
          {done.length ? <button type="button" className="quiet" onClick={() => setShowDone(value => !value)}><Ico name={showDone ? 'moreUp' : 'down'} size={14} />{`${done.length} completed`}</button> : <div className="meta">No completed tasks</div>}
          <Link className="link" to="/tasks?view=day-plan">Flexible plan</Link>
        </div>
      </section>
      <section className="pinned" data-zone="goals" aria-label="Pinned goals">
        <div className="heading"><h2><Ico name="pin" size={20} />Pinned goals</h2><Link className="link" to="/goals" state={{ detail: true }}>All goals <Ico name="arrow" size={14} /></Link></div>
        {pins.length ? pins.map(pin => <GoalLine key={pin.key} pin={pin} />) : <Link className="dest" to="/goals"><Ico name="pin" size={19} /><span className="grow">Pin goals from your library</span><Ico name="right" size={16} /></Link>}
      </section>
      <section data-zone="brief" aria-label="Follow-ups">
        <div className="heading"><div className="line"><h2><Ico name="chat" size={20} />Follow-ups</h2><span className="badge">{followUps.length}</span></div><Link className="link" to="/brief">Daily brief <Ico name="arrow" size={14} /></Link></div>
        {followUps.slice(0, 2).map(item => <FollowUpRow key={item.id} item={item} onPromoted={() => {
          for (const key of ['open-questions-bundle', 'today-bundle', 'day-plan', 'todos', 'work-brief', 'daily-pending']) void qc.invalidateQueries({ queryKey: [key] })
        }} />)}
        {followUps.length === 0 && <div className="meta">{questions.isError ? "Couldn't load follow-ups." : 'No open replies.'}</div>}
        <div className="calendar sep"><Ico name="clock" size={13} />{checked ? `Slack & Gmail · Checked at ${clock(checked)}` : 'Slack & Gmail'}</div>
      </section>
      <section data-zone="habits" aria-label="Habits">
        <div className="heading"><h2><Ico name="habit" size={20} />Habits</h2><Link className="link" to="/habits">All habits <Ico name="arrow" size={14} /></Link></div>
        {shown.map(habit => <HabitRow key={habit.id} habit={habit} onToggle={() => void writes.toggleHabit(habit).catch(reason => {
          setTaskError(reason instanceof Error ? reason.message : 'Could not update that habit.')
        })} />)}
        {shown.length === 0 && <div className="meta">No habits for this season.</div>}
      </section>
    </div>
    <div className="space rule sectionBreak">
      <Link className="quiet" to="/?checkin=1"><Ico name="check" size={15} />Close the day</Link>
      <Link className="ghost link" to="/writing" aria-label="Ghostie Writing"><GhostMark />Ghostie Writing <Ico name="right" size={13} /></Link>
      <Link className="quiet" to="/settings?feedback=1">Give feedback</Link>
    </div>
  </div>
}

function TaskRow({ task, onComplete }: { task: ReturnType<typeof todayTaskRows>[number]; onComplete: (done: boolean) => void }) {
  const runningTimer = useSyncExternalStore(subscribeTaskTimer, taskTimerSnapshot, () => null)
  const running = runningTimer?.kind === task.kind && runningTimer.taskId === task.id
  return <div className={'line rule task dailyTask' + (task.done ? ' done' : '')}>
    <button type="button" className="tick" role="checkbox" aria-checked={task.done} aria-label={task.title} onClick={() => onComplete(!task.done)}><span>{task.done ? <Ico name="check" size={15} /> : null}</span></button>
    <Link className="grow text" to={task.kind === 'todo' ? '/tasks?edit=' + task.id : '/?checkin=1'}>{task.title}{task.scope === 'Work' && <small>{taskContext(task, dateKey())}</small>}</Link>
    {!task.done && <button type="button" className="focus" aria-label={'Focus on ' + task.title} onClick={() => startTaskTimer({ kind: task.kind, taskId: task.id, title: task.title })}><Ico name="play" size={11} />{running ? 'In focus' : 'Focus'}</button>}
  </div>
}

function FollowUpRow({ item, onPromoted }: { item: OpenQuestionItem; onPromoted: () => void }) {
  const toast = useToast()
  const [requestId] = useState(() => crypto.randomUUID())
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const mark = providerMark(item.provider)
  const when = new Date(item.askedAt).toLocaleTimeString(LOCALE, { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
  const channel = mark === 'slack' ? 'Slack' : mark === 'gmail' ? 'Gmail' : item.provider
  async function promote() {
    if (busy) return
    setBusy(true); setError('')
    try {
      const saved = await openQuestionsApi.promoteToday(item.id, { requestId, expectedUpdatedAt: item.updatedAt })
      if (saved.outcome === 'created') toast.show({ message: 'Task added to today.', action: {
        label: 'Undo', onClick: () => {
          void openQuestionsApi.undoPromote(item.id, saved.todoId).then(onPromoted, reason => {
            toast.show({ message: reason instanceof Error ? reason.message : 'Could not undo this task.', tone: 'error' })
          })
        },
      } })
      onPromoted()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not add this to today.')
    } finally { setBusy(false) }
  }
  return <div className="line rule follow">
    {item.sourceUrl && /^https:\/\//i.test(item.sourceUrl) ?
      <a href={item.sourceUrl} target="_blank" rel="noopener noreferrer" aria-label={'Open source in ' + channel}>{mark === 'gmail' ? <GmailMark /> : <SlackMark />}</a>
      : mark === 'gmail' ? <GmailMark /> : <SlackMark />}
    <Link className="grow text" to={'/brief?question=' + item.id}>{item.title}<small>{`${item.senderName} · ${channel} · ${when} `}<Ico name="right" size={11} /></small></Link>
    <button type="button" className="link" aria-label={'Add to today · ' + item.title} disabled={busy} onClick={() => void promote()}><Ico name="plus" size={14} />Today</button>
    {error &&     <span className="warn" role="alert">{error}</span>}
  </div>
}

function HabitRow({ habit, onToggle }: { habit: Habit; onToggle: () => void }) {
  return <div className="line rule rowItem">
    <span className="habitGlyph"><Ico name={habitIcon(habit.name, habit.tracksTime)} size={17} /></span>
    <Link className="grow left" to={'/habits/' + habit.id}>{habit.name}</Link>
    {habit.tracksTime ? <><span className="meta num">{formatMinutes(habit.minutesToday)}</span><Link className="rowAction link" to={'/habits/' + habit.id + '?log=1'} aria-label={'Log ' + habit.name}><Ico name="plus" size={14} />Log</Link></> : <button type="button" className="tick" role="checkbox" aria-checked={habit.doneToday} aria-label={habit.name} onClick={onToggle}><span>{habit.doneToday ? <Ico name="check" size={15} /> : null}</span></button>}
  </div>
}
