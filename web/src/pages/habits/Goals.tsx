// Hour goals: progress fed by habits' logged minutes. Completed goals retire to a list.
import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { api, type Goal, type GoalInput, type Habit } from '../../api'
import { Collapsible } from '../../components/Collapsible'
import { daysBetween, fmtDate, fmtDaySpan, fmtHours, fmtMonthYear } from '../../lib'
import { Button, Card, Pill, Progress, SectionHead, Sheet } from '../../ui'
import { GoalForm } from './GoalForm'
import { goalPace } from './stats'

export function TimeTargets({ habits }: { habits: Habit[] }) {
  return <Collapsible title="Hour targets" storageKey="pd:hour-targets">
    <HourTargets habits={habits} />
  </Collapsible>
}

function HourTargets({ habits }: { habits: Habit[] }) {
  const { data: goals = [], refetch: onChanged, isPending, error } = useQuery({ queryKey: ['goals'], queryFn: api.goals })
  const [editing, setEditing] = useState<number | 'new' | null>(null)
  const active = goals.filter(g => !g.archived)
  const retired = goals.filter(g => g.archived)

  async function run(work: Promise<unknown>) { await work; setEditing(null); await onChanged() }
  const create = (input: GoalInput) => run(api.createGoal(input))
  const save = (id: number, input: GoalInput) => run(api.updateGoal(id, input))
  // The combined Music practice hours goal: created with its practice habits as sources and
  // target, period and start date unset, so the owner finishes the setup themselves.
  const musicGoal = goals.find(g => !g.archived && g.name === MUSIC_GOAL)
  async function setUpMusicGoal() {
    const status = await api.practiseHubStatus().catch(() => null)
    const mapped = status ? [status.habits.voice, status.habits.guitar, status.habits.writing].filter((id): id is number => id != null) : []
    const sources = mapped.length > 0 ? mapped : habits.filter(h => /^(sing|voice|guitar|writing|lyrics|songwriting)/i.test(h.name.trim())).map(h => h.id)
    if (sources.length === 0) { alert('Map your voice, guitar and writing habits in Connect → Practise Hub first.'); return }
    const { id } = await api.createGoal({ name: MUSIC_GOAL, targetHours: 0, sourceHabitIds: [...new Set(sources)], setupPending: true })
    await onChanged()
    setEditing(id)
  }
  const remove = (id: number) => { if (confirm('Delete this goal? The habits and their logs are untouched.')) void run(api.deleteGoal(id)) }

  if (isPending) return <p className="hb-hint" role="status">Loading hour targets…</p>
  if (error) return <p role="alert" className="hb-error">Couldn't load hour targets. <Button onClick={() => void onChanged()}>Retry</Button></p>
  return <section className="hb-goals" aria-labelledby="hb-goals-title">
    <SectionHead id="hb-goals-title" title="Practice hours"
      aside={<span className="hb-goals__aside">
        {!musicGoal && <Button size="sm" variant="quiet" onClick={() => void setUpMusicGoal()}>Set up {MUSIC_GOAL}</Button>}
        <Button size="sm" variant="quiet" icon="plus" onClick={() => setEditing('new')}>New hour target</Button>
      </span>} />
    <div className="hb-goals__grid">
      {active.map(g => <GoalCard key={g.id} goal={g} onEdit={() => setEditing(g.id)} onDelete={() => remove(g.id)}
        onRetire={() => void run(api.archiveGoal(g.id))} />)}
      {active.length === 0 && <p className="hb-hint">Set an hour target to count practice minutes from one or more habits.</p>}
    </div>
    <Sheet open={editing != null} onClose={() => setEditing(null)} title={editing === 'new' ? 'New hour target' : goals.find(g => g.id === editing)?.setupPending ? `Set up ${MUSIC_GOAL}` : 'Edit hour target'} labelledBy="hb-goal-sheet">
      {editing != null && <GoalForm key={String(editing)} habits={habits} goal={editing === 'new' ? undefined : goals.find(g => g.id === editing)}
        onSubmit={input => void (editing === 'new' ? create(input) : save(editing, input))} />}
    </Sheet>
    {retired.length > 0 && <Collapsible title={`Completed (${retired.length})`} storageKey="pd:goals-completed">
      <ul className="hb-retired">
        {retired.map(g => <li key={g.id}>
          <span className="hb-retired__name">{g.name}</span>
          <span className="hb-hint">{fmtHours(g.targetMinutes)}{g.completedOn ? ` · ${fmtDate(g.completedOn)}` : ''}</span>
          <Button size="sm" variant="quiet" onClick={() => void run(api.unarchiveGoal(g.id))}>Restore</Button>
          <Button size="sm" variant="quiet" className="hb-danger" icon="close" aria-label={`Delete ${g.name}`} onClick={() => remove(g.id)} />
        </li>)}
      </ul>
    </Collapsible>}
  </section>
}

const MUSIC_GOAL = 'Music practice hours'

function GoalCard({ goal: g, onEdit, onDelete, onRetire }: { goal: Goal; onEdit: () => void; onDelete: () => void; onRetire: () => void }) {
  if (g.state === 'setup') return <Card title={g.name} aside={<Pill>Setup</Pill>}>
    <p className="hb-hint">{fmtHours(g.accumulatedMinutes)} recorded from these habits. Choose a target, period and start date to track progress.</p>
    {g.sources.length > 0 && <div className="hb-goal__feeders">
      {g.sources.map(s => <Pill key={s.habitId}>{s.name}</Pill>)}
    </div>}
    <div className="hb-goal__actions">
      <Button size="sm" onClick={onEdit}>Finish setup</Button>
      <Button size="sm" variant="quiet" className="hb-danger" onClick={onDelete}>Delete</Button>
    </div>
  </Card>
  const pace = goalPace(g)
  const done = g.state === 'complete'
  const pct = done ? 100 : Math.round(g.progress * 100)
  const eta = done
    ? g.completedOn ? `Completed ${fmtDate(g.completedOn)}${g.startDate ? ` in ${fmtDaySpan(Math.max(1, daysBetween(g.startDate, g.completedOn)))}` : ''}` : 'Complete'
    : g.state === 'stalled' ? 'No recent practice'
    : g.projectedDate ? `About ${fmtMonthYear(g.projectedDate)} at your 4-week pace`
    : 'No recent pace to project from'

  return <Card title={g.name} tone={done ? 'accent' : undefined}
    aside={pace && <Pill tone={pace.tone}>{pace.text}</Pill>}>
    <div className="hb-goal__figures">
      <span className="hb-goal__value">{fmtHours(done ? g.targetMinutes : g.accumulatedMinutes)}</span>
      <span className="hb-hint">of {fmtHours(g.targetMinutes)} · {pct}%</span>
    </div>
    <Progress value={pct} max={100} label={`${g.name}: ${pct}%`} />
    <p className="hb-hint">
      {!done && `${fmtHours(g.remainingMinutes)} to go · `}{eta}
      {g.targetDate && !done && ` · target ${fmtDate(g.targetDate)}`}
    </p>
    {g.sources.length > 0 && <div className="hb-goal__feeders">
      {g.sources.map(s => <Pill key={s.habitId}>{s.name} · {fmtHours(s.minutes)}</Pill>)}
    </div>}
    <div className="hb-goal__actions">
      {done && <Button size="sm" onClick={onRetire}>Move to Completed</Button>}
      <Button size="sm" variant="quiet" onClick={onEdit}>Edit</Button>
      <Button size="sm" variant="quiet" className="hb-danger" onClick={onDelete}>Delete</Button>
    </div>
  </Card>
}
