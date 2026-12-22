import { useState, type FormEvent } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, type Goal, type GoalInput, type Habit } from '../api'
import { dateKey } from '../dailyPlanning'
import { hourGoalInput, hourTargetField, hourTargetMinutes } from '../pages/goals/hourGoalInput'
import { EditorHeading, Rail } from './GoalParts'
import { formatMinutes, formatPercent, habitIcon } from './present'
import { Ico } from './icons'
import { goalDate, useGoalEditorTint } from './goalHelpers'

export default function HourEditor() {
  const params = useParams()
  const editing = params.id != null
  const goals = useQuery({ queryKey: ['goals'], queryFn: api.goals, enabled: editing })
  const habits = useQuery({ queryKey: ['habits'], queryFn: api.habits })
  const goal = goals.data?.find(item => item.id === Number(params.id))
  if ((editing && goals.isPending) || habits.isPending) return <p role="status">Loading editor…</p>
  if (!habits.data || (editing && !goals.data)) return <p role="alert">Couldn’t load the editor.
    <button className="link" onClick={() => { void habits.refetch(); if (editing) void goals.refetch() }}>Retry</button></p>
  if (editing && !goal) return <p>This hour target is no longer available. <Link to="/goals">Goals</Link></p>
  return <HourForm key={params.id ?? 'new'} initial={goal} habits={habits.data} />
}

function HourForm({ initial, habits }: { initial?: Goal; habits: Habit[] }) {
  // A server refresh may change the live goal. Retain the exact version the owner began editing.
  const [goal] = useState(initial)
  const editorTint = useGoalEditorTint()
  const setup = !!goal?.setupPending
  const [name, setName] = useState(goal?.name ?? '')
  const [hours, setHours] = useState(hourTargetField(goal))
  const [due, setDue] = useState(goal?.targetDate ?? '')
  const [start, setStart] = useState(goal?.startDate ?? '')
  const [period, setPeriod] = useState(setup ? '' : goal?.countAllTime ? 'all' : 'since')
  const [selected, setSelected] = useState<number[]>(goal?.sources.map(source => source.habitId) ?? [])
  const [error, setError] = useState('')
  const navigate = useNavigate()
  const qc = useQueryClient()
  const targetMinutes = hourTargetMinutes(hours)
  const allTime = period === 'all'
  const day = dateKey()
  const countedFrom = start || day
  const known = new Set(habits.map(h => h.id))
  const sources = [...habits.map(h => ({ id: h.id, name: h.name, timed: h.tracksTime, archived: false })),
    ...(goal?.sources ?? []).filter(s => !known.has(s.habitId)).map(s => ({ id: s.habitId, name: s.name, timed: true, archived: true }))]
  const ids = sources.map(s => s.id)
  // Fetch all eligible amounts for the period together, including unchecked and
  // archived rows. Checkbox changes can then update the total synchronously.
  const ready = !!period && (!setup || !!start)
  const preview = useQuery({
    queryKey: ['goal-preview', goal?.id ?? null, ids, period, countedFrom, day],
    enabled: ready,
    queryFn: () => api.previewGoal({ goalId: goal?.id, habitIds: ids, countAllTime: allTime,
      startDate: allTime ? null : countedFrom, targetMinutes: goal?.targetMinutes ?? 0 }),
    placeholderData: keepPreviousData, retry: false, staleTime: 0,
  })
  const sourcesById = new Map((ready ? preview.data?.sources : [])?.map(s => [s.habitId, s.minutes]))
  const total = selected.every(id => sourcesById.has(id))
    ? selected.reduce((sum, id) => sum + sourcesById.get(id)!, 0) : null

  const save = useMutation({
    retry: false,
    mutationFn: (input: GoalInput) => goal ? api.updateGoal(goal.id, input) : api.createGoal(input),
    onSuccess: async saved => {
      await qc.invalidateQueries({ queryKey: ['goals'] })
      navigate('/goals/hours/' + saved.id, { replace: true })
    },
  })

  function submit(e: FormEvent) {
    e.preventDefault()
    if (save.isPending) return
    if (!name.trim() || !(targetMinutes > 0) || !selected.length || !ready) {
      setError(!ready ? 'Choose the period and start date.' : 'Enter a name and a positive target, then select at least one habit.')
      return
    }
    setError('')
    save.mutate(hourGoalInput(goal, {
      name: name.trim(), targetMinutes,
      sourceHabitIds: selected, countAllTime: allTime, startDate: start || null,
      targetDate: due || null,
    }))
  }
  return <div data-page="hour-editor">
    <EditorHeading mode="hour" creating={!goal} setup={setup} />
    <form className="stack sep" onSubmit={submit}>
      <div className="editor">
        <div className="stack">
          <label>Goal name<input value={name} required maxLength={120} placeholder="e.g. Frontman" onChange={event => setName(event.target.value)} /></label>
          <div className="pair">
            <label>Target hours<input type="number" inputMode="decimal" min="0" step="any" required value={hours} onChange={event => setHours(event.target.value)} /></label>
            <label>By (optional)<input type="date" value={due} onChange={event => setDue(event.target.value)} /></label>
          </div>
          {setup && <label>Start date<input type="date" required value={start} onChange={e => setStart(e.target.value)} /></label>}
          <label>Which time counts<select required value={period} onChange={e => setPeriod(e.target.value)}>
            {setup && <option value="" disabled>Choose a period</option>}
            <option value="since">From the start date</option><option value="all">All time</option>
          </select></label>
          <div className="previewLine">{!ready ? 'Choose a period and start date to see your progress.' :
            allTime ? 'All logged minutes from the selected habits.' : 'Counting time from ' + goalDate(countedFrom) + '.'}</div>
          <div className="entry stack editTotal">
            <span className="label">Hours counted</span>
            <div aria-live="polite">
              {ready && total != null ? <>
                <div className="space"><span className="numValue">{formatMinutes(total) + ' '}{targetMinutes > 0 && <small>{'/ ' + formatMinutes(targetMinutes)}</small>}</span>
                  {targetMinutes > 0 && <b>{formatPercent(total, targetMinutes) + '%'}</b>}</div>
                <div className="sep"><Rail value={total} max={targetMinutes} label="Hours counted" /></div>
              </> : !ready ? 'Awaiting setup' : !preview.isError && 'Calculating…'}
              {preview.isPlaceholderData && ready && <small>Updating the previous preview…</small>}
              {preview.isError && <p className="warn" role="alert">{preview.data ? 'Showing previous values. ' : ''}Couldn’t load the preview.
                <button type="button" className="link" onClick={() => void preview.refetch()}>Retry</button></p>}
            </div>
          </div>
        </div>
        <div className="entry goal-source-picker" data-zone={editorTint}>
          <fieldset>
            <legend>Counts time from</legend>
            <div className="meta">Select one or more habits.</div>
            {sources.map(source => <label className="sourceCheck" key={source.id}>
              <input type="checkbox" checked={selected.includes(source.id)} onChange={() => {
                setSelected(current => current.includes(source.id) ? current.filter(id => id !== source.id) : [...current, source.id])
                setError('')
              }} />
              <Ico name={habitIcon(source.name, source.timed)} size={16} />{source.name}{source.archived && ' (archived)'}
              <small>{sourcesById.has(source.id) ? formatMinutes(sourcesById.get(source.id)!) : '—'}</small>
            </label>)}
            {!sources.length && <Link to="/habits">Add a habit</Link>}
          </fieldset>
          <div className="warn sep" role="alert">{error || save.error?.message}</div>
        </div>
      </div>
      <div className="editorFooter">
        <button type="submit" className="primary" disabled={save.isPending}>{save.isPending ? 'Saving…' : setup ? 'Finish setup' : goal ? 'Save changes' : 'Create hour target'}</button>
        <button type="button" className="outline" disabled={save.isPending} onClick={() => window.history.state?.idx ? navigate(-1) : navigate(goal ? '/goals/hours/' + goal.id : '/goals', { replace: true })}>Cancel</button>
      </div>
    </form>
  </div>
}
