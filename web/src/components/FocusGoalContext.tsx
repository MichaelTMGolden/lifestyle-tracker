import { useRef, useState, type FormEvent } from 'react'
import { useMutation, useQueryClient, type UseQueryResult } from '@tanstack/react-query'
import type { ApiError } from '../api'
import { MAX_TITLE } from '../skillGoals'
import { useTimer } from '../timer/useTimer'
import { Button, Icon } from '../ui'
import { applyFocusGoal, focusGoalKey, focusGoalScope, refreshFocusGoals, type FocusGoalCommand, type FocusGoalDetails, type FocusGoalScope } from './focusGoalChat'

type Props = { details: UseQueryResult<FocusGoalDetails>; chatBusy: boolean }
type GoalWrite = { scope: FocusGoalScope; command: FocusGoalCommand; id: string }

export function FocusGoalContext({ details, chatBusy }: Props) {
  const cache = useQueryClient()
  const { timers } = useTimer()
  const [form, setForm] = useState<'add' | 'switch' | null>(null)
  const [title, setTitle] = useState('')
  const [target, setTarget] = useState('')
  const [notice, setNotice] = useState('')
  const [allSteps, setAllSteps] = useState(false)
  const receipt = useRef<GoalWrite | null>(null)
  const formScope = useRef<FocusGoalScope | null>(null)
  const saving = useRef(false)
  const change = useMutation({
    mutationKey: focusGoalKey(details.data?.habitId ?? 0),
    mutationFn: (w: GoalWrite) => applyFocusGoal(w.scope, w.command, w.id), retry: false, networkMode: 'always',
    onSuccess: async (result, w) => {
      receipt.current = null
      setNotice(result.message); setForm(null); setTitle(''); setTarget('')
      if (w.command.kind === 'switch_focus') setAllSteps(false)
      await refreshFocusGoals(cache, w.scope.habitId, result.applied)
    },
    onError: async (reason, w) => {
      const status = (reason as ApiError).status
      if (status === 404 || status === 409) {
        receipt.current = null
        setTarget(''); setForm(null)
        await refreshFocusGoals(cache, w.scope.habitId)
      }
    },
    onSettled: () => { saving.current = false },
  })

  if (details.isError) return <div className="goal-chat-context"><p className="assistant-error" role="alert">{details.error.message}</p>
    <Button size="sm" onClick={() => void details.refetch()}>Check again</Button></div>
  const data = details.data
  if (!data) return <p className="assistant-intro" role="status">Loading this habit’s goals…</p>
  const { focusedGoal: goal, alternatives } = data
  const timer = timers.find(t => t.habitId === data.habitId)
  const next = goal?.steps.find(s => !s.doneOn)
  const steps = (allSteps ? goal?.steps : next ? [next] : []) ?? []
  const locked = change.isPending || chatBusy || details.isFetching

  function apply(command: FocusGoalCommand, captured?: FocusGoalScope | null) {
    if (!data || locked || saving.current) return
    // Keep the original target when retrying after an unknown network outcome.
    if (!receipt.current || JSON.stringify(receipt.current.command) !== JSON.stringify(command))
      receipt.current = { command, scope: captured ?? focusGoalScope(data), id: crypto.randomUUID() }
    saving.current = true; setNotice('')
    change.mutate(receipt.current)
  }
  function submit(e: FormEvent) {
    e.preventDefault()
    if (form === 'add' && title.trim()) apply({ kind: 'backlog_add', title: title.trim() }, formScope.current)
    if (form === 'switch') {
      const selected = alternatives.find(g => g.id === Number(target))
      if (selected) apply({ kind: 'switch_focus', goalId: selected.id, expectedTitle: selected.title }, formScope.current)
    }
  }
  function openForm(kind: 'add' | 'switch') {
    if (data) formScope.current = focusGoalScope(data)
    setForm(kind); setTitle(''); setTarget(''); setNotice(''); change.reset(); receipt.current = null
  }

  return <section className="goal-chat-context" aria-label="Selected habit goals">
    <div><small>{data.habitName} · Current goal</small><h3>{goal?.title ?? 'No goal in focus'}</h3></div>
    {timer && (timer.skillGoalId ?? null) !== (goal?.id ?? null) && <p className="goal-chat-meta">Running session · {timer.goalTitle || 'General practice'}</p>}
    {goal && goal.steps.length > 0 && <div className="goal-chat-steps">
      {steps.map(step => <label key={step.id} className="goal-chat-step">
        <input type="checkbox" checked={!!step.doneOn} disabled={!!step.doneOn || locked}
          aria-label={'Complete step: ' + step.title} onChange={() => apply({ kind: 'step_done', goalId: goal.id, stepId: step.id, expectedTitle: step.title })} />
        <span>{step.title}</span></label>)}
      {(goal.steps.length > 1 || !next) && <button className="goal-chat-disclosure" type="button" aria-expanded={allSteps}
        onClick={() => setAllSteps(show => !show)}>{allSteps ? 'Show less' : 'View all steps'} · {goal.steps.filter(s => s.doneOn).length}/{goal.steps.length}</button>}
    </div>}
    {form ? <form className="goal-chat-form" onSubmit={submit}>
      {form === 'add' ? <label>Backlog goal<input autoFocus maxLength={MAX_TITLE} required value={title} disabled={locked}
        onChange={e => setTitle(e.target.value)} /></label> :
        <label>Switch focus to<select autoFocus required value={target} disabled={locked} onChange={e => setTarget(e.target.value)}>
          <option value="">Choose a goal…</option>
          {alternatives.map(g => <option key={g.id} value={g.id}>{g.title}{alternatives.some(other => other.id !== g.id && other.title === g.title) ? ' · #' + g.id : ''}</option>)}
        </select></label>}
      <div className="goal-chat-actions">
        <Button type="submit" size="sm" variant="primary" disabled={locked || (form === 'add' ? !title.trim() : !target)}>{form === 'add' ? 'Add to backlog' : 'Switch goal'}</Button>
        <Button size="sm" variant="quiet" disabled={locked} onClick={() => setForm(null)}>Cancel</Button>
      </div>
    </form> : <div className="goal-chat-actions">
      <Button size="sm" variant="ghost" disabled={locked} onClick={() => openForm('add')}><Icon name="plus" size={14} />Add backlog goal</Button>
      {alternatives.length > 0 && <Button size="sm" variant="quiet" disabled={locked} onClick={() => openForm('switch')}>{goal ? 'Switch goal' : 'Choose focus goal'}</Button>}
    </div>}
    {notice && <p className="goal-chat-meta" role="status">{notice}</p>}
    {change.isError && <p className="assistant-error" role="alert">{change.error.message}</p>}
  </section>
}
