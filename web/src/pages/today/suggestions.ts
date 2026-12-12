import type { CalendarEvent, Habit, TodayBundle } from '../../api'
import type { SkillGoal } from '../../skillGoals'

type Meeting = Pick<CalendarEvent, 'title' | 'startsAt'>
export type FocusSuggestion = { habit: Habit; goal: SkillGoal | null; minutes: number }
export type TodaySuggestions = {
  nextEvent: (Meeting & Partial<CalendarEvent>) | null
  minutesUntil: number | null
  state: 'light' | 'empty' | 'done' | 'busy' | 'ready'
  options: FocusSuggestion[]
}

/** The next appointment stays visible even when practice can wait. */
export function todaySuggestions(
  { schedule, lightDayMode }: Pick<TodayBundle, 'schedule' | 'lightDayMode'>,
  focus: readonly Habit[],
  goals: readonly SkillGoal[],
  now: Date,
  workMeetings: readonly Meeting[] = [],
): TodaySuggestions {
  const time = now.getTime()
  const timed = schedule.events.filter(e => !e.allDay)
  // The work brief supplies no end times, so it can only inform upcoming appointments.
  const inEvent = timed.some(e => Date.parse(e.startsAt) <= time && time < Date.parse(e.endsAt))
  let nextEvent: TodaySuggestions['nextEvent'] = null
  let nextStart = new Date(now).setHours(24, 0, 0, 0)
  for (const event of [...timed, ...workMeetings]) {
    const start = Date.parse(event.startsAt)
    if (start > time && start < nextStart) {
      nextEvent = event
      nextStart = start
    }
  }
  const gap = nextEvent ? (nextStart - time) / 60_000 : Infinity
  const calendar = { nextEvent, minutesUntil: nextEvent ? Math.ceil(gap) : null }

  if (lightDayMode) return { ...calendar, state: 'light', options: [] }
  const habits = focus.filter(h => h.tracksTime)
  if (!habits.length) return { ...calendar, state: 'empty', options: [] }
  const open = habits.filter(h => !h.doneToday)
  if (!open.length) return { ...calendar, state: 'done', options: [] }

  // Leave five minutes to get ready for the next appointment.
  const minutes = [25, 15, 10].find(length => length + 5 <= gap)
  if (inEvent || !minutes) return { ...calendar, state: 'busy', options: [] }

  const options = open.map(habit => ({
    habit, minutes,
    goal: goals.find(g => g.habitId === habit.id && g.placement === 'focus' && !g.doneOn) ?? null,
  })).sort((a, b) => Number(!!b.goal) - Number(!!a.goal))
  return { ...calendar, state: 'ready', options }
}
