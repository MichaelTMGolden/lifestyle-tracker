// Create or edit an hour goal: a target fed by one or more habits' logged minutes.
import { useState, type FormEvent } from 'react'
import type { Goal, GoalInput, Habit } from '../../api'
import { Button, Tabs } from '../../ui'
import { hourGoalInput, hourTargetField, hourTargetMinutes } from '../goals/hourGoalInput'

const counts = [{ value: 'since', label: 'From the start date' }, { value: 'all', label: 'All time' }] as const

export function GoalForm({ habits, goal: initial, busy, onSubmit }: {
  habits: Habit[]; goal?: Goal; busy?: boolean; onSubmit: (input: GoalInput) => Promise<void>
}) {
  // A setup goal starts with target, period and start date unset: no defaults are offered.
  const [goal] = useState(initial)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState('')
  const setup = !!goal?.setupPending
  const [name, setName] = useState(goal?.name ?? '')
  const [hours, setHours] = useState(hourTargetField(goal))
  const [targetDate, setTargetDate] = useState(goal?.targetDate ?? '')
  const [startDate, setStartDate] = useState(goal?.startDate ?? '')
  const [feeders, setFeeders] = useState<number[]>(goal ? goal.sources.map(s => s.habitId) : [])
  const [count, setCount] = useState<'since' | 'all' | null>(setup ? null : goal?.countAllTime ? 'all' : 'since')
  const toggle = (id: number) => setFeeders(f => f.includes(id) ? f.filter(x => x !== id) : [...f, id])
  const targetMinutes = hourTargetMinutes(hours)
  const valid = !!name.trim() && feeders.length > 0 && targetMinutes > 0 && (!setup || (!!startDate && count != null))

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (!valid || saving || busy) return
    setSaving(true)
    setError('')
    try {
      await onSubmit(hourGoalInput(goal, {
        name: name.trim(), targetMinutes, sourceHabitIds: feeders,
        targetDate: targetDate || null,
        startDate: setup ? startDate : goal?.startDate ?? null,
        countAllTime: count === 'all',
      }))
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Couldn’t save this goal.')
    } finally { setSaving(false) }
  }

  return <form className="gl-form" onSubmit={submit}>
    <label className="gl-field"><span>Goal</span>
      <input className="gl-input" value={name} onChange={e => setName(e.target.value)} placeholder="e.g. 100h Guitar" required maxLength={120} />
    </label>
    {setup && <p className="hb-hint">Choose a target, the period that counts and a start date. Nothing is filled in for you.</p>}
    <div className="gl-two">
      <label className="gl-field"><span>Target hours</span>
        <input className="gl-input" type="number" inputMode="decimal" min={0} step="any" value={hours} onChange={e => setHours(e.target.value)} />
      </label>
      <label className="gl-field"><span>By (optional)</span>
        <input className="gl-input" type="date" value={targetDate ?? ''} onChange={e => setTargetDate(e.target.value)} />
      </label>
    </div>
    {setup && <label className="gl-field"><span>Start date</span>
      <input className="gl-input" type="date" value={startDate} required onChange={e => setStartDate(e.target.value)} />
    </label>}
    <fieldset className="gl-field gl-fieldset">
      <legend>Counts time from</legend>
      <div className="gl-chips">
        {habits.map(h => <button key={h.id} type="button" className={`gl-chip${feeders.includes(h.id) ? ' gl-chip--on' : ''}`} aria-pressed={feeders.includes(h.id)} onClick={() => toggle(h.id)}>{h.name}</button>)}
      </div>
    </fieldset>
    <div className="gl-field">
      <span>Which time counts</span>
      <Tabs options={counts} value={count as 'since' | 'all'} onChange={setCount} label="Which time counts" />
      <small>{count == null ? 'Choose which time counts.' : count === 'all' ? 'Everything ever logged for these habits.' : 'Only time logged from the goal’s start date.'}</small>
    </div>
    {error && <p className="hb-error" role="alert">{error}</p>}
    <Button type="submit" variant="primary" block disabled={busy || saving || !valid}>{setup ? 'Finish setup' : goal ? 'Save goal' : 'Create goal'}</Button>
  </form>
}
