import { useEffect, useRef, useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router-dom'
import { api, type Habit } from '../../api'
import { newRequestId } from '../../offline/habitSync'
import type { SkillGoal } from '../../skillGoals'
import { useTimer } from '../../timer/useTimer'
import { Button } from '../../ui'
import { GoalCard, GoalReached, type Reached } from '../habits/SkillGoals'
import { SKILL_GOALS_KEY } from '../habits/useSkillGoals'

type Props = {
  habit: Habit; goal?: SkillGoal
  snapshotTitle?: string | null; running: boolean; loaded: boolean; loadError: unknown; retry: () => void
}

export function ManualPractice({ habit, active, goalId, onGeneral, ready, saving, setSaving, focusEntry }: {
  habit: Habit; active?: SkillGoal; goalId: number | null; onGeneral: (yes: boolean) => void
  ready: boolean; saving: boolean; setSaving: (saving: boolean) => void; focusEntry: boolean
}) {
  const [minutes, setMinutes] = useState('')
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const pending = useRef(false)
  const receipt = useRef<{ key: string; id: string } | null>(null)
  const input = useRef<HTMLInputElement>(null)
  const qc = useQueryClient()
  const { notifyChange } = useTimer()
  const value = Number(minutes)
  const valid = Number.isInteger(value) && value >= 1 && value <= 1440
  useEffect(() => {
    if (!focusEntry) return
    const frame = requestAnimationFrame(() => input.current?.focus({ preventScroll: true }))
    return () => cancelAnimationFrame(frame)
  }, [focusEntry])

  async function log(amount: number) {
    if (pending.current || !ready || !Number.isInteger(amount) || amount < 1 || amount > 1440) return
    const key = [habit.id, goalId, amount].join('/')
    if (receipt.current?.key !== key) receipt.current = { key, id: newRequestId() }
    pending.current = true
    setSaving(true); setError(''); setNotice('')
    try {
      await api.logFocusPractice(habit.id, amount, goalId, receipt.current.id)
      receipt.current = null
      setMinutes(''); setNotice(amount + ' min logged for ' + (goalId && active ? active.title : habit.name) + '.')
      notifyChange()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason))
      void qc.invalidateQueries({ queryKey: SKILL_GOALS_KEY })
    } finally { pending.current = false; setSaving(false) }
  }

  return <section id="log-time" className="fx__manual" aria-labelledby="fx-log-heading">
    <h2 id="fx-log-heading">Log time</h2>
    {active && <label className="fx__target">
      <span>Practice toward</span>
      <select value={goalId ?? ''} disabled={saving} onChange={e => onGeneral(!e.target.value)}>
        <option value={active.id}>{active.title}</option><option value="">General practice</option>
      </select>
    </label>}
    <div className="fx__presets" role="group" aria-label="Log a completed session">
      {[15, 30, 45, 60].map(amount =>
        <Button key={amount} size="sm" disabled={saving || !ready} aria-label={`Log ${amount} minutes of ${habit.name}`} onClick={() => void log(amount)}>+{amount} min</Button>)}
    </div>
    <form className="fx__custom fx__entry" onSubmit={e => { e.preventDefault(); void log(value) }}>
      <label htmlFor="fx-log-minutes">Minutes</label>
      <input ref={input} id="fx-log-minutes" type="number" inputMode="numeric" min={1} max={1440} required placeholder="e.g. 20" value={minutes} disabled={saving} onChange={e => setMinutes(e.target.value)} />
      <Button type="submit" size="sm" variant="primary" disabled={saving || !ready || !valid}>Log minutes</Button>
    </form>
    {error && <p className="fx__error" role="alert">{error}</p>}
    {notice && <p className="fx__receipt" role="status">{notice}</p>}
  </section>
}

export function FocusPractice({ habit, goal, snapshotTitle, running, loaded, loadError, retry }: Props) {
  const [open, setOpen] = useState(false)
  const [reached, setReached] = useState<Reached | null>(null)
  const history = useQuery({ queryKey: ['focus-practice', habit.id], queryFn: () => api.focusSessions(habit.id), enabled: open })
  const title = running ? snapshotTitle || goal?.title : goal?.title
  const working = goal && title && title !== goal.title ? { ...goal, title } : goal

  return <section className="fx__aims" aria-label="Goal and practice">
    <div className="fx__practice-head">
      <span className="fx__aims-label">{title ? 'Working toward' : 'General practice'}</span>
      <details onToggle={e => setOpen(e.currentTarget.open)}>
        <summary className="fx__link">Recent sessions</summary>
        <div className="fx__practice-body">
          {running && <p className="fx__muted">This session · {title || 'General practice'}</p>}
          {history.isLoading && <p className="fx__muted">Loading sessions…</p>}
          {history.isError && <p className="fx__error" role="alert">Couldn’t load practice history. <Button size="sm" onClick={() => void history.refetch()}>Retry</Button></p>}
          {history.data?.length === 0 && <p className="fx__muted">No practice sessions yet.</p>}
          {!!history.data?.length && <ul className="fx__practice-history" aria-label="Recent practice sessions">{history.data.map(s =>
            <li key={s.id}><div>
              {s.skillGoalId ? <Link className="fx__link" to={'/goals/' + s.skillGoalId}>{s.goalTitle}</Link> : <span>{s.goalTitle || 'General practice'}</span>}
              <small>{new Date(s.endedAt).toLocaleString(undefined, { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' })} · {s.startedAt ? 'Timer' : 'Manual'}</small>
            </div><span>{s.minutes ? s.minutes + ' min' : 'Under 1 min'}</span></li>)}</ul>}
        </div>
      </details>
    </div>
    {loadError != null && <p className="fx__error" role="alert">Couldn’t refresh goals. <Button size="sm" variant="quiet" onClick={retry}>Retry</Button></p>}
    {working ? <GoalCard key={working.id} compact habit={habit} goal={working} onReached={setReached} />
      : title ? <p className="fx__muted">{title}</p> : loaded && !loadError && !running && <Link className="fx__link" to="/goals">View goals</Link>}
    {reached && <GoalReached reached={reached} onDone={() => setReached(null)} />}
  </section>
}
