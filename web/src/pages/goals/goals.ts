import type { GoalHorizon, GoalPlacement, GoalTier, SkillGoal } from '../../skillGoals'

export const horizonNames: Record<GoalHorizon, string> = { short: 'Short term', medium: 'Medium term', long: 'Long term' }
export const tierNames: Record<GoalTier, string> = { trial: 'Trial', ordeal: 'Ordeal', 'great-boss': 'Great Boss' }
export const tierRewards: Record<GoalTier, number> = { trial: 250, ordeal: 600, 'great-boss': 1500 }
export const placementNames: Record<GoalPlacement, string> = { focus: 'In focus', next: 'Up next', backlog: 'Backlog', done: 'Completed' }

export const goalUrl = (id: number) => '/goals/' + id
export function focusNotice(goals: SkillGoal[], habitId: number, excluded?: number) {
  const prior = goals.find(g => g.habitId === habitId && g.id !== excluded && g.placement === 'focus')
  return prior ? '“' + prior.title + '” will move to Up next.' : ''
}

export function goalAncestors(goal: SkillGoal, goals: SkillGoal[]) {
  const byId = new Map(goals.map(g => [g.id, g]))
  const path: SkillGoal[] = [], seen = new Set<number>([goal.id])
  let parent = goal.parentGoalId == null ? undefined : byId.get(goal.parentGoalId)
  while (parent && !seen.has(parent.id)) {
    path.push(parent)
    seen.add(parent.id)
    parent = parent.parentGoalId == null ? undefined : byId.get(parent.parentGoalId)
  }
  return path.reverse()
}

export function countLabel(goal: SkillGoal) {
  return goal.countValue.toLocaleString() + ' of ' + goal.countTarget?.toLocaleString() + ' ' + goal.countUnit
}
export function logUnit(unit: string | null) {
  const known: Record<string, string> = { lessons: 'Log lesson', sessions: 'Log session', pages: 'Log page', days: 'Log day', chapters: 'Log chapter' }
  return unit && Object.hasOwn(known, unit) ? known[unit] : 'Add one'
}
