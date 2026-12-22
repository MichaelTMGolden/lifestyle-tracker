import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, type Goal, type Habit } from '../api'
import { useSkillGoals } from '../pages/habits/useSkillGoals'
import { goalPace } from '../pages/habits/stats'
import { daysBetween, fmtDaySpan } from '../lib'
import { horizonNames, tierNames, placementNames } from '../pages/goals/goals'
import type { SkillGoal } from '../skillGoals'
import { formatMinutes, formatPercent, habitIcon, hourPin, type PinMeter } from './present'
import { Ico } from './icons'
import { DeleteGoal, GoalHeading, GoalLine, Rail, SkillLine } from './GoalParts'
import { SkillEditorPage } from './SkillEditorPage'
import { goalDate } from './goalHelpers'
import './goals.css'

export { default as ContrastHourEditor } from './HourEditor'
export { default as ContrastSkillDetail } from './SkillDetail'

export default function ContrastGoals() {
  const [params] = useSearchParams()
  const navigate = useNavigate()
  const hours = useQuery({ queryKey: ['goals'], queryFn: api.goals })
  const skills = useSkillGoals()
  const habits = useQuery({ queryKey: ['habits'], queryFn: api.habits })
  if (params.get('new') === '1') return <SkillEditorPage />
  const names = new Map((habits.data ?? []).map(h => [h.id, h.name]))
  const hourPins = (hours.data ?? []).map(hourPin).filter((pin): pin is PinMeter => !!pin)
  const skillPins = skills.all.filter(goal => !goal.doneOn && goal.placement === 'focus')
  const upNext = skills.all.filter(goal => !goal.doneOn && goal.placement === 'next').length
  const active = (hours.data ?? []).filter(goal => !goal.archived)
  const retired = (hours.data ?? []).filter(goal => goal.archived)
  const count = hourPins.length + skillPins.length
  const ready = hours.data && skills.loaded && !skills.error
  return <div data-page="goals">
    <div className="space topline goalsTop">
      <div className="overview"><h1>Goals</h1>{ready && <div className="meta">{count + ' pinned · ' + upNext + ' up next'}</div>}</div>
      <div className="group">
        <button className="outline" onClick={() => navigate('/goals/hours/new')}><Ico name="clock" size={15} />New hour target</button>
        <button className="primary" onClick={() => navigate('/goals?new=1')}><Ico name="plus" size={15} />New skill goal</button>
      </div>
    </div>
    {(hours.isPending || !skills.loaded) && <p role="status">Loading goals…</p>}
    {(hours.isError || skills.error || habits.isError) && <p role="alert">Couldn’t load all goals and habits. <button className="link" onClick={() => { void hours.refetch(); void skills.refetch(); void habits.refetch() }}>Retry</button></p>}
    <div className="cols goalColumns">
      <div className="stack">
        <section className="pinned" data-zone="goals" aria-label="Pinned goals">
          <div className="heading"><h2><Ico name="pin" size={20} />Pinned goals</h2></div>
          {hourPins.map(pin => <GoalLine key={pin.key} pin={pin} />)}
          {skillPins.map(goal => <SkillLine key={'skill:' + goal.id} goal={goal} habitName={names.get(goal.habitId) ?? 'Habit'} />)}
          {!count && ready && <div className="meta">Open a goal to pin it here.</div>}
        </section>
        <SkillLibrary goals={skills.all} habits={habits.data ?? []} ready={skills.loaded && !skills.error} />
      </div>
      <section data-zone="plan" aria-label="Hour targets">
        <div className="heading"><h2><Ico name="clock" size={20} />Hour targets</h2>{hours.data && <span className="badge">{active.length}</span>}</div>
        {active.map(goal => <HourCard key={goal.id} goal={goal} habits={habits.data ?? []} />)}
        {hours.data && active.length === 0 && <div className="meta">No active hour targets.</div>}
        {retired.length > 0 && <div className="heading section"><h2>Completed hour targets</h2></div>}
        {retired.map(goal => {
          const pin = hourPin({ ...goal, archived: false, pinned: true })
          return pin && <GoalLine key={pin.key} pin={{ ...pin, context: goal.completedOn ? goalDate(goal.completedOn) : '' }} />
        })}
        {hours.data && !active.some(g => g.name === 'Music practice hours') && <MusicSetup habits={habits.data ?? []} />}
      </section>
    </div>
  </div>
}

function SkillLibrary({ goals, habits, ready }: { goals: SkillGoal[]; habits: Habit[]; ready: boolean }) {
  const [params, setParams] = useSearchParams()
  const selected = params.get('shelf')
  const shelf = selected === 'backlog' || selected === 'done' ? selected : 'next'
  const query = params.get('q') ?? '', habit = params.get('filterHabit') ?? '', horizon = params.get('horizon') ?? ''
  function update(values: Record<string, string>) {
    const next = new URLSearchParams(params)
    next.delete('page')
    for (const [k,v] of Object.entries(values)) { if (v) next.set(k,v); else next.delete(k) }
    setParams(next, { replace: true, preventScrollReset: true })
  }
  const names = new Map(habits.map(h => [h.id, h.name]))
  const collection = goals.filter(g => g.doneOn ? shelf === 'done' : g.placement === shelf)
  const words = query.trim().toLocaleLowerCase()
  const matches = collection.filter(g => (!habit || String(g.habitId) === habit) && (!horizon || g.horizon === horizon) &&
    (!words || [g.title,g.note,names.get(g.habitId),horizonNames[g.horizon],tierNames[g.tier]].some(v => v?.toLocaleLowerCase().includes(words))))
  const last = Math.max(1, Math.ceil(matches.length / 20))
  const page = Math.max(1, Math.min(last, parseInt(params.get('page') ?? '1', 10) || 1))
  const offset = (page - 1) * 20
  const filterable = collection.length > (shelf === 'next' ? 4 : 0) || !!query || !!habit || !!horizon
  return <section data-zone="habits" aria-label="Skill goals">
    <div className="heading section"><h2><Ico name="target" size={20} />Skill goals</h2></div>
    <div className="pick" role="group" aria-label="Skill goal placement">
      {(['next','backlog','done'] as const).map(id => <button key={id} type="button" aria-pressed={shelf === id}
        onClick={() => update({ shelf:id, q:'', filterHabit:'', horizon:'' })}>{placementNames[id]}</button>)}
    </div>
    {filterable && <div className="stack sep">
      <label>Search goals<input type="search" value={query} onChange={e => update({ q:e.target.value })} /></label>
      <div className="pair">
        <label>Habit<select value={habit} onChange={e => update({ filterHabit:e.target.value })}>
          <option value="">All habits</option>{habits.map(h => <option key={h.id} value={h.id}>{h.name}</option>)}
        </select></label>
        <label>Timeframe<select value={horizon} onChange={e => update({ horizon:e.target.value })}>
          <option value="">All timeframes</option>{Object.entries(horizonNames).map(([v,n]) => <option key={v} value={v}>{n}</option>)}
        </select></label>
      </div>
    </div>}
    {matches.slice(offset,offset+20).map(goal => <SkillLine key={goal.id} goal={goal} habitName={names.get(goal.habitId) ?? 'Habit'} shelf />)}
    {ready && !matches.length && <div className="empty">{collection.length ? 'No matching goals.' : 'No skill goals here.'}</div>}
    {last > 1 && <div className="space">
      <button className="link" disabled={page === 1} onClick={() => update({ page:String(page-1) })}>Previous</button>
      <span className="meta" role="status">{offset+1}–{Math.min(offset+20,matches.length)} of {matches.length}</span>
      <button className="link" disabled={page === last} onClick={() => update({ page:String(page+1) })}>Next</button>
    </div>}
  </section>
}

function MusicSetup({ habits }: { habits: Habit[] }) {
  const navigate = useNavigate()
  const qc = useQueryClient()
  const status = useQuery({ queryKey:['practise-hub-status'], queryFn:api.practiseHubStatus, retry:false })
  const mapping = status.data?.habits
  const mapped = mapping ? [mapping.voice, mapping.guitar, mapping.writing].filter((id): id is number => id != null) : []
  const setup = useMutation({
    mutationFn: async () => {
      const sourceHabitIds = [...new Set(mapped.length ? mapped : habits.filter(h => /^(sing|voice|guitar|writing|lyrics|songwriting)/i.test(h.name.trim())).map(h => h.id))]
      if (!sourceHabitIds.length) throw new Error('Map your practice habits in Connect first.')
      return api.createGoal({ name:'Music practice hours', targetHours:0, setupPending:true, sourceHabitIds })
    },
    retry: false,
    onSuccess: async saved => {
      await qc.invalidateQueries({ queryKey:['goals'] })
      navigate('/goals/hours/' + saved.id + '/edit')
    },
  })
  if (!status.data?.hasKey && !mapped.length) return null
  return <>
    <button className="link sep" disabled={setup.isPending} onClick={() => setup.mutate()}>Set up Music practice hours</button>
    {setup.error && <p role="alert" className="warn">{setup.error.message}</p>}
  </>
}

function HourCard({ goal, habits }: { goal: Goal; habits: Habit[] }) {
  const navigate = useNavigate()
  const path = '/goals/hours/' + goal.id
  return <div className="entry stack">
    <div className="space"><b>{goal.name}</b>
      <button className="link" onClick={() => navigate(path + '/edit')} aria-label={'Edit ' + goal.name}><Ico name="pen" size={14} />{goal.setupPending ? 'Finish setup' : 'Edit'}</button>
    </div>
    {goal.setupPending ? <div className="meta">{formatMinutes(goal.accumulatedMinutes)} recorded from these habits.</div> : <>
      <div className="space">
        <span className="numValue">{formatMinutes(goal.accumulatedMinutes) + ' '}<small>{'/ ' + formatMinutes(goal.targetMinutes)}</small></span>
        <b className="accent">{formatPercent(goal.accumulatedMinutes, goal.targetMinutes) + '%'}</b>
      </div>
      <Rail value={goal.accumulatedMinutes} max={goal.targetMinutes} label={goal.name} />
    </>}
    <div>{goal.sources.map(source => <div className="line rule rowItem" key={source.habitId}>
      <span className="accent"><Ico name={habitIcon(source.name, habits.find(h => h.id === source.habitId)?.tracksTime ?? true)} size={16} /></span>
      <button className="grow left" onClick={() => navigate('/habits/' + source.habitId)}>{source.name}</button>
      <span className="num">{formatMinutes(source.minutes)}</span>
    </div>)}</div>
    <div className="space"><div className="meta">{goal.setupPending ? 'Finish setup' : goal.state === 'complete' ? 'Complete' : periodLabel(goal)}</div>
      <button className="link" onClick={() => navigate(path)}>View goal<Ico name="arrow" size={14} /></button></div>
  </div>
}

function periodLabel(goal: Goal) {
  return goal.countAllTime ? 'All time' : goal.startDate ? 'From ' + goalDate(goal.startDate) : 'From the start date'
}

function Info({ label, value }: { label: string; value: string }) {
  return <div className="space row rule"><span className="dim">{label}</span><b>{value}</b></div>
}

export function ContrastHourDetail() {
  const id = Number(useParams().id)
  const goals = useQuery({ queryKey: ['goals'], queryFn: api.goals })
  const habits = useQuery({ queryKey: ['habits'], queryFn: api.habits })
  const goal = goals.data?.find(item => item.id === id)
  const navigate = useNavigate()
  const qc = useQueryClient()
  const refresh = () => qc.invalidateQueries({ queryKey:['goals'] })
  const action = useMutation({
    mutationFn:async (op: 'pin' | 'archive' | 'restore') => {
      if (op === 'pin') await api.pinGoal(id, !goal?.pinned)
      else if (op === 'restore') await api.unarchiveGoal(id)
      else await api.archiveGoal(id)
    },
    onSuccess: () => {
      try { localStorage.setItem('pd:hour-goals-changed', crypto.randomUUID()) } catch { /* another tab will refresh on focus */ }
    },
    onSettled: refresh, retry:false,
  })
  if (goals.isPending) return <p role="status">Loading goal…</p>
  if (goals.isError && !goal) return <p role="alert">Couldn’t load goals. <button className="link" onClick={() => void goals.refetch()}>Retry</button></p>
  if (!goal) return <p>This hour target is no longer available. <Link to="/goals">Goals</Link></p>
  const edit = '/goals/hours/' + id + '/edit'
  const done = goal.state === 'complete'
  const pace = goalPace(goal)
  const amount = formatMinutes(goal.accumulatedMinutes)
  return <div data-page="goal">
    <GoalHeading title={goal.name} subtitle={done ? 'Hour target · Complete' : 'Hour target'} edit={edit} setup={goal.setupPending} />
    <div className="cols">
      <section className="stack" data-zone="goals" aria-label={goal.name}>
        {goal.setupPending ? <p>{amount} recorded. Choose a target, period and start date to track progress.</p> : <>
          <div className="entry stack">
            <div className="space"><div className="big">{amount + ' '}<small>{'/ ' + formatMinutes(goal.targetMinutes)}</small></div>
              <b className="accent">{formatPercent(goal.accumulatedMinutes, goal.targetMinutes) + '%'}</b></div>
            <Rail value={goal.accumulatedMinutes} max={goal.targetMinutes} label={goal.name} />
            <div className="space"><div className="meta">{goal.remainingMinutes ? formatMinutes(goal.remainingMinutes) + ' remaining' : 'Target reached'}</div>
              <span className="accent meta">{'+' + formatMinutes(goal.sevenDayMinutes ?? goal.weeklyMinutes) + ' in 7 days'}</span></div>
          </div>
          <div>
            <Info label="Time counted" value={periodLabel(goal)} />
            {goal.targetDate && <Info label={goal.state === 'overdue' ? 'Target date passed' : 'Target date'} value={goalDate(goal.targetDate)} />}
            {!done && goal.state !== 'overdue' && goal.requiredDailyRateMinutes != null && <Info label="Needed per day" value={formatMinutes(Math.ceil(goal.requiredDailyRateMinutes))} />}
            {!done && <Info label="At the four-week pace" value={goal.projectedDate ? goalDate(goal.projectedDate, true) : 'No recent practice'} />}
            {goal.targetDate && pace && !done && <Info label="Pace" value={pace.text} />}
            {done && goal.completedOn && <Info label="Completed" value={goalDate(goal.completedOn) + (goal.startDate ? ' in ' + fmtDaySpan(Math.max(1, daysBetween(goal.startDate, goal.completedOn))) : '')} />}
          </div>
          <div className="wrap">
            {goal.archived ? <button className="outline" disabled={action.isPending} onClick={() => action.mutate('restore')}>Restore</button> : <>
              <button className="outline" disabled={action.isPending} onClick={() => action.mutate('pin')}><Ico name="pin" size={15} />{goal.pinned ? 'Unpin from Home' : 'Pin to Home'}</button>
              {done && <button className="subtle" disabled={action.isPending} onClick={() => action.mutate('archive')}>Move to completed</button>}
            </>}
          </div>
          {action.error && <p role="alert" className="warn">{action.error.message}</p>}
        </>}
      </section>
      <section data-zone="habits" aria-label="Contributing habits">
        <div className="heading"><h2><Ico name="habit" size={20} />Contributing habits</h2><span className="badge">{goal.sources.length}</span></div>
        {goal.sources.map(source => {
          const timed = habits.data?.find(h => h.id === source.habitId)?.tracksTime
          return <div className="sourceLine" key={source.habitId}>
            <span className="accent"><Ico name={habitIcon(source.name, timed ?? true)} size={18} /></span>
            <div className="grow"><button className="left block" onClick={() => navigate('/habits/' + source.habitId)}>{source.name}</button>
              <Rail value={source.minutes} max={Math.max(1, goal.accumulatedMinutes)} label={source.name} /></div>
            <b className="num">{formatMinutes(source.minutes)}</b>
            {timed && <button className="link" aria-label={'Log ' + source.name} onClick={() => navigate('/habits/' + source.habitId + '?log=1')}><Ico name="plus" size={14} />Log</button>}
          </div>
        })}
        <div className="space rule row"><b>Total</b><strong>{amount}</strong></div>
        <button className="link" onClick={() => navigate(edit)}>Change habits or period</button>
      </section>
    </div>
    <DeleteGoal key={id} notice={'Delete “' + goal.name + '”? Habit logs stay in place.'} remove={async () => { await api.deleteGoal(id); await refresh() }} />
  </div>
}
