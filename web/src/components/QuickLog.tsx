import { useEffect, useMemo, useRef, useState, useSyncExternalStore, type FormEvent } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router-dom'
import { api, type Habit, type TodayBundle } from '../api'
import { dateKey } from '../dailyPlanning'
import { habitStyle } from '../habitColor'
import { addMinutes, pendingWrites, QUEUED, setDone, subscribe } from '../offline/habitSync'
import { describe, parseQuickLog, resolveChoice, type Intent } from '../quickLog'
import { confirmLabel, dayLimit, groupTaps, increments, quickMinutes, saveDraft, type Tap } from '../quickLogDraft'
import { useTimer } from '../timer/useTimer'
import { useSkillGoals } from '../pages/habits/useSkillGoals'
import { applyHabitRow } from '../todayData'
import { Button, Icon, Sheet } from '../ui'
import { useToast } from '../ui/hooks'
import './QuickLog.css'
import { Ico } from '../contrast/icons'
import { habitIcon } from '../contrast/present'

const OFFLINE = 'saved on this device · syncs when you are back online'
const HABITS_KEY = 'pd:quick-log-habits'
function cachedHabits(day: string): Habit[] {
  try {
    const saved = JSON.parse(localStorage.getItem(HABITS_KEY) || 'null')
    return saved?.day === day ? saved.habits : []
  } catch { return [] }
}
function saveHabits(day: string, habits: Habit[]) {
  try { localStorage.setItem(HABITS_KEY, JSON.stringify({ day, habits })) } catch { /* optional */ }
}

export function QuickLogSheet({ open, onClose, inline }: { open: boolean; onClose: () => void; inline?: boolean }) {
  // Closing (including Escape and the backdrop) discards the in-memory draft.
  return open ? <QuickLog onClose={onClose} inline={inline} /> : null
}

function QuickLog({ onClose, inline }: { onClose: () => void; inline?: boolean }) {
  const toast = useToast()
  const { timers, start, notifyChange } = useTimer()
  const skillGoals = useSkillGoals().all
  const qc = useQueryClient()
  const [day] = useState(() => dateKey())
  const [habits, setHabits] = useState<Habit[]>(() => qc.getQueryData<TodayBundle>(['today-bundle', day])?.habits ?? cachedHabits(day))
  const [loading, setLoading] = useState(true)
  const [loadFailed, setLoadFailed] = useState(false)
  const [mode, setMode] = useState<'presets' | 'custom' | 'todo'>('presets')
  const [taps, setTaps] = useState<Tap[]>([])
  const changes = groupTaps(taps)
  const editing = changes.size > 0
  const queue = useSyncExternalStore(subscribe, pendingWrites)
  const started = useRef(false)
  const saving = useRef(false)
  const [text, setText] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const input = useRef<HTMLInputElement>(null)

  // Don't reorder the controls under a finger if the fresh list arrives mid-tap.
  useEffect(() => {
    let live = true
    api.habits().then(rows => {
      if (!live || started.current) return
      setHabits(rows)
      saveHabits(day, rows)
    }, () => {
      if (live) setLoadFailed(true)
    }).finally(() => { if (live) setLoading(false) })
    return () => { live = false }
  }, [day])

  useEffect(() => { if (mode !== 'presets') input.current?.focus() }, [mode])

  const intent = useMemo(() => mode === 'todo' && text.trim()
    ? { kind: 'todo' as const, title: text.trim() }
    : parseQuickLog(text, habits), [mode, text, habits])
  const close = () => { if (!saving.current) onClose() }
  const switchMode = (next: typeof mode, initial = '') => { setText(initial); setError(null); setMode(next) }
  const quickHabits = habits.filter(h => h.showInQuickActions)
  const running = (id: number) => timers.some(t => t.habitId === id)
  const addTap = (tap: Tap) => {
    started.current = true
    setError(null)
    setTaps(previous => {
      const next = [...previous, tap]
      return groupTaps(next).size ? next : []
    })
  }

  async function confirm() {
    if (saving.current || !editing) return
    if (day !== dateKey()) { setError('The day has changed. Reopen Quick log to log for today.'); return }
    saving.current = true
    setBusy(true); setError(null)
    try {
      const { saved, failed, remaining } = await saveDraft(taps, change => {
        const habit = habits.find(h => h.id === change.id)!
        return 'minutes' in change ? addMinutes(habit, day, change.minutes) : setDone(habit, day, change.done)
      })
      const queued = [...saved.values()].includes(QUEUED)
      if (saved.size) {
        const updated = habits.map(h => {
          const result = saved.get(h.id)
          return result && result !== QUEUED && result.habit ? result.habit : h
        })
        setHabits(updated)
        saveHabits(day, updated)
        qc.setQueryData<TodayBundle>(['today-bundle', day], bundle => {
          if (!bundle) return bundle
          for (const result of saved.values()) {
            if (result !== QUEUED && result.habit) bundle = applyHabitRow(bundle, result.habit, day)
          }
          return bundle
        })
        notifyChange()
      }
      if (failed.size) {
        setTaps(remaining)
        const [id, message] = failed.entries().next().value!
        const first = habits.find(h => h.id === id)!
        const prefix = saved.size ? `${saved.size} saved${queued ? ' on this device' : ''}. ` : ''
        setError(`${prefix}Couldn't save ${first.name}. ${message} Only unsaved changes remain.`)
        return
      }
      const first = changes.values().next().value!
      const name = habits.find(h => h.id === first.id)!.name
      const summary = saved.size > 1 ? `${saved.size} habits updated`
        : 'minutes' in first ? `${name} · +${first.minutes} min` : `${name} ${first.done ? 'done' : 'reopened'}`
      toast.show({ message: queued ? `${summary} · ${OFFLINE}` : summary })
      onClose()
    } finally { saving.current = false; setBusy(false) }
  }

  async function run(action: Intent<Habit>) {
    if (saving.current) return
    saving.current = true
    setBusy(true); setError(null)
    try {
      const day = dateKey()
      switch (action.kind) {
        case 'minutes': {
          const r = await addMinutes(action.habit, day, action.minutes)
          toast.show({ message: r === QUEUED ? `${action.habit.name} · ${action.minutes} min: ${OFFLINE}` : `${action.habit.name} · ${action.minutes} min logged` })
          break
        }
        case 'done': {
          const r = await setDone(action.habit, day, true)
          toast.show({ message: r === QUEUED ? `${action.habit.name}: ${OFFLINE}` : `${action.habit.name} done` })
          break
        }
        case 'timer': {
          const focused = skillGoals.find(g => g.habitId === action.habit.id && g.placement === 'focus' && !g.doneOn)
          await start(action.habit.id, action.habit.name, focused?.id)
          toast.show({ message: `${action.habit.name} timer started` })
          break
        }
        case 'todo':
          await api.createDailyTodo(action.title)
          toast.show({ message: 'Added to today' })
          break
        case 'choose':
          return
      }
      notifyChange() // Today and Habits refresh on this
      // Plan, Today and goal views read these through React Query.
      void qc.invalidateQueries({ queryKey: ['daily'] })
      void qc.invalidateQueries({ queryKey: ['today-bundle'] })
      void qc.invalidateQueries({ queryKey: ['goals'] })
      void qc.invalidateQueries({ queryKey: ['stats'] })
      onClose()
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
    } finally { saving.current = false; setBusy(false) }
  }

  const submit = (e: FormEvent) => { e.preventDefault(); if (intent && intent.kind !== 'choose') void run(intent) }
  const asTodo = intent && intent.kind !== 'todo' && text.trim() ? { kind: 'todo' as const, title: text.trim() } : null
  const timerShortcuts = quickHabits.filter(h => h.tracksTime && !running(h.id))
  const timedConflict = [...changes.values()].some(change => 'minutes' in change && running(change.id))

  if (inline && mode === 'presets') return <div data-page="quick" className="pageWidth">
    <div className="heading"><h1>Quick log</h1></div>
    <div className="stack sep">
      {!editing && <div className="pair">
        <button className="outline" disabled={busy} onClick={() => switchMode('custom')}><Ico name="pen" size={14} />Custom entry</button>
        <button className="primary" disabled={busy} onClick={() => switchMode('todo')}><Ico name="plus" />To-do</button>
      </div>}
      {editing && <div className="wrap">
        <button className="primary grow" disabled={busy || timedConflict} onClick={() => void confirm()}>{busy ? 'Saving…' : confirmLabel(changes)}</button>
        <button className="link" disabled={busy} onClick={() => { setError(null); setTaps(taps.slice(0, -1)) }}>Undo</button>
        <button className="quiet" disabled={busy} onClick={() => { setError(null); setTaps([]) }}>Clear</button>
      </div>}
      {(error || timedConflict) && <p role="alert">{timedConflict ? 'A selected habit has a running timer. Undo its entry or clear the draft.' : error}</p>}
      {!quickHabits.length && <p className="meta">{loading ? 'Loading habits…' : loadFailed ? 'Habits unavailable.' : 'Choose quick actions in Habits.'}</p>}
      <div>{quickHabits.map(h => {
        const change = changes.get(h.id)
        const extra = change && 'minutes' in change ? change.minutes : 0
        const queued = queue.findLast(w => w.habitId === h.id && w.date === day)
        const done = change && 'done' in change ? change.done : queued?.kind === 'done' ? queued.done : h.doneToday
        const active = running(h.id)
        return <div key={h.id} className="rule quickHabit">
          <div className="space"><Link className="left" to={'/habits/' + h.id}><Ico name={habitIcon(h.name,h.tracksTime)} />{h.name}</Link>
            {queued && <small>Sync pending</small>}
            {extra > 0 && <span className="accent">+{extra} min</span>}
            {h.tracksTime ? (active ? <Link className="link" to={'/focus/' + h.id}>In focus</Link> :
              <button className="link" disabled={busy || editing} onClick={() => void run({ kind: 'timer', habit: h })}><Ico name="play" size={12}/>Timer</button>)
            : <button className="tick" role="checkbox" aria-label={h.name} aria-checked={done} disabled={busy}
                onClick={() => addTap({id:h.id, done: !done})}><span>{done && <Ico name="check" size={15}/>}</span></button>}
          </div>
          {h.tracksTime && <div className="wrap tight">
            {quickMinutes.map(minutes => <button key={minutes} className="subtle"
              disabled={busy || active || h.minutesToday + extra + minutes > dayLimit}
              onClick={() => addTap({ id:h.id, minutes })}>{'+' + minutes}</button>)}
            <button disabled={busy || active || editing} onClick={() => switchMode('custom', h.name + ' ')} className="link">Other</button>
          </div>}
        </div>
      })}</div>
    </div>
  </div>

  if (mode === 'presets') return <Sheet open onClose={close} busy={busy} className="ql-sheet" labelledBy="quick-log-title"
    title="Quick log" headerAction={editing && <Button variant="quiet" className="ql-clear" disabled={busy}
      onClick={() => { setError(null); setTaps([]) }}>Clear</Button>}>
    <div className="ql-rows">
      {quickHabits.some(h => h.tracksTime) && <div className="ql-note">Tap to add minutes</div>}
      {!quickHabits.length && <p className="ql-hint">{loading ? 'Loading habits…' : loadFailed ? "Couldn't load your habits. You can still add a to-do." : 'Add habits to quick actions from Habits, or use Custom entry.'}</p>}
      {quickHabits.map(h => {
        const change = changes.get(h.id)
        const extra = change && 'minutes' in change ? change.minutes : 0
        const active = running(h.id)
        const queued = queue.findLast(w => w.habitId === h.id && w.date === day)
        const done = change && 'done' in change ? change.done : queued?.kind === 'done' ? queued.done : h.doneToday
        const status = extra ? h.minutesToday && !queued ? `${h.minutesToday} → ${h.minutesToday + extra} min` : `+${extra} min`
          : change ? done ? 'To log' : 'Reopen'
          : active ? 'In focus' : queued ? 'Sync pending' : h.minutesToday ? `${h.minutesToday} min` : h.tracksTime && done ? 'Done' : ''
        return <div key={h.id} className={`ql-row${change ? ' ql-row--pending' : ''}`} style={habitStyle(h)}>
          <button type="button" className="ql-name" disabled={editing || active || busy}
            aria-label={`Custom entry for ${h.name}${status ? ' · ' + status : ''}`} onClick={() => switchMode('custom', h.name + ' ')}>
            <span>{h.name}{status && <small>{status}</small>}</span>
          </button>
          {active && !change ? editing ? <span className="ql-hint">Timer running</span>
            : <Link className="ui-btn ui-btn--ghost" to={`/focus/${h.id}`} onClick={close}><Icon name="play" />Timer</Link>
            : h.tracksTime ? increments.map(minutes =>
              <button type="button" className="ql-step" key={minutes} aria-label={`Add ${minutes} minutes of ${h.name}`}
                disabled={busy || active || h.minutesToday + extra + minutes > dayLimit}
                onClick={() => addTap({ id: h.id, minutes })}>+{minutes}</button>)
            : <button type="button" className="ql-step ql-done" aria-pressed={done} aria-label={`${h.name} done`}
              disabled={busy} onClick={() => addTap({ id: h.id, done: !done })}>
              {done && <Icon name="check" size={16} />}Done
            </button>}
        </div>
      })}
    </div>
    <div className="ql-footer">
      {(error || timedConflict) && <p className="ql-error" role="alert">{timedConflict ? 'A timer started for a selected habit. Undo that entry or clear the draft first.' : error}</p>}
      <div className="ql-actions">
        {editing ? <>
          <Button icon="undo" aria-label="Undo last tap" disabled={busy} onClick={() => { setError(null); setTaps(taps.slice(0, -1)) }}>Undo</Button>
          <Button icon="check" variant="primary" disabled={busy || timedConflict} onClick={() => void confirm()}>
            <span aria-live="polite">{busy ? 'Saving…' : confirmLabel(changes)}</span>
          </Button>
        </> : <>
          <Button icon="edit" onClick={() => switchMode('custom')}>Custom entry</Button>
          <Button icon="plus" onClick={() => switchMode('todo')}>To-do</Button>
        </>}
      </div>
    </div>
  </Sheet>

  return <Sheet open onClose={close} busy={busy} title={mode === 'todo' ? 'Add to today' : 'Custom entry'} labelledBy="quick-log-title">
    <form className="ql" onSubmit={submit}>
      <div className="ql-box">
        <Icon name="plus" size={18} />
        <label className="ui-sr-only" htmlFor="ql-input">{mode === 'todo' ? 'To-do' : 'Log a habit or add a to-do'}</label>
        <input id="ql-input" ref={input} value={text} disabled={busy} onChange={e => setText(e.target.value)} placeholder={mode === 'todo' ? 'What needs doing?' : 'guitar 30 · reading · buy strings'} autoComplete="off" autoCapitalize="off" enterKeyHint="done" />
      </div>
      {mode === 'custom' && (!intent || intent.kind === 'choose') && <p className="ql-hint">{intent ? describe(intent) : 'Type a habit and minutes (guitar 30), a habit to tick (reading), or a to-do.'}</p>}
      {error && <p className="ql-error" role="alert">{error}</p>}
      {intent?.kind === 'choose' && <div className="ql-choices">
        {intent.habits.map(h => <Button key={h.id} size="sm" disabled={busy} onClick={() => void run(resolveChoice(intent, h))}>{h.name}</Button>)}
      </div>}
      {intent && intent.kind !== 'choose' && <Button type="submit" variant="primary" block disabled={busy}>{busy ? 'Saving…' : mode === 'todo' ? 'Add to today' : describe(intent)}</Button>}
      {asTodo && <Button variant="quiet" block disabled={busy} onClick={() => void run(asTodo)}>Add as a to-do instead</Button>}
    </form>
    {mode === 'custom' && timerShortcuts.length > 0 && <section className="ql-timers" aria-labelledby="ql-timers-title">
      <h3 id="ql-timers-title" className="ql-label">Start a timer</h3>
      <div className="ql-choices">
        {timerShortcuts.map(h => <Button key={h.id} size="sm" icon="play" disabled={busy} onClick={() => void run({ kind: 'timer', habit: h })}>{h.name}</Button>)}
      </div>
    </section>}
    <Button variant="quiet" disabled={busy} onClick={() => switchMode('presets')}>Back to Quick log</Button>
  </Sheet>
}
