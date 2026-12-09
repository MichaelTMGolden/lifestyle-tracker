// Habits: one card per habit (streak, cadence, one-tap action, heatmap) that opens
// the habit's own page, then the four pillars and hour goals. Challenges have their own tab.
import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { api, type Goal, type Habit, type HabitHeatmap } from '../api'
import { useTimer } from '../timer/useTimer'
import { Button, Sheet, Skeleton, Tabs } from '../ui'
import { useToast } from '../ui/hooks'
import { QUEUED, setDone } from '../offline/habitSync'
import { Celebration } from '../components/Celebration'
import { daysBetween, fmtDaySpan, fmtHours } from '../lib'
import { GoalsSection } from './habits/Goals'
import { HabitCard, type Range } from './habits/HabitCard'
import { useStreakMilestones } from './habits/milestones'
import { lastHabits, rememberHabits } from './habits/lastLoaded'
import { SeasonBanner, SeasonSheet } from './habits/SeasonSheet'
import { LevelCard } from './habits/LevelCard'
import { useLevels } from './habits/useLevels'
import { useSkillGoals } from './habits/useSkillGoals'
import { sortGoals } from '../skillGoals'
import { isWorkPractice, titleFor } from './habits/levels'
import { useSeasons } from './habits/useSeasons'
import { splitByFocus } from '../seasons'
import { cellsFor, daysThisWeek, goalForHabit, heatWithToday, isWeekly, minutesByDate, todayKey, weeklyTarget } from './habits/stats'
import { pillarsApi, type PillarsOverview } from '../pillarsApi'
import { PillarCard } from './habits/PillarCard'
import { SongAnvil } from './writing/SongAnvil'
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
  const [pillars, setPillars] = useState<PillarsOverview | null>(null)
  const [anvilOpen, setAnvilOpen] = useState(false)
  const personalHabits = habits.filter(h => !isWorkPractice(h))
  const milestone = useStreakMilestones(personalHabits)
  const { levels, celebrate: levelUp, dismiss: dismissLevelUp } = useLevels(personalHabits, loaded, {
    ironMarksCount: pillars?.ironMarksCount,
    lockedTiersTotal: pillars?.lockedTiersTotal,
  })
  const skillGoals = useSkillGoals().all
  const navigate = useNavigate()
  const { current: season } = useSeasons()
  const [seasonOpen, setSeasonOpen] = useState(false)

  const setRange = (r: Range) => { setRangeState(r); try { localStorage.setItem(RANGE_KEY, r) } catch { /* private mode */ } }

  const loadPillars = useCallback(() =>
    pillarsApi.pillars().then(setPillars).catch(() => {}), [])

  const load = useCallback(() =>
    Promise.all([api.habits(), api.habitsHeatmap(YEAR_DAYS), api.goals(), pillarsApi.pillars().catch(() => null)])
      .then(([h, hm, g, p]) => {
        setHabits(h); setHeat(hm); setGoals(g); if (p) setPillars(p)
        setError(null); setLoaded(true)
      })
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
      const now = reply !== QUEUED && reply.habit ? reply.habit : next
      if (!undo) toast.show({
        message: reply === QUEUED ? `${h.name}: ${OFFLINE_NOTE}` : h.doneToday ? `${h.name} unmarked for today` : `${h.name} done`,
        action: { label: 'Undo', onClick: () => { void toggle(now, true) } },
      })
    } catch (e) { failed(e) }
  }

  // TimerProvider shows the error banner.
  const startTimer = (h: Habit) => { void start(h.id, h.name).catch(() => {}) }
  const stopTimer = (h: Habit) => { void stop(h.id).catch(() => {}) }

  const celebrating = goals.find(g => g.state === 'complete' && !g.archived && !celebrated.includes(g.id)) ?? null
  const dismissCelebration = useCallback(() => {
    if (!celebrating) return
    const ids = [...new Set([...loadCelebrated(), celebrating.id])]
    try { localStorage.setItem(CELEB_KEY, JSON.stringify(ids)) } catch { /* private mode */ }
    setCelebrated(ids)
  }, [celebrating])

  const heatById = new Map(heat.map(r => [r.id, minutesByDate(r)] as const))
  // The season's habits lead and make up the week's score; the rest sit below (Work excluded).
  const { focus, others } = splitByFocus(personalHabits, season)
  const withWeek = (list: Habit[]) => list.map(h => ({ h, done: daysThisWeek(heatById.get(h.id) ?? new Map()) }))
  const week = withWeek(focus)
  const weekDone = week.reduce((s, { h, done }) => s + Math.min(done, weeklyTarget(h)), 0)
  const weekTarget = week.reduce((s, { h }) => s + weeklyTarget(h), 0)
  const longest = focus.filter(h => !isWeekly(h)).reduce((m, h) => Math.max(m, h.currentStreak), 0)
  const card = ({ h, done }: { h: Habit; done: number }, r: Range) => {
    const byDate = heatById.get(h.id) ?? new Map<string, number>()
    return <HabitCard key={h.id} habit={h} range={r} cells={cellsFor(h, byDate, RANGE_DAYS[r])} doneThisWeek={done}
      goal={goalForHabit(goals, h.id)} running={isRunning(h.id)} elapsedMs={elapsedMs(h.id)} milestone={milestone === h.id} level={levels.byHabit.get(h.id)?.level}
      aims={sortGoals(skillGoals.filter(g => g.habitId === h.id)).open}
      onOpen={() => navigate(`/habits/${h.id}`)} onToggle={() => void toggle(h)} onStart={() => startTimer(h)} onStop={() => stopTimer(h)} />
  }

  return <div className="hb-page">
    <header className="hb-head">
      <div>
        <h1>Habits</h1>
        {personalHabits.length > 0 && <p className="hb-head__summary">
          This week <b>{weekDone} of {weekTarget}</b>{longest > 0 && <> · longest run <b>{longest} {longest === 1 ? 'day' : 'days'}</b></>}
        </p>}
      </div>
      <div className="hb-head__actions">
        <Link className="ui-btn ui-btn--quiet ui-btn--sm" to="/stats">Stats</Link>
        <Button size="sm" variant="quiet" icon="plus" onClick={() => setAdding(true)}>New habit</Button>
      </div>
    </header>

    {personalHabits.length > 0 && <LevelCard level={levels.player} forgeXp={levels.forgeXp} bossXp={levels.bossXp} link />}

    {personalHabits.length > 0 && <SeasonBanner habits={personalHabits} current={season} onEdit={() => setSeasonOpen(true)} />}

    {pillars && pillars.pillars.length > 0 && (
      <section aria-label="The Four Sanctuary Pillars" style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
        <div className="hb-head__actions" style={{ justifyContent: 'space-between', alignItems: 'center' }}>
          <h2 style={{ margin: 0, fontSize: 16 }}>The Four Pillars</h2>
          <Button size="sm" variant={anvilOpen ? 'primary' : 'quiet'} onClick={() => setAnvilOpen(v => !v)}>
            {anvilOpen ? 'Hide Song Anvil' : 'Writing Vault & Anvil'}
          </Button>
        </div>
        <div className="pillars-grid">
          {pillars.pillars.map(p => (
            <PillarCard
              key={p.key}
              pillar={p}
              ladders={pillars.ladders}
              todayIso={todayKey()}
              bwLabel={p.key === 'athleticism' ? `${pillars.bodyweightKg.toFixed(1)}kg${pillars.bodyweightIsFallback ? ' ref' : ''}` : undefined}
              ironMarksCount={p.key === 'athleticism' ? pillars.ironMarksCount : undefined}
              onUpdated={next => { setPillars(next); void load() }}
              onOpenWritingAnvil={p.key === 'writing' ? () => setAnvilOpen(true) : undefined}
            />
          ))}
        </div>
        {anvilOpen && <SongAnvil onScoreChanged={() => void loadPillars()} />}
      </section>
    )}

    <Tabs options={ranges} value={range} onChange={setRange} label="Heatmap range" />

    {error && <p className="hb-error" role="alert">Couldn't load habits ({error}). <Button size="sm" variant="quiet" onClick={() => void load()}>Retry</Button></p>}

    <div className={`hb-list hb-list--${range}`}>
      {loading && personalHabits.length === 0 && Array.from({ length: 4 }, (_, i) => <div key={i} className="hb-card" aria-hidden="true"><Skeleton height={22} width="40%" /><Skeleton height={14} /></div>)}
      {loading && <p className="ui-sr-only" role="status">Loading habits…</p>}
      {week.map(w => card(w, range))}
      {!loading && !error && personalHabits.length === 0 && <p className="hb-hint">No habits yet. Add one to start a streak.</p>}
    </div>

    {others.length > 0 && <section className="hb-others" aria-labelledby="hb-others">
      <div className="hb-others__head"><h2 id="hb-others">Not in focus</h2><span className="hb-hint">Still tracked · log any time</span></div>
      {/* Always the 4-week strip: these are for a quick tick, not study. */}
      <div className="hb-list hb-list--4w">{withWeek(others).map(w => card(w, '4w'))}</div>
    </section>}

    <SeasonSheet open={seasonOpen} habits={personalHabits} current={season} onClose={() => setSeasonOpen(false)} />

    <GoalsSection goals={goals} habits={habits} onChanged={load} />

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
