import { useState } from 'react'
import { MAX_STEPS, MAX_TITLE, skillGoalsApi, stepCount, type SkillGoal } from '../../skillGoals'
import { Button, Card, SectionHead } from '../../ui'
import { useGoalAction } from './useGoalAction'

export default function GoalSteps({goal}: {goal: SkillGoal}) {
  const action = useGoalAction()
  const [managing,setManaging] = useState(false)
  const [draft,setDraft] = useState('')
  const [editing,setEditing] = useState<number|null>(null)
  const [name,setName] = useState('')
  const {done,total} = stepCount(goal)
  if (goal.doneOn && !total) return null
  return <section aria-labelledby="goal-steps-heading"><SectionHead title="Checklist" id="goal-steps-heading" aside={!goal.doneOn &&
    <Button size="sm" variant="quiet" onClick={() => {setManaging(!managing);setEditing(null)}}>{managing ? 'Done editing' : total ? 'Edit steps' : 'Add steps'}</Button>}/>
    {(total > 0 || managing) && <Card>
      {total > 0 && <><p className="hb-hint">{done} of {total} steps</p><ul className="sg-steps">
        {goal.steps.map(s => <li key={s.id}>{managing && editing === s.id ? <form className="hb-sheet__row hb-sheet__row--wrap" onSubmit={e => {
          e.preventDefault()
          if (name.trim()) action.mutate(() => skillGoalsApi.editStep(goal.id, s.id, {title:name.trim()}), {onSuccess:() => setEditing(null)})
        }}><label className="ui-sr-only" htmlFor="goal-rename-step">Step name</label>
          <input className="hb-input" id="goal-rename-step" value={name} onChange={e => setName(e.target.value)} autoFocus required maxLength={MAX_TITLE}/>
          <Button size="sm" type="submit" disabled={!name.trim() || action.isPending}>Save</Button>
          <Button size="sm" variant="quiet" onClick={() => setEditing(null)}>Cancel</Button></form> : <>
          <label className={'sg-step' + (s.doneOn ? ' is-done' : '')}><input type="checkbox" checked={!!s.doneOn} disabled={!!goal.doneOn || action.isPending}
            onChange={e => {const checked = e.target.checked; action.mutate(() => skillGoalsApi.editStep(goal.id, s.id, {done:checked}))}}/><span>{s.title}</span></label>
          {managing && <><Button size="sm" variant="quiet" aria-label={'Rename ' + s.title} onClick={() => {setEditing(s.id);setName(s.title)}}>Rename</Button>
            <Button icon="close" size="sm" variant="quiet" className="hb-danger" aria-label={'Remove ' + s.title} disabled={action.isPending}
              onClick={() => action.mutate(() => skillGoalsApi.removeStep(goal.id,s.id))}/></>}
        </>}</li>)}</ul></>}
      {managing && total < MAX_STEPS && <form className="hb-sheet__row hb-sheet__row--wrap" onSubmit={e => {
        e.preventDefault()
        if (draft.trim()) action.mutate(() => skillGoalsApi.addStep(goal.id,draft.trim()), {onSuccess:() => setDraft('')})
      }}>
        <label className="ui-sr-only" htmlFor="goal-add-step">Step name</label>
        <input id="goal-add-step" value={draft} className="hb-input" maxLength={MAX_TITLE} placeholder="New step" onChange={e => setDraft(e.target.value)} required/>
        <Button size="sm" type="submit" disabled={!draft.trim() || action.isPending}>Add step</Button>
      </form>}
      {action.error && <p className="hb-error" role="alert">{action.error.message}</p>}
    </Card>}
  </section>
}
