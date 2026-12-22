// Presentation helpers for the approved dashboard. No sample names and no stored totals.

export function habitIcon(name: string, timed: boolean) {
  if (/guitar|bass|ukulele/i.test(name)) return 'guitar'
  if (/vocal|sing|voice/i.test(name)) return 'mic'
  if (/read|book/i.test(name)) return 'book'
  if (/writ|journal/i.test(name)) return 'pen'
  if (/music|piano/i.test(name)) return 'music'
  if (/run|walk|swim|fitness|exercise/i.test(name)) return 'health'
  return timed ? 'clock' : 'habit'
}

export function formatMinutes(minutes: number): string {
  const n = Math.max(0, Math.round(minutes))
  if (n < 60) return n + ' min'
  const hours = Math.floor(n / 60)
  const rest = n % 60
  return rest ? hours + 'h ' + rest + 'm' : hours + 'h'
}

/** One decimal, trailing zero suppressed. The rail caps at 100; the text uses the true ratio only up to 100. */
export function formatPercent(value: number, max: number): string {
  if (!(max > 0)) return ''
  const n = Math.min(100, Math.round((1000 * value) / max) / 10)
  return Number.isInteger(n) ? String(n) : n.toFixed(1)
}

export function percentNumber(value: number, max: number): number {
  if (!(max > 0)) return 0
  return Math.min(100, Math.round((1000 * value) / max) / 10)
}

export type FollowUp = {
  id: number
  status: string
  provider: string
  snoozedUntil?: string | null
  title: string
  senderName: string
  askedAt: string
  sourceUrl?: string | null
  updatedAt?: string
}

const briefProviders = new Set(['slack', 'work_gmail', 'personal_gmail'])

export function eligibleFollowUps<T extends { status: string; provider: string; snoozedUntil?: string | null; promotedTodoId?: number | null }>(items: readonly T[], today: string): T[] {
  return items.filter(item =>
    item.status === 'open'
    && item.promotedTodoId == null
    && briefProviders.has(item.provider)
    && (!item.snoozedUntil || item.snoozedUntil <= today))
}

export function providerMark(provider: string): 'slack' | 'gmail' | 'other' {
  if (provider === 'slack') return 'slack'
  if (provider === 'work_gmail' || provider === 'personal_gmail') return 'gmail'
  return 'other'
}

export type TaskSource = {
  kind: 'todo' | 'daily'
  id: number
  title: string
  done: boolean
  scope: string
  dueOn: string | null
  priority: number
}

export function todayTaskRows(todos: readonly { id: number; title: string; completedAt: string | null; plannedFor: string | null; scope?: string; dueAt: string | null; priority: number; isPriority?: boolean }[], daily: readonly { id: number; title: string; done: boolean; scope?: string }[], today: string): TaskSource[] {
  const planned = todos
    .filter(todo => todo.plannedFor === today)
    .sort((a, b) => Number(!b.completedAt && !!b.isPriority) - Number(!a.completedAt && !!a.isPriority))
    .map(todo => ({
      kind: 'todo' as const,
      id: todo.id,
      title: todo.title,
      done: todo.completedAt != null,
      scope: todo.scope === 'work' ? 'Work' : 'Personal',
      dueOn: todo.dueAt ? todo.dueAt.slice(0, 10) : null,
      priority: todo.priority,
    }))
  const checks = daily.map(item => ({
    kind: 'daily' as const,
    id: item.id,
    title: item.title,
    done: item.done,
    scope: item.scope === 'work' ? 'Work' : 'Personal',
    dueOn: null,
    priority: 2,
  }))
  // The API already returns manual order within each list.
  return [...checks, ...planned].sort((a, b) => Number(a.done) - Number(b.done))
}

export function taskContext(task: TaskSource, today: string): string {
  if (task.scope === 'Work' && task.dueOn === today) return 'Work · Due today'
  return task.scope
}

export type PinMeter = {
  key: string
  title: string
  href: string
  valueLabel: string
  max: number
  value: number
  context: string
  label: string
}

export function hourPin(goal: { id: number; name: string; targetMinutes: number; accumulatedMinutes: number; weeklyMinutes: number; sevenDayMinutes?: number; remainingMinutes: number; archived: boolean; pinned?: boolean; setupPending?: boolean; state: string }): PinMeter | null {
  if (!goal.pinned || goal.archived || goal.setupPending) return null
  const max = goal.targetMinutes
  const value = goal.accumulatedMinutes
  const reached = max > 0 && value >= max
  const recent = goal.sevenDayMinutes ?? goal.weeklyMinutes
  const context = reached ? 'Target reached' : recent > 0 ? '+' + formatMinutes(recent) + ' in 7 days' : formatMinutes(goal.remainingMinutes) + ' remaining'
  return {
    key: 'hour:' + goal.id,
    title: goal.name,
    href: '/goals/hours/' + goal.id,
    valueLabel: max > 0 ? formatMinutes(value) + ' / ' + formatMinutes(max) : 'Set up',
    max,
    value,
    context,
    label: goal.name + (max > 0 ? ', ' + formatMinutes(value) + ' of ' + formatMinutes(max) : ''),
  }
}

export function skillPin(goal: { id: number; title: string; placement: string; doneOn: string | null; countTarget: number | null; countValue: number; countUnit: string | null; steps: { title: string; doneOn: string | null }[]; horizon: string; note: string | null }, habitName: string): PinMeter | null {
  if (goal.placement !== 'focus' || goal.doneOn) return null
  const counted = goal.countTarget != null && goal.countTarget > 0
  const steps = goal.steps.length
  const doneSteps = goal.steps.filter(step => step.doneOn).length
  const next = goal.steps.find(step => !step.doneOn)
  if (counted) {
    const max = goal.countTarget!
    return {
      key: 'skill:' + goal.id,
      title: goal.title,
      href: '/goals/' + goal.id,
      valueLabel: goal.countValue + ' / ' + max + ' ' + (goal.countUnit || 'steps'),
      max,
      value: goal.countValue,
      context: goal.countValue >= max ? 'Target reached' : (max - goal.countValue) + ' to go',
      label: goal.title + ', ' + goal.countValue + ' of ' + max,
    }
  }
  if (steps > 0) {
    return {
      key: 'skill:' + goal.id,
      title: goal.title,
      href: '/goals/' + goal.id,
      valueLabel: doneSteps + ' / ' + steps + ' steps',
      max: steps,
      value: doneSteps,
      context: next ? 'Next · ' + next.title : doneSteps >= steps ? 'Target reached' : habitName,
      label: goal.title + ', ' + doneSteps + ' of ' + steps + ' steps',
    }
  }
  return {
    key: 'skill:' + goal.id,
    title: goal.title,
    href: '/goals/' + goal.id,
    valueLabel: goal.horizon === 'short' ? 'Short term' : goal.horizon === 'medium' ? 'Medium term' : 'Long term',
    max: 0,
    value: 0,
    context: goal.note || habitName,
    label: goal.title + ', skill goal',
  }
}
