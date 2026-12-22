import type { Goal, GoalInput } from '../../api'

// Keep enough decimal places for a single logged minute to round-trip.
export function hourTargetField(goal?: Goal): string {
  if (goal?.setupPending) return ''
  return goal ? String(Math.round(goal.targetMinutes / 60 * 1000) / 1000) : '100'
}

export function hourTargetMinutes(hours: string): number {
  const minutes = Math.round(Number(hours) * 60)
  return minutes > 0 && minutes <= 2147483647 ? minutes : 0
}

// The original is the version on opening the form, even after a query refresh.
export function hourGoalInput(original: Goal | undefined,
  values: Omit<GoalInput, 'expected' | 'colorHex' | 'targetHours'> & { targetMinutes: number }): GoalInput {
  return {
    ...values,
    targetHours: Math.floor(values.targetMinutes / 60),
    colorHex: original ? original.colorHex : '#b23a5b',
    expected: original ? {
      name: original.name, targetMinutes: original.targetMinutes, countAllTime: original.countAllTime,
      startDate: original.startDate, targetDate: original.targetDate, colorHex: original.colorHex,
      setupPending: !!original.setupPending, archived: original.archived, sourceHabitIds: original.sources.map(s => s.habitId),
    } : undefined,
  }
}
