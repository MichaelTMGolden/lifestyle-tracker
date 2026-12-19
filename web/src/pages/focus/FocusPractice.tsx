import { useRef, useState, type FormEvent } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router-dom'
import { api, type Habit, type PractiseInstrument } from '../../api'
import { newRequestId } from '../../offline/habitSync'
import type { SkillGoal } from '../../skillGoals'
import { useTimer } from '../../timer/useTimer'
import { Button } from '../../ui'
import { GoalCard, GoalReached, type Reached } from '../habits/SkillGoals'
import { SKILL_GOALS_KEY } from '../habits/useSkillGoals'
import { WritingEntry } from '../../ghostie/writing/WritingEntry'

type Props = {
  habit: Habit; active?: SkillGoal; goal?: SkillGoal; goalId: number | null
  snapshotTitle?: string | null; running: boolean; general: boolean
  onGeneral: (yes: boolean) => void; loaded: boolean; loadError: unknown; retry: () => void
}

export function FocusPractice({ habit, active, goal, goalId, snapshotTitle, running, general, onGeneral, loaded, loadError, retry }: Props) {
  const [open, setOpen] = useState(false)
  const [minutes, setMinutes] = useState('')
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [reached, setReached] = useState<Reached | null>(null)
  const pending = useRef(false)
  const receipt = useRef<{ key: string; id: string } | null>(null)
  const qc = useQueryClient()
  const { notifyChange } = useTimer()
  const history = useQuery({ queryKey: ['focus-practice', habit.id], queryFn: () => api.focusSessions(habit.id), enabled: open })
  const title = running ? snapshotTitle || goal?.title : goal?.title
  const working = goal && title && title !== goal.title ? { ...goal, title } : goal

  async function log(e: FormEvent) {
    e.preventDefault()
    const value = Number(minutes)
    if (pending.current || running || !Number.isInteger(value) || value < 1 || value > 1440) return
    const key = [habit.id, goalId, value].join('/')
    if (receipt.current?.key !== key) receipt.current = { key, id: newRequestId() }
    pending.current = true
    setSaving(true); setError(''); setNotice('')
    try {
      await api.logFocusPractice(habit.id, value, goalId, receipt.current.id)
      receipt.current = null
      setMinutes(''); setNotice(value + ' min logged for ' + (title || habit.name) + '.')
      notifyChange()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason))
      void qc.invalidateQueries({ queryKey: SKILL_GOALS_KEY })
    } finally { pending.current = false; setSaving(false) }
  }

  return <section className="fx__aims" aria-label="Goal and practice">
    <div className="fx__practice-head">
      <span className="fx__aims-label">{title ? 'Working toward' : 'General practice'}</span>
      <details onToggle={e => setOpen(e.currentTarget.open)}>
        <summary className="fx__link">Practice log</summary>
        <div className="fx__practice-body">
          {running ? <p className="fx__muted">This session · {title || 'General practice'}</p> : active && <label className="hb-field">
            <span>Practice toward</span>
            <select className="hb-input" value={general ? '' : active.id} disabled={saving} onChange={e => { onGeneral(!e.target.value); setNotice('') }}>
              <option value={active.id}>{active.title}</option><option value="">General practice</option>
            </select>
          </label>}
          {!running && <form className="fx__custom" onSubmit={log}>
            <label htmlFor="fx-log-minutes">Minutes</label>
            <input id="fx-log-minutes" type="number" inputMode="numeric" min={1} max={1440} required value={minutes} onChange={e => setMinutes(e.target.value)} />
            <Button type="submit" size="sm" disabled={saving || !loaded || !!loadError || !minutes}>Log minutes</Button>
          </form>}
          {error && <p className="fx__error" role="alert">{error}</p>}
          {notice && <p className="fx__muted" role="status">{notice}</p>}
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
    <PractiseFocusCue habitId={habit.id} />
    {reached && <GoalReached reached={reached} onDone={() => setReached(null)} />}
  </section>
}

const AREA_LABELS: Record<string, string> = {
  pitch_ear: 'Pitch & ear', breath_efficiency: 'Breath & support', range_register: 'Range', distortion_extreme: 'Grit & extreme vocals',
  technique_speed: 'Technique & speed', fretboard_harmony: 'Fretboard & chords', ear_fluency: 'Ear', rhythm_groove: 'Rhythm & timing',
  observation_ideas: 'Observation & ideas', imagery_wordcraft: 'Imagery & wordcraft', hooks_central_line: 'Hooks & central line',
  rhythm_prosody: 'Rhythm & prosody', structure_arc: 'Structure & arc', revision_finishing: 'Revision & finishing',
}

function PractiseFocusCue({ habitId }: { habitId: number }) {
  const status = useQuery({ queryKey: ['practise-hub-status'], queryFn: api.practiseHubStatus })
  const isWriting = status.data?.habits?.writing === habitId
  const instrument: PractiseInstrument | null = status.data?.habits?.voice === habitId ? 'voice'
    : status.data?.habits?.guitar === habitId ? 'guitar'
    : isWriting ? 'writing' : null
  const progress = useQuery({
    queryKey: ['practise-progress', instrument],
    queryFn: () => api.practiseProgress(instrument!),
    enabled: instrument != null,
  })
  const p = progress.data
  const quiet = p?.hasData ? p.quietAreas.map(a => AREA_LABELS[a] ?? a.replace(/_/g, ' ')) : []
  const best = p?.hasData ? p.recentBests[0] : undefined
  return <>
    {isWriting && <div style={{ marginTop: 8 }}><WritingEntry /></div>}
    {(quiet.length > 0 || best) && <p className="fx__muted" style={{ marginTop: 8 }}>
      {quiet.length > 0 && <>Quiet lately: <b>{quiet.slice(0, 2).join(', ')}</b>{best ? ' · ' : ''}</>}
      {best && <>Recent PB: <b>{best.name} {best.display}</b></>}
    </p>}
  </>
}
