// Habits: one card per habit (streak, cadence, one-tap action, heatmap) that opens
// the habit's own page.
import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { useQueryClient } from '@tanstack/react-query'
import { useContrast } from '../contrast/release'
import { Ico } from '../contrast/icons'
import { formatMinutes, habitIcon } from '../contrast/present'
import { ActivityGrid, Choices, Destination, Expand, PageTitle } from './progress/Progress'
import { skillProgressApi } from '../skillProgressApi'
import { api, type Goal, type Habit, type HabitHeatmap } from '../api'
import { useTimer } from '../timer/useTimer'
import { Button, Sheet, Skeleton, Tabs } from '../ui'
import { useToast } from '../ui/hooks'
import { QUEUED, setDone } from '../offline/habitSync'
import { Celebration } from '../components/Celebration'
import { daysBetween, fmtDaySpan, fmtHours } from '../lib'
import { HabitCard, type Range } from './habits/HabitCard'
import { useStreakMilestones } from './habits/milestones'
import { lastHabits, rememberHabits } from './habits/lastLoaded'
import { SeasonBanner, SeasonForm, SeasonSheet } from './habits/SeasonSheet'
import { LevelCard } from './habits/LevelCard'
import { useLevels } from './habits/useLevels'
import { useSkillGoals } from './habits/useSkillGoals'
import { titleFor } from './habits/levels'
import { useSeasons } from './habits/useSeasons'
import { splitByFocus } from '../seasons'
import { cellsFor, daysThisWeek, goalForHabit, heatWithToday, isWeekly, minutesByDate, todayKey, weeklyTarget } from './habits/stats'
import './habits/habits.css'

const YEAR_DAYS = 371 // 53 weeks, so the calendar view always fills its first column
const RANGE_DAYS: Record<Range, number> = { '4w': 28, '6m': 182, y: YEAR_DAYS }
const ranges = [{ value: '4w', label: '4 weeks' }, { value: '6m', label: '6 months' }, { value: 'y', label: 'Year' }] as const

// Goal ids whose completion was already celebrated, so the confetti shows once.
const CELEB_KEY = 'pd:goals-celebrated'
const loadCelebrated = (): number[] => { try { return JSON.parse(localStorage.getItem(CELEB_KEY) || '[]') } catch { return [] } }
const RANGE_KEY = 'pd:habits-range'
const loadRange = (): Range => { try { const v = localStorage.getItem(RANGE_KEY); return v === '6m' || v === 'y' ? v : '4w' } catch { return '4w' } }

export default function HabitsPage() {
  const contrast = useContrast()
  const [params] = useSearchParams()
  const qc = useQueryClient()
  // Start from what was last loaded, so coming back (even offline) shows the list.
  const [cached] = useState(lastHabits)
  const [habits, setHabits] = useState<Habit[]>(() => cached?.habits ?? [])
  const [heat, setHeat] = useState<HabitHeatmap[]>(() => cached?.heat ?? [])
  const [goals, setGoals] = useState<Goal[]>(() => cached?.goals ?? [])
  const [loading, setLoading] = useState(true)
  // True once the server has answered: an empty list then means no habits, not "not loaded".
  const [loaded, setLoaded] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [range, setRangeState] = useState<Range>(loadRange)
  const [adding, setAdding] = useState(false)
  const [celebrated, setCelebrated] = useState(loadCelebrated)
  const { isRunning, elapsedMs, start, stop, dataTick } = useTimer()
  const toast = useToast()
  const milestone = useStreakMilestones(habits)
  const { levels, celebrate: levelUp, dismiss: dismissLevelUp } = useLevels(habits, loaded)
  const skillGoals = useSkillGoals().all
  const navigate = useNavigate()
  const { current: season, loaded: seasonsLoaded } = useSeasons()
  const [seasonOpen, setSeasonOpen] = useState(false)

  const setRange = (r: Range) => { setRangeState(r); try { localStorage.setItem(RANGE_KEY, r) } catch { /* private mode */ } }

  const load = useCallback(() =>
    Promise.all([api.habits(), api.habitsHeatmap(YEAR_DAYS), api.goals()])
      .then(([h, hm, g]) => { setHabits(h); setHeat(hm); setGoals(g); setError(null); setLoaded(true) })
      .catch(e => setError(e instanceof Error ? e.message : String(e)))
      .finally(() => setLoading(false)), [])
  useEffect(() => { void load() }, [load])
  // A timer stopped here, in the action bar or on another device logs minutes: refetch.
  useEffect(() => { if (dataTick) void load() }, [dataTick, load])
  // Taps saved offline were just sent: show the server's totals.
  useEffect(() => { const on = () => void load(); window.addEventListener('pd:habits-synced', on); return () => window.removeEventListener('pd:habits-synced', on) }, [load])

  // Show a change at once: the habit row and today's heatmap cell.
  // Remember what is on screen, local (queued) changes included, for the next visit.
  useEffect(() => { if (loaded || habits.length) rememberHabits({ habits, heat, goals, heatDays: YEAR_DAYS }) }, [loaded, habits, heat, goals])

  function showHabit(row: Habit) {
    const today = todayKey()
    setHabits(list => list.map(h => h.id === row.id ? row : h))
    setHeat(list => list.map(r => r.id === row.id ? heatWithToday(r, row, today) : r))
  }
  // A failed write reloads so the page shows what was actually saved.
  const failed = (e: unknown) => {
    toast.show({ message: `Couldn't save: ${e instanceof Error ? e.message : String(e)}`, tone: 'error' })
    void load()
  }

  const OFFLINE_NOTE = 'Saved on this device · syncs when you are back online'

  async function toggle(h: Habit, undo = false) {
    const next = { ...h, doneToday: !h.doneToday }
    showHabit(next)
    try {
      const reply = await setDone(h, todayKey(), next.doneToday)
      if (reply !== QUEUED && reply.habit) showHabit(reply.habit)
      if (contrast && reply !== QUEUED) {
        for (const key of ['today-bundle', 'habits', 'stats']) void qc.invalidateQueries({ queryKey: [key] })
      }
      const now = reply !== QUEUED && reply.habit ? reply.habit : next
      if (!undo) toast.show({
        message: reply === QUEUED ? `${h.name}: ${OFFLINE_NOTE}` : h.doneToday ? `${h.name} unmarked for today` : `${h.name} done`,
        action: { label: 'Undo', onClick: () => { void toggle(now, true) } },
      })
    } catch (e) { failed(e) }
  }

  // TimerProvider shows the error banner.
  const startTimer = (h: Habit) => {
    const focused = skillGoals.find(g => g.habitId === h.id && g.placement === 'focus' && !g.doneOn)
    void start(h.id, h.name, focused?.id).catch(() => {})
  }
  const stopTimer = (h: Habit) => { void stop(h.id).catch(() => {}) }

  const celebrating = goals.find(g => g.state === 'complete' && !g.archived && !celebrated.includes(g.id)) ?? null
  const dismissCelebration = useCallback(() => {
    if (!celebrating) return
    const ids = [...new Set([...loadCelebrated(), celebrating.id])]
    try { localStorage.setItem(CELEB_KEY, JSON.stringify(ids)) } catch { /* private mode */ }
    setCelebrated(ids)
  }, [celebrating])

  const heatById = new Map(heat.map(r => [r.id, minutesByDate(r)] as const))
  // The season's habits lead and make up the week's score; the rest sit below.
  const { focus, others } = splitByFocus(habits, season)
  const withWeek = (list: Habit[]) => list.map(h => ({ h, done: daysThisWeek(heatById.get(h.id) ?? new Map()) }))
  const week = withWeek(focus)
  const weekDone = week.reduce((s, { h, done }) => s + Math.min(done, weeklyTarget(h)), 0)
  const weekTarget = week.reduce((s, { h }) => s + weeklyTarget(h), 0)
  const longest = focus.filter(h => !isWeekly(h)).reduce((m, h) => Math.max(m, h.currentStreak), 0)
  const card = ({ h, done }: { h: Habit; done: number }, r: Range) => {
    const byDate = heatById.get(h.id) ?? new Map<string, number>()
    return <HabitCard key={h.id} habit={h} range={r} cells={cellsFor(h, byDate, RANGE_DAYS[r])} doneThisWeek={done}
      goal={goalForHabit(goals, h.id)} running={isRunning(h.id)} elapsedMs={elapsedMs(h.id)} milestone={milestone === h.id} level={levels.byHabit.get(h.id)?.level}
      activeGoal={skillGoals.find(g => g.habitId === h.id && g.placement === 'focus' && !g.doneOn)}
      onOpen={() => navigate(`/habits/${h.id}`)} onToggle={() => void toggle(h)} onStart={() => startTimer(h)} onStop={() => stopTimer(h)} />
  }

  if (contrast) {
    const back = () => navigate('/habits', { replace: true })
    if (params.get('new') === '1') return <NewHabitPage onCreated={async () => {
      for (const key of ['today-bundle', 'habits','stats']) void qc.invalidateQueries({ queryKey: [key] })
      await load()
      back()
    }} />
    if (params.get('season') === '1') {
      if (error || (!seasonsLoaded && !loading)) return <div role="alert">Waiting for habits and season data. <button className="link" onClick={() => { void load(); void qc.invalidateQueries({queryKey:['seasons']}) }}>Retry</button></div>
      if (!loaded || !seasonsLoaded) return <Skeleton />
      return <SeasonForm compact habits={habits} key={season?.id ?? 0} current={season} onDone={back} />
    }
    const grid = (list: Habit[]) => <div className="tiles sep">
      {list.map(h => <article key={h.id} className="entry" data-zone="habits" aria-label={h.name}>
        <div className="line">
          <div className="grow">
            <Destination to={`/habits/${h.id}`} title={h.name} icon={habitIcon(h.name,h.tracksTime)}
              detail={`${h.currentStreak} ${isWeekly(h) ? 'week' : 'day'} streak · ` + (h.tracksTime ? formatMinutes(h.minutesToday) + ' today' : h.doneToday ? 'Done today' : 'Open today')} />
          </div>
          {h.tracksTime ? <Link to={`/habits/${h.id}?log=1`} aria-label={'Log ' + h.name} className="subtle"><Ico name="plus" size={17} /></Link>
            : <button type="button" className="tick" aria-label={h.name} role="checkbox" aria-checked={h.doneToday} onClick={() => void toggle(h)}>
              <span>{h.doneToday && <Ico name="check" size={15} />}</span>
            </button>}
        </div>
        <ActivityGrid cells={cellsFor(h, heatById.get(h.id) ?? new Map(), RANGE_DAYS[range])} label={h.name + ' activity'} />
      </article>)}
    </div>
    return <div className="pd-progress" data-page="habits">
      <PageTitle title="Habits">
        <div className="wrap">
          <Link className="outline" to="?season=1">{season?.name || (season ? 'Change season' : 'Set a season')}</Link>
          <Link className="primary" to="?new=1"><Ico name="plus" size={15} />New habit</Link>
        </div>
      </PageTitle>
      <div className="space sep">
        <Expand label="Week, level and habit progress" summary={<div className="meta">{`${focus.filter(h => h.doneToday).length} of ${focus.length} done today`}</div>}>
          <div className="meta">This week <b>{weekDone} of {weekTarget}</b>{longest > 0 && <> · longest run <b>{longest} {longest === 1 ? 'day' : 'days'}</b></>}</div>
          <div className="wrap"><Link className="link" to="/goals">Goals</Link><Link className="link" to="/stats">Stats</Link></div>
          <LevelCard level={levels.player} link />
          {season && <SeasonBanner habits={habits} current={season} onEdit={() => navigate('?season=1')} />}
          {week.map(({ h, done }) => <div key={h.id} className="pd-substat"><Link to={`/habits/${h.id}`}>{h.name}</Link>
            <small>{done} / {weeklyTarget(h)} days · Level {levels.byHabit.get(h.id)?.level}</small></div>)}
        </Expand>
        <Choices options={ranges} current={range} onChoose={setRange} label="Heatmap range" />
      </div>
      {error && <p role="alert">Couldn't load habits ({error}). <button className="link" onClick={() => void load()}>Retry</button></p>}
      {loading && !habits.length && <Skeleton />}
      {!loading && !habits.length && !error && <p className="meta sep">No habits yet. Add one to start a streak.</p>}
      {grid(focus)}
      {others.length > 0 && <><div className="heading section"><h2>Outside this season</h2></div>{grid(others)}</>}
      {celebrating && <Celebration eyebrow="Goal complete" title={celebrating.name} figure={fmtHours(celebrating.targetMinutes)}
        note={celebrating.completedOn && celebrating.startDate ? `Done in ${fmtDaySpan(Math.max(1, daysBetween(celebrating.startDate, celebrating.completedOn)))}.` : 'Target reached.'}
        onDone={dismissCelebration} />}
      {!celebrating && levelUp && <Celebration eyebrow={levelUp.newTitle ? 'New title' : 'Level up'} title={levelUp.newTitle ? levelUp.title : `Level ${levelUp.level}`}
        figure={String(levelUp.level)} note={levelUp.newTitle ? `You're now ${titleFor(levelUp.level)} · level ${levelUp.level}.` : `${levelUp.title} · keep going.`} onDone={dismissLevelUp} />}
    </div>
  }
  return <div className="hb-page">
    <header className="hb-head">
      <div>
        <h1>Habits</h1>
        {habits.length > 0 && <p className="hb-head__summary">
          This week <b>{weekDone} of {weekTarget}</b>{longest > 0 && <> · longest run <b>{longest} {longest === 1 ? 'day' : 'days'}</b></>}
        </p>}
      </div>
      <div className="hb-head__actions">
        <Link className="ui-btn ui-btn--quiet ui-btn--sm" to="/goals">Goals</Link>
        <Link className="ui-btn ui-btn--quiet ui-btn--sm" to="/stats">Stats</Link>
        <Button size="sm" variant="quiet" icon="plus" onClick={() => setAdding(true)}>New habit</Button>
      </div>
    </header>

    {habits.length > 0 && <LevelCard level={levels.player} link />}

    {habits.length > 0 && <SeasonBanner habits={habits} current={season} onEdit={() => setSeasonOpen(true)} />}

    <Tabs options={ranges} value={range} onChange={setRange} label="Heatmap range" />

    {error && <p className="hb-error" role="alert">Couldn't load habits ({error}). <Button size="sm" variant="quiet" onClick={() => void load()}>Retry</Button></p>}

    <div className={`hb-list hb-list--${range}`}>
      {loading && habits.length === 0 && Array.from({ length: 4 }, (_, i) => <div key={i} className="hb-card" aria-hidden="true"><Skeleton height={22} width="40%" /><Skeleton height={14} /></div>)}
      {loading && <p className="ui-sr-only" role="status">Loading habits…</p>}
      {week.map(w => card(w, range))}
      {!loading && !error && habits.length === 0 && <p className="hb-hint">No habits yet. Add one to start a streak.</p>}
    </div>

    {others.length > 0 && <section className="hb-others" aria-labelledby="hb-others">
      <div className="hb-others__head"><h2 id="hb-others">Not in focus</h2><span className="hb-hint">Still tracked · log any time</span></div>
      {/* Always the 4-week strip: these are for a quick tick, not study. */}
      <div className="hb-list hb-list--4w">{withWeek(others).map(w => card(w, '4w'))}</div>
    </section>}

    <SeasonSheet open={seasonOpen} habits={habits} current={season} onClose={() => setSeasonOpen(false)} />

    <NewHabitSheet open={adding} onClose={() => setAdding(false)} onCreated={async () => { setAdding(false); await load() }} />

    {/* Wait for any sheet to close: a modal dialog would hide the celebration while its timer marks it seen. */}
    {celebrating && !adding && <Celebration eyebrow="Goal complete" title={celebrating.name}
      figure={fmtHours(celebrating.targetMinutes)}
      note={celebrating.completedOn && celebrating.startDate ? `Done in ${fmtDaySpan(Math.max(1, daysBetween(celebrating.startDate, celebrating.completedOn)))}.` : 'Target reached.'}
      onDone={dismissCelebration} />}
    {!celebrating && levelUp && !adding && <Celebration eyebrow={levelUp.newTitle ? 'New title' : 'Level up'} title={levelUp.newTitle ? levelUp.title : `Level ${levelUp.level}`}
      figure={String(levelUp.level)} note={levelUp.newTitle ? `You're now ${titleFor(levelUp.level)} · level ${levelUp.level}.` : `${levelUp.title} · keep going.`} onDone={dismissLevelUp} />}
  </div>
}

function NewHabitPage({ onCreated }: { onCreated: () => Promise<void> }) {
  const [timed, setTimed] = useState(true)
  const [name, setName] = useState('')
  const [weekly, setWeekly] = useState(false)
  const [target, setTarget] = useState('3')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [created, setCreated] = useState<number>()
  async function submit(event: FormEvent) {
    event.preventDefault()
    if (busy || !name.trim()) return
    setBusy(true)
    let id = created
    try {
      if (id == null) {
        id = (await api.createHabit(name.trim(), timed)).id
        setCreated(id)
      }
      if (weekly) await skillProgressApi.cadence(id, 'weekly', Number(target))
      await onCreated()
    } catch (e) {
      setError((id == null ? '' : 'Habit created. Retry saving its rhythm. ') + (e instanceof Error ? e.message : String(e)))
    } finally { setBusy(false) }
  }
  return <div className="pd-progress pageWidth" data-page="newhabit">
    <PageTitle title="New habit" />
    <form className="stack sep" onSubmit={submit}>
      <label>Name<input required maxLength={80} disabled={busy || created != null} value={name} onChange={e => setName(e.target.value)} /></label>
      <label>Tracking<select disabled={busy || created != null} value={timed ? 'minutes' : 'check'} onChange={e => setTimed(e.target.value === 'minutes')}>
        <option value="minutes">Minutes</option><option value="check">Check off</option>
      </select></label>
      <label>Rhythm<select disabled={busy} value={weekly ? 'weekly' : 'daily'} onChange={e => setWeekly(e.target.value === 'weekly')}>
        <option value="daily">Daily</option><option value="weekly">Weekly</option>
      </select></label>
      {weekly && <label>Practice days a week<input type="number" min={1} max={7} required value={target} onChange={e => setTarget(e.target.value)} /></label>}
      {error && <p role="alert">{error}</p>}
      <button type="submit" className="primary block" disabled={busy}>{busy ? 'Saving…' : created ? 'Save rhythm' : 'Create habit'}</button>
    </form>
  </div>
}

function NewHabitSheet({ open, onClose, onCreated }: { open: boolean; onClose: () => void; onCreated: () => Promise<void> }) {
  const [name, setName] = useState('')
  const [timed, setTimed] = useState(true)
  const [error, setError] = useState('')
  async function submit(e: FormEvent) {
    e.preventDefault()
    if (!name.trim()) return
    try { await api.createHabit(name.trim(), timed); setName(''); setTimed(true); setError(''); await onCreated() }
    catch (err) { setError(err instanceof Error ? err.message : String(err)) }
  }
  return <Sheet open={open} onClose={onClose} title="New habit" labelledBy="new-habit-title">
    <form className="hb-sheet" onSubmit={submit}>
      <label className="hb-field"><span>Name</span>
        <input className="hb-input" value={name} onChange={e => setName(e.target.value)} placeholder="e.g. Guitar" maxLength={80} required />
      </label>
      <label className="hb-check"><input type="checkbox" checked={timed} onChange={e => setTimed(e.target.checked)} /> Track time (log minutes)</label>
      {error && <p role="alert" className="hb-error">{error}</p>}
      <Button type="submit" variant="primary" block>Add habit</Button>
    </form>
  </Sheet>
}
