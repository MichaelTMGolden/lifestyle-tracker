import { useState, type FormEvent } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { api, type Habit } from '../api'
import { MAX_STEPS, MAX_TITLE, skillGoalsApi, stepCount, type SkillGoal } from '../skillGoals'
import { useGoalAction } from '../pages/goals/useGoalAction'
import { focusNotice, goalAncestors, horizonNames, placementNames, tierNames } from '../pages/goals/goals'
import { levelsFor } from '../pages/habits/useLevels'
import { SKILL_GOALS_KEY, useSkillGoals } from '../pages/habits/useSkillGoals'
import { useToast } from '../ui/hooks'
import { haptic } from '../ui/feedback'
import { Ico } from './icons'
import { formatMinutes, habitIcon } from './present'
import { DeleteGoal, GoalHeading, Rail, SkillLine } from './GoalParts'
import { SkillEditorPage } from './SkillEditorPage'

export default function SkillDetail() {
  const id = Number(useParams().id)
  const [params] = useSearchParams()
  const habits = useQuery({ queryKey: ['habits'], queryFn: api.habits })
  const skills = useSkillGoals()
  if (!skills.loaded || habits.isPending) return <p role="status">Loading goal…</p>
  if (skills.error || habits.isError) return <p role="alert">Couldn’t load the goal.
    <button className="link" onClick={() => { void habits.refetch(); void skills.refetch() }}>Retry</button></p>
  const goal = skills.all.find(g => g.id === id)
  if (!goal) return <p>Goal unavailable. <Link to="/goals">Goals</Link></p>
  const milestone = params.get('milestone') === '1'
  if (params.get('edit') === '1' || milestone) return <SkillEditorPage current={goal} milestone={milestone} />
  return <Detail key={goal.id} goal={goal} goals={skills.all} habit={habits.data.find(h => h.id === goal.habitId)} />
}

function Detail({ goal, goals, habit }: { goal: SkillGoal; goals: SkillGoal[]; habit?: Habit }) {
  const action = useGoalAction()
  const toast = useToast()
  const navigate = useNavigate()
  const qc = useQueryClient()
  const children = goals.filter(g => g.parentGoalId === goal.id)
  const path = goalAncestors(goal, goals)
  const active = goal.placement === 'focus', done = !!goal.doneOn
  const unfinished = goal.countTarget != null && goal.countValue < goal.countTarget
  const notice = done || active ? '' : focusNotice(goals, goal.habitId, goal.id)
  const challenges = useQuery({ queryKey:['challenges'], queryFn:api.challenges, enabled:goal.challengeId != null })
  const linked = challenges.data?.find(c => c.id === goal.challengeId)
  const habitName = habit?.name ?? 'Archived habit'
  const level = habit && levelsFor([habit], goals).byHabit.get(habit.id)
  const change = (placement: 'focus' | 'next' | 'backlog') => action.mutate(() => skillGoalsApi.setPlacement(goal.id, placement))
  const complete = () => action.mutate(() => skillGoalsApi.setDone(goal.id, !done), {
    onSuccess: saved => toast.show({ message: saved.doneOn ? 'Goal complete · +' + saved.rewardXp.toLocaleString() + ' XP' : 'Goal reopened in Backlog.' }),
  })
  const adjust = (delta: number) => action.mutate(() => skillGoalsApi.setCount(goal.id, goal.countValue + delta, goal.countValue))
  return <div data-page="goal">
    <GoalHeading title={goal.title} subtitle={habitName + ' · ' + horizonNames[goal.horizon]} edit="?edit=1" />
    <div className="cols">
      <section data-zone="goals" aria-label="Goal progress">
        <div className="entry stack">
          <div className="space"><b>{placementNames[goal.placement]}</b>
            <div className="meta">{tierNames[goal.tier] + ' · ' + goal.rewardXp.toLocaleString() + ' XP'}</div></div>
          {goal.note && <div><div className="meta">Completion check</div><p>{goal.note}</p></div>}
          {goal.countTarget != null && <>
            <div className="space"><strong>{goal.countValue} / {goal.countTarget} {goal.countUnit}</strong>
              {!done && <div className="line">
                <button className="outline" aria-label="Subtract one" disabled={!goal.countValue || action.isPending} onClick={() => adjust(-1)}>−1</button>
                <button className="subtle" aria-label="Add one" disabled={!unfinished || action.isPending} onClick={() => adjust(1)}>+1</button>
              </div>}
            </div>
            <Rail value={goal.countValue} max={goal.countTarget} label={goal.title} />
          </>}
          <div className="space">
            <div className="meta">{'Recorded practice · ' + formatMinutes(goal.investedMinutes ?? 0)}</div>
            {active && habit?.tracksTime && <button className="link" onClick={() => navigate('/focus/' + goal.habitId)}>Open Focus<Ico name="arrow" size={14} /></button>}
          </div>
          <div className="wrap">
            {done ? <button className="outline" disabled={action.isPending} onClick={complete}>Reopen</button> : <>
              <button className="outline" disabled={action.isPending} aria-describedby={notice ? 'goal-focus-notice' : undefined}
                onClick={() => change(active ? 'next' : 'focus')}><Ico name="pin" size={15} />{active ? 'Unpin from Home' : 'Pin to Home'}</button>
              {!active && goal.placement !== 'next' && <button className="quiet" disabled={action.isPending} onClick={() => change('next')}>Move to Up next</button>}
              {goal.placement !== 'backlog' && <button className="quiet" disabled={action.isPending} onClick={() => change('backlog')}>Move to Backlog</button>}
              <button className="subtle" disabled={unfinished || action.isPending} onClick={complete}>Mark complete</button>
            </>}
          </div>
          {notice && <div className="warn" id="goal-focus-notice">{notice}</div>}
          {unfinished && !done && <div className="meta">Reach the target count to mark this complete.</div>}
          {action.error && <p className="warn" role="alert">{action.error.message}</p>}
        </div>
        <Checklist goal={goal} />
      </section>
      <section data-zone="habits" aria-label="Milestones">
        <div className="heading"><h2><Ico name="flag" size={20} />Milestones</h2>
          <button className="link" onClick={() => navigate('?milestone=1')}><Ico name="plus" size={14} />Add milestone</button></div>
        {children.length ? children.map(g => <SkillLine key={g.id} goal={g} habitName={habitName} />) : <div className="meta">No milestones yet.</div>}
        {path.length > 0 && <>
          <div className="heading section"><h2>{path.length === 1 ? 'Parent goal' : 'Goal path'}</h2></div>
          {path.map(g => <SkillLine key={g.id} goal={g} habitName={habitName} />)}
        </>}
        <div className="heading section"><h2>Linked habit</h2></div>
        {habit ? <button className="dest" onClick={() => navigate('/habits/' + habit.id)}
          title={level && 'Level ' + level.level + ' · ' + level.xp.toLocaleString() + ' XP'}>
          <Ico name={habitIcon(habit.name, habit.tracksTime)} size={19} /><span className="grow">{habit.name}</span><Ico name="right" size={16} />
        </button> : <div className="meta">{habitName}</div>}
        {goal.challengeId != null && <>
          <div className="heading section"><h2>Linked challenge</h2></div>
          <button className="dest" onClick={() => navigate('/challenges#challenge-' + goal.challengeId)}>
            <Ico name="chain" size={19} /><span className="grow">{linked?.name ?? 'View challenge'}
              {linked && <small>{linked.mode === 'Quantity' ? linked.total + ' / ' + linked.target + ' ' + (linked.unit ?? '') :
                linked.currentStreak + ' / ' + linked.target + ' days' + (linked.isComplete ? ' · Finished' : '')}</small>}</span><Ico name="right" size={16} />
          </button>
        </>}
        <DeleteGoal notice={'Delete “' + goal.title + '” and its checklist?' + (children.length ? ' Its milestones will remain in your goal library.' : '')}
          remove={async () => { await skillGoalsApi.remove(goal.id); await qc.invalidateQueries({ queryKey: SKILL_GOALS_KEY }) }} />
      </section>
    </div>
  </div>
}

function Checklist({ goal }: { goal: SkillGoal }) {
  const action = useGoalAction()
  const [editing, setEditing] = useState<number | null>(null)
  const [title, setTitle] = useState('')
  const { done, total } = stepCount(goal)
  function reset() { setEditing(null); setTitle('') }
  function save(e: FormEvent) {
    e.preventDefault()
    if (!title.trim() || action.isPending) return
    action.mutate(() => editing == null ? skillGoalsApi.addStep(goal.id, title.trim()) :
      skillGoalsApi.editStep(goal.id, editing, { title:title.trim() }), { onSuccess:reset })
  }
  return <>
    <div className="heading section"><h2>Checklist</h2><span className="badge">{done + ' / ' + total}</span></div>
    {goal.steps.map(s => <div key={s.id} className="line rule">
      <button className="tick" role="checkbox" aria-label={s.title} aria-checked={!!s.doneOn} disabled={!!goal.doneOn || action.isPending}
        onClick={() => { haptic(); action.mutate(() => skillGoalsApi.editStep(goal.id, s.id, { done:!s.doneOn })) }}>
        <span>{s.doneOn && <Ico name="check" size={15} />}</span>
      </button>
      {goal.doneOn ? <span className="text grow">{s.title}</span> : <>
        <button className="text grow" aria-label={'Rename ' + s.title} disabled={action.isPending}
          onClick={() => { setEditing(s.id); setTitle(s.title); document.getElementById('goal-step-title')?.focus() }}>{s.title}</button>
        <button className="quiet" aria-label={'Remove ' + s.title} disabled={action.isPending}
          onClick={() => action.mutate(() => skillGoalsApi.removeStep(goal.id, s.id), { onSuccess:() => { if (editing === s.id) reset() } })}><Ico name="cross" size={15} /></button>
      </>}
    </div>)}
    {!goal.doneOn && (editing != null || total < MAX_STEPS) && <form className="inlineStep" onSubmit={save}>
      <input id="goal-step-title" aria-label="Checklist step" required maxLength={MAX_TITLE} placeholder="Next step" value={title} onChange={e => setTitle(e.target.value)} />
      <button className="outline" disabled={action.isPending}>{editing != null ? 'Save' : 'Add step'}</button>
      {editing != null && <button type="button" className="quiet" onClick={reset}>Cancel</button>}
    </form>}
    {action.error && <p className="warn" role="alert">{action.error.message}</p>}
  </>
}
