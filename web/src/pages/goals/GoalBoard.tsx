import { useSearchParams, Link } from 'react-router-dom'
import type { Habit } from '../../api'
import { habitStyle } from '../../habitColor'
import { skillGoalsApi, stepCount, type GoalHorizon, type GoalPlacement, type SkillGoal } from '../../skillGoals'
import { Button, Card, Icon, ListRow, Pill, Progress, SectionHead, Tabs } from '../../ui'
import { haptic } from '../../ui/feedback'
import { useToast } from '../../ui/hooks'
import { useGoalAction } from './useGoalAction'
import { TimeTargets } from '../habits/Goals'
import GoalHabitLabel from './GoalHabitLabel'
import { countLabel, goalUrl, horizonNames, logUnit, placementNames, tierNames } from './goals'

type Shelf = Exclude<GoalPlacement, 'focus'>
const shelves: Shelf[] = ['next', 'backlog', 'done']
const pageSize = 20

function FocusCard({ goal, habit }: { goal: SkillGoal; habit?: Habit }) {
  const action = useGoalAction()
  const toast = useToast()
  const canLog = goal.countTarget != null && goal.countValue < goal.countTarget
  const { done: doneSteps, total: totalSteps } = stepCount(goal)
  const nextStep = goal.steps.find(s => !s.doneOn)
  return <article className="sg-card goal-progress-card" style={habit && habitStyle(habit)} aria-label={goal.title}>
    <div className="sg-card__head"><div>
      <h3 className="sg-card__title"><Link to={goalUrl(goal.id)}>{goal.title}</Link></h3>
      <small className="hb-hint"><GoalHabitLabel habit={habit}/> · {horizonNames[goal.horizon]}</small>
    </div><Pill>{tierNames[goal.tier]} · {goal.rewardXp.toLocaleString()} XP</Pill></div>
    {goal.note && <p className="sg-card__note">{goal.note}</p>}
    {goal.countTarget != null && <>
      <div className="sg-card__line"><span>{countLabel(goal)}</span>{!canLog && <span className="sg-good">Target reached</span>}</div>
      <Progress value={goal.countValue} max={goal.countTarget} label={goal.title + ' progress'}/>
    </>}
    {totalSteps > 0 && <>
      <div className="sg-card__line"><span>{doneSteps} of {totalSteps} steps</span>{!nextStep && <span className="sg-good">All steps done</span>}</div>
      <Progress value={doneSteps} max={totalSteps} label={`${goal.title}: ${doneSteps} of ${totalSteps} steps`} />
      {nextStep && <label className="sg-step" style={{ marginTop: 4 }}>
        <input type="checkbox" checked={false} disabled={action.isPending} onChange={() => {
          haptic()
          action.mutate(() => skillGoalsApi.editStep(goal.id, nextStep.id, { done: true }))
        }} />
        <span>Next: {nextStep.title}</span>
      </label>}
    </>}
    <div className="hb-sheet__row hb-sheet__row--wrap goal-actions">
      <Button size="sm" variant={!canLog && nextStep ? 'ghost' : 'primary'} icon={canLog ? 'plus' : 'check'}
        disabled={action.isPending || (!canLog && !!nextStep)}
        onClick={() => action.mutate(
          () => canLog ? skillGoalsApi.setCount(goal.id, goal.countValue + 1, goal.countValue) : skillGoalsApi.setDone(goal.id, true),
          { onSuccess: saved => { if (!canLog && 'doneOn' in saved && saved.doneOn) toast.show({ message: `Goal complete · +${saved.rewardXp.toLocaleString()} XP` }) } },
        )}>
        {canLog ? logUnit(goal.countUnit) : 'Mark complete'}
      </Button>
      {habit && <Link className="ui-btn ui-btn--quiet ui-btn--sm" to={'/focus/' + habit.id} aria-label={'Open Focus for ' + habit.name}><Icon name="play" size={16}/>Open Focus</Link>}
    </div>
    {action.error && <p role="alert" className="hb-error">{action.error.message}</p>}
  </article>
}

export default function GoalBoard({ goals, habits, onNew }: { goals: SkillGoal[]; habits: Habit[]; onNew: () => void }) {
  const [params, setParams] = useSearchParams()
  const selected = params.get('shelf')
  const shelf: Shelf = shelves.find(key => key === selected) ?? 'next'
  const query = params.get('q') ?? '', habitFilter = params.get('filterHabit') ?? '', horizon = params.get('horizon') ?? ''
  const update = (values: Record<string,string>) => {
    const next = new URLSearchParams(params)
    next.delete('page')
    for (const [k,v] of Object.entries(values)) { if (v) next.set(k,v); else next.delete(k) }
    setParams(next, {replace:true, preventScrollReset:true})
  }
  const byHabit = new Map(habits.map(h => [h.id, h]))
  const groups: Record<GoalPlacement, SkillGoal[]> = {focus: [], next: [], backlog: [], done: []}
  for (const goal of goals) groups[goal.placement].push(goal)
  const collection = groups[shelf]
  const words = query.trim().toLocaleLowerCase()
  const matches = collection.filter(g => (!habitFilter || String(g.habitId) === habitFilter) && (!horizon || g.horizon === horizon) &&
    (!words || [g.title,g.note,byHabit.get(g.habitId)?.name,horizonNames[g.horizon],tierNames[g.tier]].some(v => v?.toLocaleLowerCase().includes(words))))
  const last = Math.max(1, Math.ceil(matches.length / pageSize))
  const page = Math.max(1, Math.min(last, parseInt(params.get('page') ?? '1', 10) || 1))
  const offset = (page - 1) * pageSize
  const filterable = collection.length > 0 && (shelf !== 'next' || collection.length > 4 || !!query || !!habitFilter || !!horizon)
  const empty = collection.length ? 'No matching goals.' : shelf === 'backlog' ? 'Your backlog is empty.' : shelf === 'done' ? 'No completed goals yet.' : 'No goals up next.'

  return <div className="hb-page goal-board">
    <header className="hb-head"><div><h1>Goals</h1><p className="hb-head__summary"><b>{groups.focus.length}</b> in focus · <b>{groups.next.length}</b> up next</p></div>
      <Button size="sm" variant="quiet" icon="plus" onClick={onNew} disabled={!habits.length}>New goal</Button></header>
    <section aria-labelledby="goals-focus-title"><SectionHead title="In focus" aside="One goal per habit" id="goals-focus-title"/>
      {groups.focus.length ? <div className="hb-goals__grid">{groups.focus.map(goal => <FocusCard key={goal.id} goal={goal} habit={byHabit.get(goal.habitId)}/>)}</div> :
        <Card><p className="hb-hint">{!habits.length ? <Link to="/habits">Add a habit to start setting goals.</Link> :
          goals.length ? 'Choose a saved goal to put it in focus for its habit.' : 'Add your first goal and choose the habit it belongs to.'}</p></Card>}
    </section>
    <section className="goal-library" aria-labelledby="goals-library-title"><SectionHead title="Goal library" id="goals-library-title"/>
      <Tabs value={shelf} label="Goal library" onChange={value => update({shelf:value,q:'',filterHabit:'',horizon:''})}
        options={shelves.map(key => ({value:key, label:placementNames[key] + ' · ' + groups[key].length.toLocaleString()}))}/>
      {filterable && <div className="goal-library-filters">
        <label className="hb-field"><span>Search goals</span><input type="search" className="hb-input" value={query} onChange={e => update({q:e.target.value})}/></label>
        <label className="hb-field"><span>Habit</span><select className="hb-input" value={habitFilter} onChange={e => update({filterHabit:e.target.value})}>
          <option value="">All habits</option>{habits.map(h => <option value={h.id} key={h.id}>{h.name}</option>)}</select></label>
        <label className="hb-field"><span>Timeframe</span><select className="hb-input" value={horizon} onChange={e => update({horizon:e.target.value})}>
          <option value="">All timeframes</option>{(Object.keys(horizonNames) as GoalHorizon[]).map(h => <option value={h} key={h}>{horizonNames[h]}</option>)}</select></label>
      </div>}
      {matches.length ? <Card flush aria-label={placementNames[shelf] + ' goals'}>{matches.slice(offset,offset+pageSize).map(g =>
        <ListRow key={g.id} to={goalUrl(g.id)} title={g.title} meta={<>
          <GoalHabitLabel habit={byHabit.get(g.habitId)}/> · {horizonNames[g.horizon]}{g.parentGoalId ? ' · Milestone' : ''} · {g.rewardXp.toLocaleString()} XP
        </>}/>)}</Card> :
        <Card><p className="hb-hint" role="status">{empty}</p></Card>}
      {(last > 1 || (filterable && matches.length > 0)) && <div className="goal-library-pages">
        <span className="hb-hint" role="status">{last > 1 ? (offset+1).toLocaleString() + '–' + Math.min(offset+pageSize,matches.length).toLocaleString() + ' of ' : ''}{matches.length.toLocaleString()} {matches.length === 1 ? 'goal' : 'goals'}</span>
        {last > 1 && <div className="hb-sheet__row"><Button size="sm" variant="quiet" disabled={page === 1} onClick={() => update({page:String(page-1)})}>Previous</Button>
          <Button size="sm" variant="quiet" disabled={page === last} onClick={() => update({page:String(page+1)})}>Next</Button></div>}
      </div>}
    </section>
    <TimeTargets habits={habits}/>
  </div>
}
