import { useCallback, useEffect, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { useQueryClient } from '@tanstack/react-query'
import type { Habit } from '../../api'
import { Celebration } from '../../components/Celebration'
import { skillGoalsApi, stepCount, type SkillGoal } from '../../skillGoals'
import { Button, Progress } from '../../ui'
import { haptic } from '../../ui/feedback'
import { SKILL_GOALS_KEY, useSkillGoals, useStoreGoal } from './useSkillGoals'
import './skillGoals.css'

export type Reached = { title: string; habit: string; rewardXp: number }

/** Quick progress controls inside an ongoing Focus session. */
export function GoalCard({ goal: g, habit, compact, onReached }: {
  goal: SkillGoal; habit: Habit; compact?: boolean; onReached: (r: Reached) => void
}) {
  const store = useStoreGoal()
  const queryClient = useQueryClient()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const { done, total } = stepCount(g)
  const countLeft = g.countTarget != null && g.countValue < g.countTarget

  async function act(write: () => Promise<SkillGoal>, reached = false) {
    if (busy) return
    setBusy(true); setError('')
    try {
      const row = await write()
      store(row)
      if (reached && row.doneOn) onReached({ title: row.title, habit: habit.name, rewardXp: row.rewardXp })
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
      await queryClient.invalidateQueries({ queryKey: SKILL_GOALS_KEY })
    }
    finally { setBusy(false) }
  }

  return <article className={'sg-card' + (compact ? ' sg-card--compact' : '')}>
    <div className="sg-card__head"><div>
      <h4 className="sg-card__title"><Link to={`/goals/${g.id}`}>{g.title}</Link></h4>
      <small className="hb-hint">{g.rewardXp.toLocaleString()} XP</small>
    </div></div>
    {!compact && g.note && <p className="sg-card__note">{g.note}</p>}
    {g.countTarget != null && <>
      <div className="sg-card__line"><span>{g.countValue} of {g.countTarget} {g.countUnit}</span>
        {!g.doneOn && countLeft && <Button size="sm" variant="quiet" disabled={busy}
          onClick={() => void act(() => skillGoalsApi.setCount(g.id, g.countValue + 1, g.countValue))}>+1</Button>}</div>
      <Progress value={g.countValue} max={g.countTarget} label={g.title + ' progress'} />
    </>}
    {total > 0 && <>
      <div className="sg-card__line"><span>{done} of {total} steps</span></div>
      <ul className="sg-steps">{g.steps.map(s => <li key={s.id}>
        <label className={`sg-step${s.doneOn ? ' is-done' : ''}`}>
          <input type="checkbox" checked={!!s.doneOn} disabled={busy || !!g.doneOn} onChange={event => {
            const checked = event.target.checked
            if (checked) haptic()
            void act(() => skillGoalsApi.editStep(g.id, s.id, { done: checked }))
          }} /><span>{s.title}</span>
        </label>
      </li>)}</ul>
    </>}
    {!g.doneOn && !countLeft && <Button size="sm" variant={total > 0 && done === total ? 'primary' : 'ghost'} icon="check"
      disabled={busy} onClick={() => { haptic(); void act(() => skillGoalsApi.setDone(g.id, true), true) }}>Reached it</Button>}
    {g.challengeId != null && <Link className="fx__link" to={`/challenges#challenge-${g.challengeId}`}>Linked challenge</Link>}
    {error && <p role="alert" className="hb-error">{error}</p>}
  </article>
}

export function GoalReached({ reached, onDone }: { reached: Reached; onDone: () => void }) {
  const latest = useRef(onDone)
  useEffect(() => { latest.current = onDone })
  const done = useCallback(() => latest.current(), [])
  return <Celebration eyebrow="Goal reached" title={reached.title} figure="★" note={`+${reached.rewardXp.toLocaleString()} XP for ${reached.habit}.`} onDone={done} />
}

export function GoalsSection({ habit }: { habit: Habit }) {
  const { all, loaded, error, refetch } = useSkillGoals()
  const goal = all.find(g => g.habitId === habit.id && g.placement === 'focus' && !g.doneOn)
  useEffect(() => {
    if (location.hash === '#working-toward') document.getElementById('working-toward')?.scrollIntoView()
  }, [])
  return <section className="hb-sheet__section" id="working-toward" aria-labelledby="hb-toward">
    <h3 id="hb-toward" className="hb-sheet__label">Working toward</h3>
    {!loaded && <p className="hb-hint" role="status">Loading goals…</p>}
    {error && <p className="hb-error" role="alert">Couldn't load goals. <Button size="sm" variant="quiet" onClick={() => void refetch()}>Retry</Button></p>}
    {goal && <Link className="hb-card__aim" to={`/goals/${goal.id}`}><GoalLine goal={goal}/></Link>}
    {loaded && !error && !goal && <p className="hb-hint">No goal in focus for {habit.name}.</p>}
    <div className="hb-sheet__row hb-sheet__row--wrap">
      {goal && <Link className="ui-btn ui-btn--quiet ui-btn--sm" to={`/focus/${habit.id}`}>Open Focus</Link>}
      <Link className="ui-btn ui-btn--quiet ui-btn--sm" to={`/goals?new=1&habit=${habit.id}`}>New goal</Link>
      <Link className="ui-btn ui-btn--quiet ui-btn--sm" to="/goals">Goals</Link>
    </div>
  </section>
}

export function GoalLine({ goal }: { goal: SkillGoal }) {
  const { done, total } = stepCount(goal)
  return <span className="sg-line"><span aria-hidden="true">→ </span>{goal.title}
    {goal.countTarget != null ? <small> · {goal.countValue}/{goal.countTarget} {goal.countUnit}</small> : total > 0 && <small> · {done}/{total}</small>}
  </span>
}
