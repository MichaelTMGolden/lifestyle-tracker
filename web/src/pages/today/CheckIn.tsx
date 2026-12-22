// Evening check-in on Today: tick what's left, rate the day 1–5, write one line,
// and move anything unfinished to tomorrow. Shown from 8 pm (or with ?checkin=1);
// once saved it folds down to a one-line summary.
import { useState, type FormEvent } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { api, type Challenge, type DailyTodo, type Habit, type Todo } from '../../api'
import { chainOf, isAvoid } from '../../challengeChain'
import { dailyPlanning, dateKey, nextDateKey } from '../../dailyPlanning'
import type { PlanningAction } from '../../components/DailyPlanning'
import { Button } from '../../ui'
import { haptic } from '../../ui/feedback'
import { useToast } from '../../ui/hooks'

import { EVENING_HOUR, MOODS } from './mood'
import { Link } from 'react-router-dom'
import { useContrast } from '../../contrast/release'
import { Ico } from '../../contrast/icons'
import { habitIcon, formatMinutes } from '../../contrast/present'
import './checkIn.css'

export function CheckIn({ openHabits, tasks, daily, busy, onAction, onTapHabit, forced, chains = [], onSetChain }: {
  /** Focus habits not done yet today. */
  openHabits: Habit[]
  /** Unfinished tasks planned for today. */
  tasks: Todo[]
  /** Unfinished items on today's list. */
  daily: DailyTodo[]
  busy: boolean
  onAction: PlanningAction
  onTapHabit: (h: Habit) => void
  /** Opened on purpose (?checkin=1): show the form whatever the time. */
  forced?: boolean
  /** Running daily challenges, asked about one tap each. */
  chains?: Challenge[]
  onSetChain?: (c: Challenge, state: 'done' | 'clean' | 'slip' | 'none') => void
}) {
  const day = dateKey()
  const contrast = useContrast()
  const qc = useQueryClient()
  const notes = useQuery({ queryKey: ['day-notes', 14], queryFn: () => api.dayNotes(14) })
  const saved = notes.data?.find(n => n.date === day)
  const [editing, setEditing] = useState(false)
  const toast = useToast()
  const evening = new Date().getHours() >= EVENING_HOUR
  if (!notes.isSuccess) return contrast ? <p role="status">{notes.isPending ? 'Loading check-in…' :
    <button className="link" onClick={() => void notes.refetch()}>Check-in unavailable. Retry</button>}</p> : null
  if (!evening && !forced && !saved) return null

  if (saved && !editing && !contrast) return <section className="td-checkin td-checkin--done" aria-label="Today's check-in">
    <p><span className="td-checkin__eyebrow">Checked in</span>
      {saved.mood && <b>{MOODS[saved.mood - 1]}</b>}{saved.note && <span className="td-checkin__line">“{saved.note}”</span>}</p>
    <Button size="sm" variant="quiet" onClick={() => setEditing(true)}>Edit</Button>
  </section>

  const leftover = tasks.length + daily.length
  // Priorities stay priorities; if tomorrow already has its three, the task moves
  // without the flag so the rest still go. Each item is tried; failures are counted.
  const moveAll = async () => {
    let unpinned = 0
    await onAction(async () => {
    const tomorrow = nextDateKey()
    let failed = 0
    for (const t of tasks) {
      try { await dailyPlanning.plan(t.id, tomorrow, t.isPriority ?? false) }
      catch {
        if (!t.isPriority) { failed++; continue }
        try { await dailyPlanning.plan(t.id, tomorrow, false); unpinned++ } catch { failed++ }
      }
    }
    for (const d of daily) { try { await dailyPlanning.carry(d.id, tomorrow) } catch { failed++ } }
    if (failed) throw new Error(`${failed} of ${leftover} couldn't be moved`)
    }, `Moved ${leftover} to tomorrow.`)
    if (unpinned) toast.show({ message: `${unpinned} moved without priority: tomorrow already has three.` })
  }

  if (contrast) return <div className="cols sep"><div>
    <NoteForm key={saved ? `${saved.mood}:${saved.note}` : 'new'} day={day} mood={saved?.mood ?? null} note={saved?.note ?? ''}
      onSaved={async cleared => {
        await qc.invalidateQueries({ queryKey: ['day-notes'] })
        toast.show({ message: cleared ? 'Check-in cleared.' : 'Check-in saved.' })
      }} />
    <div className="heading section"><h2>Today’s tasks</h2><span className="badge">{leftover}</span></div>
    {tasks.map(t => <div key={t.id} className="rule line">
      <button className="tick" disabled={busy} aria-label={'Complete ' + t.title}
        onClick={() => void onAction(() => api.setTodoDone(t.id, true), 'Task done.')}><span/></button>
      <span className="grow">{t.title}</span></div>)}
    {daily.map(d => <div key={d.id} className="rule line">
      <button className="tick" disabled={busy} aria-label={'Complete ' + d.title}
        onClick={() => void onAction(() => api.toggleDailyTodo(d.id), 'Task done.')}><span/></button>
      <span className="grow">{d.title}</span></div>)}
    {!leftover && <p className="meta">Nothing left on today’s list.</p>}
    {leftover > 0 && <button className="subtle sep" disabled={busy} onClick={() => void moveAll()}>Move to tomorrow</button>}
  </div>
  <div className="split">
    <div className="heading section"><h2>Habits</h2><span className="badge">{`${openHabits.filter(h => h.doneToday).length} / ${openHabits.length}`}</span></div>
    {openHabits.map(h => <div className="rule space row" key={h.id}>
      <span className="line"><Ico name={habitIcon(h.name,h.tracksTime)} />{h.name}</span>
      {h.tracksTime
        ? <Link className="link" to={'/habits/' + h.id + '?log=1'}>{h.minutesToday ? formatMinutes(h.minutesToday) + ' logged' : 'Log time'}</Link>
        : <button className="link" disabled={busy} onClick={() => onTapHabit(h)}>{h.doneToday ? <><Ico name="check" size={14}/>Done · Undo</> : 'Mark done'}</button>}</div>)}
    {chains.length > 0 && onSetChain && <>
      <div className="heading section"><h2>Chains</h2></div>
      {chains.map(c => <ChainRow key={c.id} c={c} day={day} onSet={s => onSetChain(c, s)} />)}</>}
  </div></div>
  return <section className="td-checkin" aria-labelledby="td-checkin-title">
    <h2 id="td-checkin-title" className="td-checkin__title">Close the day</h2>

    {openHabits.length > 0 && <div className="td-checkin__part">
      <span className="td-checkin__label">Still open</span>
      <div className="td-checkin__habits">
        {openHabits.map(h => <button key={h.id} type="button" className="td-checkin__habit" onClick={() => { haptic(); onTapHabit(h) }}
          aria-label={h.tracksTime ? `Start ${h.name} timer` : `Mark ${h.name} done`}>{h.name}</button>)}
      </div>
    </div>}

    {leftover > 0 && <div className="td-checkin__part td-checkin__row">
      <span>{leftover} unfinished on today's list</span>
      <Button size="sm" disabled={busy} onClick={() => void moveAll()}>Move to tomorrow</Button>
    </div>}

    {chains.length > 0 && onSetChain && <div className="td-checkin__part">
      <span className="td-checkin__label">Chains</span>
      {chains.map(c => <ChainRow key={c.id} c={c} day={day} onSet={s => onSetChain(c, s)} />)}
    </div>}

    <NoteForm key={saved ? `${saved.mood}:${saved.note}` : 'new'} day={day} mood={saved?.mood ?? null} note={saved?.note ?? ''}
      onSaved={async () => { await qc.invalidateQueries({ queryKey: ['day-notes'] }); setEditing(false) }} />
  </section>
}

function ChainRow({ c, day, onSet }: { c: Challenge; day: string; onSet: (s: 'done' | 'clean' | 'slip' | 'none') => void }) {
  const avoid = isAvoid(c)
  const state = chainOf(c, day).today
  const contrast = useContrast()
  if (contrast) return <div className="rule space row">
    <span><Link to="/challenges" aria-label={'Review ' + c.name + ' in Challenges'}>{c.name}</Link></span>
    {avoid ? <div className="line">
      {state === 'pending' && <button className="link" onClick={() => { haptic(); onSet('clean') }}>Clean</button>}
      <button className="link" onClick={() => onSet(state === 'slip' ? 'none' : 'slip')}>
        {state === 'slip' ? 'Undo slip' : 'I slipped'}
      </button>
    </div> : <button className="link" onClick={() => { haptic(); onSet(state === 'clean' ? 'none' : 'done') }}>
      {state === 'clean' ? <><Ico name="check" size={14} />Done · Undo</> : 'Done'}
    </button>}
  </div>
  return <div className="td-checkin__chain">
    <span>{avoid ? <>Still clean on <b>{c.name}</b>?</> : <>Did you do <b>{c.name}</b>?</>}</span>
    {state === 'pending'
      ? <span className="td-checkin__chain-btns">
        {avoid
          ? <><Button size="sm" onClick={() => { haptic(); onSet('clean') }}>✓ Clean</Button><Button size="sm" variant="quiet" onClick={() => onSet('slip')}>Slipped</Button></>
          : <Button size="sm" onClick={() => { haptic(); onSet('done') }}>✓ Done</Button>}
      </span>
      : <span className="td-checkin__chain-btns">
        <span className={state === 'slip' ? 'td-checkin__chain-slip' : 'td-checkin__chain-done'}>{state === 'slip' ? '✕ Slip logged' : '✓ Logged'}</span>
        <Button size="sm" variant="quiet" onClick={() => onSet('none')}>Undo</Button>
      </span>}
  </div>
}

function NoteForm({ day, mood: savedMood, note: savedNote, onSaved }: { day: string; mood: number | null; note: string; onSaved: (cleared: boolean) => Promise<void> }) {
  const existing = savedMood != null || savedNote !== ''
  const contrast = useContrast()
  const toast = useToast()
  const [mood, setMood] = useState<number | null>(savedMood)
  const [note, setNote] = useState(savedNote)
  const [state, setState] = useState<'idle' | 'saving' | string>('idle')
  async function save(e: FormEvent, clear = false) {
    e.preventDefault()
    const empty = mood == null && !note.trim()
    if (state === 'saving') return
    // The full page offers an explicit Clear button. Keep the compact form's original behaviour.
    if (!clear && empty && (contrast || !existing)) {
      if (contrast) toast.show({ message: 'Choose a mood or add a note.' })
      return
    }
    setState('saving')
    try {
      await api.saveDayNote(day, clear ? { mood: null, note: null } : { mood, note: note.trim() || null })
      await onSaved(clear || empty)
      setState('idle')
    }
    catch (err) { setState(err instanceof Error ? err.message : String(err)) }
  }
  if (contrast) return <form className="entry stack" onSubmit={save}>
    <span className="label"><Ico name="cal" size={14}/>{new Date(day + 'T12:00:00').toLocaleDateString('en-GB',{weekday:'long'}) + ' · ' + new Date(day + 'T12:00:00').toLocaleDateString('en-GB',{day:'numeric',month:'long'})}</span>
    <h2>How was today?</h2>
    <div className="pick" role="group" aria-label="How was today?">
      {MOODS.map((m,i) => <button key={m} type="button" aria-pressed={mood === i+1} onClick={() => setMood(mood === i+1 ? null : i+1)}>{m}</button>)}
    </div>
    <label>One line about today (optional)<textarea value={note} rows={3} maxLength={500} onChange={event => setNote(event.target.value)} /></label>
    {state !== 'saving' && state !== 'idle' && <p role="alert">{state}</p>}
    <div className="wrap">
      <button className="primary" type="submit" disabled={state === 'saving'}>{state === 'saving' ? 'Saving…' : 'Save check-in'}</button>
      {existing ? <button className="quiet" type="button" disabled={state === 'saving'} onClick={e => void save(e, true)}>Clear check-in</button>
        : <Link className="quiet" to="/">Cancel</Link>}
    </div>
  </form>
  return <form className="td-checkin__part" onSubmit={save}>
    <span className="td-checkin__label" id="td-mood">How was today?</span>
    <div className="td-mood" role="radiogroup" aria-labelledby="td-mood">
      {MOODS.map((m, i) => <button key={m} type="button" role="radio" aria-checked={mood === i + 1} className="td-mood__opt"
        onClick={() => setMood(mood === i + 1 ? null : i + 1)}><span className="td-mood__dot" data-mood={i + 1} aria-hidden="true" />{m}</button>)}
    </div>
    <label className="ui-sr-only" htmlFor="td-note">One line about today</label>
    <input id="td-note" className="td-checkin__input" value={note} onChange={e => setNote(e.target.value)} maxLength={500} placeholder="One line about today (optional)" enterKeyHint="done" />
    {!['idle', 'saving'].includes(state) && <p role="alert" className="td-error">{state}</p>}
    <Button type="submit" variant="primary" block disabled={state === 'saving' || (mood == null && !note.trim() && !existing)}>
      {state === 'saving' ? 'Saving…' : existing && mood == null && !note.trim() ? 'Clear check-in' : 'Save check-in'}</Button>
  </form>
}
