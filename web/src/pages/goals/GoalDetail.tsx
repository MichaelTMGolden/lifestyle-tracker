import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, type Habit } from '../../api'
import { habitStyle } from '../../habitColor'
import { skillGoalsApi, type OpenPlacement, type SkillGoal } from '../../skillGoals'
import { Button, Card, Icon, ListRow, Pill, Progress, SectionHead, Sheet } from '../../ui'
import { useToast } from '../../ui/hooks'
import { countLabel, focusNotice, goalAncestors, goalUrl, horizonNames, placementNames, tierNames } from './goals'
import { levelsFor } from '../habits/useLevels'
import { SKILL_GOALS_KEY } from '../habits/useSkillGoals'
import { useGoalAction } from './useGoalAction'
import GoalSteps from './GoalSteps'
import GoalHabitLabel from './GoalHabitLabel'
import type { EditorState } from './GoalEditor'

export default function GoalDetail({goal, goals, habit, onEdit}: {
  goal: SkillGoal; goals: SkillGoal[]; habit?: Habit; onEdit:(state:EditorState) => void
}) {
  const action = useGoalAction(), toast = useToast(), navigate = useNavigate(), queryClient = useQueryClient()
  const [confirmDelete,setConfirmDelete] = useState(false)
  const remove = useMutation({mutationFn:() => skillGoalsApi.remove(goal.id), onSuccess:async () => {
    await queryClient.invalidateQueries({queryKey:SKILL_GOALS_KEY})
    navigate('/goals', {replace:true})
    toast.show({message:'Goal deleted.'})
  }})
  const level = habit && levelsFor([habit],goals).byHabit.get(habit.id)
  const children = goals.filter(g => g.parentGoalId === goal.id), path = goalAncestors(goal,goals)
  const active = goal.placement === 'focus', done = !!goal.doneOn
  const unfinished = goal.countTarget != null && goal.countValue < goal.countTarget
  const notice = done || active ? '' : focusNotice(goals,goal.habitId,goal.id)
  const challenges = useQuery({queryKey:['challenges'], queryFn:api.challenges, enabled:goal.challengeId != null})
  const linked = challenges.data?.find(c => c.id === goal.challengeId)
  const changePlacement = (placement: OpenPlacement) => action.mutate(() => skillGoalsApi.setPlacement(goal.id,placement))
  const complete = () => action.mutate(() => skillGoalsApi.setDone(goal.id,!done), {
    onSuccess: saved => toast.show({message: saved.doneOn ? 'Goal complete · +' + saved.rewardXp.toLocaleString() + ' XP' : 'Goal reopened in Backlog.'})
  })

  return <div className="hb-page hb-detail goal-detail">
    <header className="hb-detail__head"><Link className="hb-back" to="/goals"><Icon name="chevron" size={16}/>Goals</Link>
      <h1>{goal.title}</h1><p className="hb-head__summary"><GoalHabitLabel habit={habit}/> · {horizonNames[goal.horizon]}</p></header>
    <article className="sg-card goal-progress-card" style={habit && habitStyle(habit)} aria-label="Goal progress">
      <div className="sg-card__head"><div className="hb-goal__feeders">
        <Pill tone={active ? 'accent' : done ? 'good' : undefined}>{placementNames[goal.placement]}</Pill>
        <span className="hb-hint">{tierNames[goal.tier]} · {goal.rewardXp.toLocaleString()} XP</span></div>
        <Button size="sm" variant="quiet" onClick={() => onEdit({goal})}>Edit goal</Button></div>
      {goal.note && <section className="hb-sheet__section"><h2 className="hb-sheet__label">Completion check</h2><p className="sg-card__note">{goal.note}</p></section>}
      {goal.countTarget != null && <section className="hb-sheet__section" aria-label="Count">
        <div className="sg-card__line"><span>{countLabel(goal)}</span>{!unfinished && <span className="sg-good">Target reached</span>}</div>
        <Progress value={goal.countValue} max={goal.countTarget} label="Goal progress"/>
        {!done && <div className="hb-sheet__row"><Button size="sm" aria-label="Add one" disabled={!unfinished || action.isPending}
          onClick={() => action.mutate(() => skillGoalsApi.setCount(goal.id,goal.countValue+1,goal.countValue))}>+1</Button>
          <Button size="sm" variant="quiet" aria-label="Subtract one" disabled={!goal.countValue || action.isPending}
            onClick={() => action.mutate(() => skillGoalsApi.setCount(goal.id,goal.countValue-1,goal.countValue))}>−1</Button></div>}
      </section>}
      <div className="sg-card__line goal-practice-row"><span>Recorded practice · <b>{(goal.investedMinutes ?? 0).toLocaleString()} min</b></span>
        {active && habit && <Link className="ui-btn ui-btn--quiet ui-btn--sm" to={'/focus/' + goal.habitId} aria-label={'Open Focus for ' + habit.name}><Icon name="play" size={16}/>Open Focus</Link>}</div>
      <div className="hb-sheet__row hb-sheet__row--wrap">
        <Button size="sm" variant={done || unfinished ? 'ghost' : 'primary'} icon={done ? undefined : 'check'}
          disabled={action.isPending || (!done && unfinished)} onClick={complete}>{done ? 'Reopen goal' : 'Mark complete'}</Button>
        {!done && <>
          {!active && <Button size="sm" variant="quiet" disabled={action.isPending} aria-describedby={notice ? 'goal-focus-notice' : undefined}
            onClick={() => changePlacement('focus')}>Focus on this{habit ? ' for ' + habit.name : ''}</Button>}
          {goal.placement !== 'next' && <Button size="sm" variant="quiet" disabled={action.isPending} onClick={() => changePlacement('next')}>Move to Up next</Button>}
          {goal.placement !== 'backlog' && <Button size="sm" variant="quiet" disabled={action.isPending} onClick={() => changePlacement('backlog')}>Move to Backlog</Button>}
        </>}
      </div>
      {notice && <p className="hb-hint" id="goal-focus-notice">If you focus on this goal, {notice}</p>}
      {action.error && <p role="alert" className="hb-error">{action.error.message}</p>}
    </article>
    {path.length > 0 && <section aria-labelledby="goal-path-label"><SectionHead id="goal-path-label" title="Goal path"/>
      <Card flush>{path.map(g => <ListRow key={g.id} title={g.title} meta={horizonNames[g.horizon]} to={goalUrl(g.id)}/>)}
        <ListRow title={goal.title} meta={horizonNames[goal.horizon]} trailing={<small className="hb-hint">This goal</small>}/></Card></section>}
    <section aria-labelledby="goal-milestones-label"><SectionHead title="Milestones" id="goal-milestones-label" aside={
      <Button size="sm" variant="quiet" icon="plus" onClick={() => onEdit({parent:goal})}>Add milestone</Button>}/>
      {children.length ? <Card flush>{children.map(g => <ListRow key={g.id} title={g.title} meta={horizonNames[g.horizon] + ' · ' + placementNames[g.placement]} to={goalUrl(g.id)}/>)}</Card> :
        <p className="hb-hint">No milestones yet.</p>}</section>
    <GoalSteps goal={goal}/>
    {goal.challengeId != null && <section aria-labelledby="goal-challenge-label"><SectionHead title="Linked challenge" id="goal-challenge-label"/>
      <Card flush><ListRow title={linked?.name ?? 'View challenge'} icon="chains" to={'/challenges#challenge-' + goal.challengeId}
        meta={linked ? (linked.mode === 'Quantity' ? `${linked.total} / ${linked.target}${linked.unit ? ' ' + linked.unit : ''}` : `${linked.currentStreak} / ${linked.target} days${linked.isComplete ? ' · Finished' : ''}`) : undefined}/></Card></section>}
    {habit && <section aria-labelledby="goal-habit-label"><SectionHead title="Linked habit" id="goal-habit-label"/>
      <Card flush><ListRow title={habit.name} icon="habits" to={'/habits/' + habit.id}
        meta={level && 'Level ' + level.level + ' · ' + level.xp.toLocaleString() + ' XP'}/></Card></section>}
    <div><Button size="sm" variant="quiet" className="hb-danger" onClick={() => setConfirmDelete(true)}>Delete goal</Button></div>
    {confirmDelete && <Sheet open title="Delete goal?" onClose={() => setConfirmDelete(false)} labelledBy="delete-goal-label">
      <p>Delete “{goal.title}” and its checklist?{children.length > 0 && ' Its milestones will remain in your goal library.'}</p>
      {remove.error && <p role="alert" className="hb-error">{remove.error.message}</p>}
      <div className="hb-sheet__row"><Button variant="primary" disabled={remove.isPending} onClick={() => remove.mutate()}>Delete goal</Button>
        <Button variant="quiet" onClick={() => setConfirmDelete(false)}>Cancel</Button></div></Sheet>}
  </div>
}
