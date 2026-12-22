import { useEffect, useRef, useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { api, type Goal, type GoalInput, type Habit } from '../api'
import { dateKey } from '../dailyPlanning'
import { useSkillGoals } from '../pages/habits/useSkillGoals'
import GoalEditor from '../pages/goals/GoalEditor'
import type { SkillGoal } from '../skillGoals'
import { formatMinutes, formatPercent, hourPin, skillPin, type PinMeter } from './present'
import { Ico } from './icons'

function Rail({ value, max, label }: { value: number; max: number; label: string }) {
  if (!(max > 0)) return null
  return <div className="rail" role="progressbar" aria-label={label} aria-valuemin={0} aria-valuemax={max} aria-valuenow={Math.min(value, max)}><i style={{ width: Math.min(100, (value / max) * 100) + '%' }} /></div>
}

function GoalLine({ pin }: { pin: PinMeter }) {
  return <Link className="goalline" to={pin.href} aria-label={pin.label}>
    <span className="goaltop"><b>{pin.title}</b><span className="meta num">{pin.valueLabel} <Ico name="right" size={13} /></span></span>
    <Rail value={pin.value} max={pin.max} label={pin.title} />
    {pin.context ? <span className="goalcontext"><span>{pin.context}</span>{pin.max > 0 ? <span className="num">{formatPercent(pin.value, pin.max)}%</span> : null}</span> : null}
  </Link>
}

export default function ContrastGoals() {
  const [params, setParams] = useSearchParams()
  const hours = useQuery({ queryKey: ['goals'], queryFn: api.goals })
  const skills = useSkillGoals()
  const habits = useQuery({ queryKey: ['habits'], queryFn: api.habits })
  const [shelf, setShelf] = useState<'next' | 'backlog' | 'done'>('next')
  const names = new Map((habits.data ?? []).map(habit => [habit.id, habit.name]))
  const pinned = [
    ...(hours.data ?? []).map(hourPin).filter((pin): pin is PinMeter => !!pin),
    ...skills.all.map(goal => skillPin(goal, names.get(goal.habitId) ?? 'Habit')).filter((pin): pin is PinMeter => !!pin),
  ]
  const upNext = skills.all.filter(goal => !goal.doneOn && goal.placement === 'next').length
  const shelfGoals = skills.all.filter(goal => goal.placement === shelf || (shelf === 'done' && goal.doneOn))
  const activeHours = (hours.data ?? []).filter(goal => !goal.archived)
  const retired = (hours.data ?? []).filter(goal => goal.archived)
  return <div data-page="goals">
    <div className="space topline">
      <div><h1>Goals</h1><div className="meta">{pinned.length} pinned · {upNext} up next</div></div>
      <div className="group">
        <Link className="outline" to="/goals/hours/new"><Ico name="clock" size={15} />New hour target</Link>
        <Link className="primary" to="/goals?new=1"><Ico name="plus" size={15} />New skill goal</Link>
      </div>
    </div>
    {(hours.isPending || !skills.loaded) && <p role="status">Loading goals…</p>}
    {(hours.isError || skills.error) && <p role="alert">Couldn't load goals. <button type="button" className="link" onClick={() => { void hours.refetch(); void skills.refetch() }}>Retry</button></p>}
    <div className="cols goalColumns">
      <div className="stack">
        <section className="pinned" data-zone="goals" aria-label="Pinned goals">
          <div className="heading"><h2><Ico name="pin" size={20} />Pinned goals</h2></div>
          {pinned.length ? pinned.map(pin => <GoalLine key={pin.key} pin={pin} />) : <div className="meta">Open a goal to pin it here.</div>}
        </section>
        <section data-zone="habits" aria-label="Skill goals">
          <div className="heading section"><h2><Ico name="target" size={20} />Skill goals</h2></div>
          <div className="pick" role="group" aria-label="Skill goal placement">
            {([['next', 'Up next'], ['backlog', 'Backlog'], ['done', 'Completed']] as const).map(([id, label]) =>
              <button key={id} type="button" aria-pressed={shelf === id} onClick={() => setShelf(id)}>{label}</button>)}
          </div>
          {shelfGoals.map(goal => <GoalLine key={goal.id} pin={skillShelf(goal, names.get(goal.habitId) ?? 'Habit')} />)}
          {shelfGoals.length === 0 && <div className="empty">No skill goals here.</div>}
        </section>
      </div>
      <section data-zone="plan" aria-label="Hour targets">
        <div className="heading"><h2><Ico name="clock" size={20} />Hour targets</h2><span className="badge">{activeHours.length}</span></div>
        {activeHours.map(goal => <HourCard key={goal.id} goal={goal} names={names} />)}
        {activeHours.length === 0 && <div className="meta">No active hour targets.</div>}
        {retired.length > 0 && <div className="heading section"><h2>Completed hour targets</h2></div>}
        {retired.map(goal => <Link key={goal.id} className="goalline" to={'/goals/hours/' + goal.id}>{goal.name}</Link>)}
      </section>
    </div>
    {params.get('new') === '1' && <GoalEditor
      editor={{ habitId: Number(params.get('habit')) || undefined }}
      goals={skills.all}
      habits={habits.data ?? []}
      onClose={() => setParams({}, { replace: true })}
      onSave={() => { setParams({}, { replace: true }); void skills.refetch() }}
    />}
  </div>
}

function skillShelf(goal: SkillGoal, habitName: string): PinMeter {
  const meter = skillPin({ ...goal, placement: 'focus', doneOn: null }, habitName)!
  return { ...meter, context: goal.doneOn ? 'Completed' : meter.context }
}

function HourCard({ goal, names }: { goal: Goal; names: Map<number, string> }) {
  const value = formatMinutes(goal.accumulatedMinutes)
  const end = goal.setupPending ? 'Set up' : formatMinutes(goal.targetMinutes)
  return <div className="entry stack">
    <div className="space"><b>{goal.name}</b><Link className="link" to={'/goals/hours/' + goal.id + '/edit'} aria-label={'Edit ' + goal.name}><Ico name="pen" size={14} />Edit</Link></div>
    {!goal.setupPending && <div className="space"><span className="numValue">{value} <small>/ {end}</small></span><b className="accent">{formatPercent(goal.accumulatedMinutes, goal.targetMinutes)}%</b></div>}
    {!goal.setupPending && <Rail value={goal.accumulatedMinutes} max={goal.targetMinutes} label={goal.name} />}
    <div>{goal.sources.map(source => <div className="line rule rowItem" key={source.habitId}><span className="accent"><Ico name="habit" size={16} /></span><Link className="grow left" to={'/habits/' + source.habitId}>{names.get(source.habitId) ?? source.name}</Link><span className="num">{formatMinutes(source.minutes)}</span></div>)}</div>
    <div className="space"><div className="meta">{goal.setupPending ? 'Finish setup' : goal.state === 'complete' ? 'Complete' : goal.countAllTime ? 'All time' : 'From ' + (goal.startDate ?? 'the start')}</div><Link className="link" to={'/goals/hours/' + goal.id}>View goal</Link></div>
  </div>
}

export function ContrastHourDetail() {
  const id = Number(useParams().id)
  const goals = useQuery({ queryKey: ['goals'], queryFn: api.goals })
  const goal = goals.data?.find(item => item.id === id)
  const qc = useQueryClient()
  async function pin(pinned: boolean) {
    await api.pinGoal(id, pinned)
    await qc.invalidateQueries({ queryKey: ['goals'] })
  }
  if (goals.isPending) return <p role="status">Loading goal…</p>
  if (!goal) return <p>This hour target is not available. <Link to="/goals">All goals</Link></p>
  return <div data-page="goal">
    <div className="heading"><h1>{goal.name}</h1><Link className="outline" to={'/goals/hours/' + goal.id + '/edit'}>Edit</Link></div>
    <section data-zone="goals" aria-label={goal.name}>
      {goal.setupPending ? <p>This target is waiting for you to choose the hours, the period and the start date.</p> : <>
        <div className="space"><span className="numValue">{formatMinutes(goal.accumulatedMinutes)} <small>/ {formatMinutes(goal.targetMinutes)}</small></span><b>{formatPercent(goal.accumulatedMinutes, goal.targetMinutes)}%</b></div>
        <Rail value={goal.accumulatedMinutes} max={goal.targetMinutes} label={goal.name} />
        <p className="meta">{formatMinutes(goal.remainingMinutes)} remaining · {goal.weeklyMinutes > 0 ? '+' + formatMinutes(goal.weeklyMinutes) + ' in 7 days' : 'No time in the last 7 days'}</p>
      </>}
      <div className="wrap sep">
        <button type="button" className="outline" onClick={() => void pin(!goal.pinned)}><Ico name="pin" size={15} />{goal.pinned ? 'Unpin from Home' : 'Pin to Home'}</button>
        {!goal.archived ? <button type="button" className="quiet" onClick={() => void api.archiveGoal(goal.id).then(() => qc.invalidateQueries({ queryKey: ['goals'] }))}>Retire</button> : <button type="button" className="quiet" onClick={() => void api.unarchiveGoal(goal.id).then(() => qc.invalidateQueries({ queryKey: ['goals'] }))}>Restore</button>}
      </div>
    </section>
    <section data-zone="habits" aria-label="Contributing habits">
      <div className="heading"><h2><Ico name="habit" size={20} />Contributing habits</h2></div>
      {goal.sources.map(source => <div className="sourceLine" key={source.habitId}><Link className="text" to={'/habits/' + source.habitId}>{source.name}</Link><b>{formatMinutes(source.minutes)}</b></div>)}
      <div className="space"><span>Total</span><b>{formatMinutes(goal.accumulatedMinutes)}</b></div>
    </section>
  </div>
}

export function ContrastHourEditor() {
  const params = useParams()
  const creating = params.id == null
  const id = creating ? null : Number(params.id)
  const goals = useQuery({ queryKey: ['goals'], queryFn: api.goals })
  const habits = useQuery({ queryKey: ['habits'], queryFn: api.habits })
  const goal = id == null ? undefined : goals.data?.find(item => item.id === id)
  if ((id != null && goals.isPending) || habits.isPending) return <p role="status">Loading editor…</p>
  if (id != null && goals.data && !goal) return <p>This hour target is not available.</p>
  return <HourForm goal={goal} habits={habits.data ?? []} />
}

function HourForm({ goal, habits }: { goal?: Goal; habits: Habit[] }) {
  const setup = !!goal?.setupPending
  const [name, setName] = useState(goal?.name ?? '')
  const [hours, setHours] = useState(goal && !setup ? String(goal.targetMinutes / 60) : '')
  const [hoursTouched, setHoursTouched] = useState(false)
  const [due, setDue] = useState(goal?.targetDate ?? '')
  const [start, setStart] = useState(goal?.startDate ?? '')
  const [allTime, setAllTime] = useState(setup ? false : !!goal?.countAllTime)
  const [selected, setSelected] = useState<number[]>(goal?.sources.map(source => source.habitId) ?? [])
  const [preview, setPreview] = useState<{ totalMinutes: number; recentMinutes: number; stale: boolean } | null>(null)
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const generation = useRef(0)
  const navigate = useNavigate()
  const qc = useQueryClient()
  const targetMinutes = hoursTouched || !goal || setup
    ? Math.round((Number(hours) || 0) * 60)
    : goal.targetMinutes
  useEffect(() => {
    const request = ++generation.current
    const handle = window.setTimeout(() => {
      void api.previewGoal({
        goalId: goal?.id,
        habitIds: selected,
        countAllTime: allTime,
        startDate: allTime ? null : (start || dateKey()),
        targetMinutes,
      }).then(result => {
        if (request !== generation.current) return
        setPreview({ totalMinutes: result.totalMinutes, recentMinutes: result.recentMinutes, stale: false })
      }).catch(() => {
        if (request !== generation.current) return
        setPreview(current => current ? { ...current, stale: true } : null)
      })
    }, 200)
    return () => window.clearTimeout(handle)
  }, [goal?.id, selected, allTime, start, targetMinutes])
  function toggle(habitId: number) {
    setSelected(current => current.includes(habitId) ? current.filter(id => id !== habitId) : [...current, habitId])
  }
  async function save() {
    setError('')
    if (!name.trim() || targetMinutes <= 0 || selected.length === 0 || (!allTime && !start && !goal?.startDate)) {
      setError(!allTime && !start && !goal?.startDate
        ? 'Choose a start date, or count all time.'
        : 'A name, a positive target and at least one habit are required.')
      return
    }
    const input: GoalInput = {
      name: name.trim(),
      targetHours: Math.floor(targetMinutes / 60),
      targetMinutes,
      sourceHabitIds: selected,
      countAllTime: allTime,
      startDate: start || goal?.startDate || (allTime ? dateKey() : null),
      targetDate: due || null,
      colorHex: goal?.colorHex ?? null,
      setupPending: false,
    }
    setBusy(true)
    try {
      const saved = goal ? await api.updateGoal(goal.id, input) : await api.createGoal(input)
      await qc.invalidateQueries({ queryKey: ['goals'] })
      navigate('/goals/hours/' + saved.id, { replace: true })
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not save this goal.')
    } finally { setBusy(false) }
  }
  const known = new Set(habits.map(habit => habit.id))
  const missing = (goal?.sources ?? []).filter(source => !known.has(source.habitId))
  return <form className="stack sep" onSubmit={event => { event.preventDefault(); void save() }}>
    <div className="heading"><h1>{goal ? 'Edit goal' : 'New hour target'}</h1></div>
    <div className="editor">
      <div className="stack">
        <label>Name<input value={name} required maxLength={120} onChange={event => setName(event.target.value)} /></label>
        <div className="pair">
          <label>Target hours<input type="number" min="0" step="0.01" value={hours} onChange={event => { setHoursTouched(true); setHours(event.target.value) }} /></label>
          <label>Due date<input type="date" value={due ?? ''} onChange={event => setDue(event.target.value)} /></label>
        </div>
        <div className="pick" role="group" aria-label="Time period">
          <button type="button" aria-pressed={!allTime} onClick={() => setAllTime(false)}>From a start date</button>
          <button type="button" aria-pressed={allTime} onClick={() => setAllTime(true)}>All time</button>
        </div>
        {!allTime && <label>Start date<input type="date" value={start ?? ''} onChange={event => setStart(event.target.value)} /></label>}
        <div className="entry stack"><span className="label">Hours counted</span>
          <div aria-live="polite">{preview ? <><div className="space"><span className="numValue">{formatMinutes(preview.totalMinutes)}</span><b>{formatPercent(preview.totalMinutes, Math.max(targetMinutes, 1))}%</b></div><p className="previewLine">{preview.stale ? 'Showing the last saved preview.' : '+' + formatMinutes(preview.recentMinutes) + ' in 7 days'}</p></> : <p className="previewLine">Choose habits to preview the total.</p>}</div>
        </div>
      </div>
      <fieldset><legend>Counts time from</legend>
        <p className="meta">Select one or more habits.</p>
        {habits.map(habit => <label className="sourceCheck" key={habit.id}><input type="checkbox" checked={selected.includes(habit.id)} onChange={() => toggle(habit.id)} />{habit.name}</label>)}
        {missing.map(source => <label className="sourceCheck" key={source.habitId}><input type="checkbox" checked={selected.includes(source.habitId)} onChange={() => toggle(source.habitId)} />{source.name}<small>Archived</small></label>)}
      </fieldset>
    </div>
    {error && <p className="warn" role="alert">{error}</p>}
    <div className="editorFooter">
      <button type="submit" className="primary" disabled={busy}>{goal ? 'Save changes' : 'Create hour target'}</button>
      <button type="button" className="outline" onClick={() => navigate(-1)}>Cancel</button>
    </div>
  </form>
}
