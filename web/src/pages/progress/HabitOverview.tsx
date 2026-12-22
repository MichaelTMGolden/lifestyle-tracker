import { useState, type FormEvent, type ReactNode } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { api, type Habit, type Goal } from '../../api'
import { useTimer } from '../../timer/useTimer'
import { fmtElapsed } from '../../lib'
import { skillProgressApi } from '../../skillProgressApi'
import { enablePush } from '../../push'
import { GhostMark, Ico } from '../../contrast/icons'
import { formatMinutes, formatPercent, hourPin, skillPin, type PinMeter } from '../../contrast/present'
import type { SkillGoal } from '../../skillGoals'
import type { HeatCell } from '../../ui/hooks'
import { Colour, Entries, HabitSettings, Reminder } from '../habits/HabitDetail'
import { consistency, isWeekly, streakUnit } from '../habits/stats'
import { ActivityGrid, Expand, Heading, Info, Meter, PageTitle } from './Progress'

type Props = {
  habit: Habit; cells: HeatCell[]; insights: ReactNode; hours: Goal[]; skills: SkillGoal[]
  onLog: (minutes: number) => Promise<boolean>; onToggle: () => Promise<void>
  onChanged: () => Promise<void>; onDelete: () => void
}

export function HabitOverview({ habit: h, cells, insights, hours, skills, onToggle, onLog, onChanged, onDelete }: Props) {
  const [params] = useSearchParams()
  const navigate = useNavigate()
  const [busy, setBusy] = useState(false)
  const [minutes, setMinutes] = useState('30')
  const [settings, setSettings] = useState(false)
  const [error, setError] = useState('')
  const status = useQuery({ queryKey: ['practise-hub-status'], queryFn: api.practiseHubStatus })
  const { isRunning, elapsedMs, start, stop } = useTimer()
  const running = isRunning(h.id)
  const writing = status.data?.habits?.writing === h.id
  const path = '/habits/' + h.id
  const logPage = params.get('log') === '1' && h.tracksTime

  // Keep the draft and current page on a failed log. The action already
  // handles optimistic updates and offline receipt storage.
  async function act(run: () => Promise<void>) {
    if (busy) return
    setBusy(true)
    setError('')
    try { await run() }
    catch (e) { setError(e instanceof Error ? e.message : String(e)) }
    finally { setBusy(false) }
  }
  async function submit(event: FormEvent) {
    event.preventDefault()
    const value = Number(minutes)
    if (!Number.isInteger(value) || value <= 0 || value > 1440) return
    await act(async () => {
      if (await onLog(value)) {
        if (window.history.state?.idx > 0) navigate(-1)
        else navigate(path, { replace: true })
      }
    })
  }
  const timer = () => act(async () => {
    if (running) { await stop(h.id); return }
    const active = skills.find(g => g.habitId === h.id && g.placement === 'focus' && !g.doneOn)
    await start(h.id, h.name, active?.id)
    navigate(path, { replace: true })
  })
  if (logPage) return <div className="pd-progress pageWidth" data-page="log">
    <PageTitle title="Log time" />
    <div className="meta">{h.name} · Today</div>
    <form className="stack sep" onSubmit={submit}>
      <label>Minutes<input type="number" inputMode="numeric" min={1} max={1440} required value={minutes} onChange={e => setMinutes(e.target.value)} /></label>
      <button className="primary block" type="submit" disabled={busy}>Log minutes</button>
    </form>
    <button className="outline block sep" type="button" disabled={busy} onClick={() => void timer()}>
      <Ico name={running ? 'stop' : 'play'} size={12} />{running ? 'Stop & log · ' + fmtElapsed(elapsedMs(h.id)) : 'Start timer'}
    </button>
    {error && <p role="alert">{error}</p>}
  </div>

  const linkedHours = hours.filter(g => !g.archived && g.sources.some(s => s.habitId === h.id))
  const pending = linkedHours.filter(g => g.setupPending)
  // Use the same meter formatting as Today for all linked goals, including
  // those absent from Home. This is a local view and never writes placement.
  const meters = [
    ...linkedHours.map(g => hourPin({ ...g, pinned:true })),
    ...skills.filter(g => g.habitId === h.id && !g.doneOn).map(g => skillPin({ ...g, placement:'focus' },h.name)),
  ].filter((p): p is PinMeter => !!p)
  return <div className="pd-progress" data-page="habit">
    <PageTitle title={h.name}>
      {h.tracksTime && <Link className="outline" to={`/focus/${h.id}`}><Ico name="play" size={12} />Focus</Link>}
    </PageTitle>
    <div className="cols paneGrid sep">
      <section data-zone="habits" aria-label="Habit progress">
        <div className="entry stack sep">
          <div className="space"><b>Today</b><strong>{h.tracksTime ? formatMinutes(h.minutesToday) : h.doneToday ? 'Done' : 'Open'}</strong></div>
          {h.tracksTime ? <div className="wrap tight">
            {[15,30,45,60].map(m => <button type="button" className="subtle" disabled={busy} key={m}
              aria-label={`Log ${m} minutes of ${h.name}`} onClick={() => void act(async () => { await onLog(m) })}>{`+${m}`}</button>)}
            <Link className="link" to="?log=1">Other</Link>
          </div> : <button type="button" className="primary" disabled={busy} onClick={() => void act(onToggle)}>{h.doneToday ? 'Undo check-in' : 'Mark done'}</button>}
        </div>
        <Heading title="Past year" />
        <ActivityGrid cells={cells} label={h.name + ' activity · past year'} />
        <Expand label="Show all practice, levels, goals, weekday and weekly insights" initial={location.hash === '#working-toward'} summary={<>
          <Info name="Streak" value={h.currentStreak + ' ' + streakUnit(h,h.currentStreak)} />
          <Info name="Best" value={h.bestStreak + ' ' + streakUnit(h,h.bestStreak)} />
          <Info name="Last 30 days" value={h.last30Completed + (h.last30Completed === 1 ? ' active day' : ' active days')} />
          <Info name="Total" value={h.tracksTime ? formatMinutes(h.totalMinutes) : h.totalCompletions + ' days'} />
        </>}>
          <div className="meta">{consistency(h)}% {isWeekly(h) ? `of ${h.targetPerPeriod}× a week` : 'of days'} in the last 30 days</div>
          {insights}
        </Expand>
      </section>
      <section data-zone="goals" aria-label="Goals and settings">
        {(meters.length > 0 || pending.length > 0) && <>
          <Heading title="Goals" />
          {meters.map(pin => <Link className="goalline" key={pin.key} to={pin.href}>
            <span className="goaltop"><b>{pin.title}</b><span className="meta num">{pin.valueLabel} <Ico name="right" size={13} /></span></span>
            <Meter label={pin.title} value={pin.value} max={pin.max} />
            <span className="goalcontext"><span>{pin.context}</span>{pin.max > 0 && <span className="num">{formatPercent(pin.value,pin.max)}%</span>}</span>
          </Link>)}
          {pending.map(g => <Link className="dest" key={g.id} to={`/goals/hours/${g.id}/edit`}>{g.name} · Finish setup</Link>)}
        </>}
        {writing && <Link className="ghost link" to={'/ghostie/writing?open=card&from=' + encodeURIComponent(path)}><GhostMark />Ghostie Writing <Ico name="right" size={13} /></Link>}
        {h.tracksTime && <>
          <Heading title="Entries" />
          <Expand label="View and edit dated entries" summary={h.minutesToday > 0 ?
            <div className="line dest"><Ico name="pen" size={19} /><span className="grow">Today · {formatMinutes(h.minutesToday)}<small>Edit minutes</small></span><Ico name="right" /></div>
            : <div className="meta">No new entries today.</div>}>
            <Entries habitId={h.id} version={h.minutesToday + ':' + h.totalMinutes} onChanged={onChanged} />
          </Expand>
        </>}
        <div className="heading section"><h2><button className="pd-heading-btn" title="Colour, reminders and tracking" aria-expanded={settings} onClick={() => setSettings(!settings)}>Habit settings</button></h2></div>
        <HabitForm key={`${h.id}/${h.cadence}/${h.targetPerPeriod}/${h.reminderMinutes}`} habit={h} onChanged={onChanged} />
        {settings && <div className="pd-extra">
          <Colour habit={h} onChanged={onChanged} />
          <Reminder habit={h} onChanged={onChanged} />
          <HabitSettings habit={h} onChanged={onChanged} onDelete={onDelete} />
        </div>}
      </section>
    </div>
  </div>
}

function HabitForm({ habit: h, onChanged }: { habit: Habit; onChanged: () => Promise<void> }) {
  const original = h.reminderMinutes == null ? '' : [Math.floor(h.reminderMinutes / 60), h.reminderMinutes % 60].map(n => String(n).padStart(2, '0')).join(':')
  const [time, setTime] = useState(original)
  const [cadence, setCadence] = useState(h.cadence)
  const [target, setTarget] = useState(String(isWeekly(h) ? h.targetPerPeriod : 3))
  const [state, setState] = useState('')
  async function submit(e: FormEvent) {
    e.preventDefault()
    if (state === 'Saving…') return
    setState('Saving…')
    const days = cadence === 'weekly' ? Number(target) : 1
    try {
      if (time !== original) {
        const [hr, min] = time.split(':').map(Number)
        if (time) await enablePush()
        await api.setHabitReminder(h.id,time ? hr * 60 + min : null)
      }
      if (cadence !== h.cadence || (cadence === 'weekly' && days !== h.targetPerPeriod)) await skillProgressApi.cadence(h.id,cadence,days)
      await onChanged()
      setState('Saved.')
    } catch (e) { setState(e instanceof Error ? e.message : String(e)) }
  }
  return <form className="stack sep" onSubmit={submit}>
    <label>Habit<input readOnly value={h.name} /></label>
    <label>Rhythm<select value={cadence} onChange={e => setCadence(e.target.value)}>
      <option value="daily">Daily</option><option value="weekly">Weekly</option>
    </select></label>
    {cadence === 'weekly' && <label>Practice days a week<input type="number" inputMode="numeric" min={1} max={7} required value={target} onChange={e => setTarget(e.target.value)} /></label>}
    <label>Reminder<input type="time" value={time} onChange={e => setTime(e.target.value)} /></label>
    <button type="submit" className="primary block" disabled={state === 'Saving…'}>Save habit</button>
    {state && <small role="status">{state}</small>}
  </form>
}
