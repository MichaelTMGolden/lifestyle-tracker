import { get, send } from '../api'
import { notifySkillGoalsChanged, type GoalHorizon, type SkillGoal } from '../skillGoals'
import { SKILL_GOALS_KEY } from '../pages/habits/useSkillGoals'
import type { QueryClient } from '@tanstack/react-query'

export type FocusGoalDetails = {
  habitId: number
  habitName: string
  focusedGoal: SkillGoal | null
  alternatives: Pick<SkillGoal, 'id' | 'title' | 'placement'>[]
}

export type FocusGoalScope = { habitId: number; expectedFocusGoalId: number | null; nextStepId: number | null }
export type FocusGoalCommand =
  | { kind: 'step_done'; goalId: number; stepId: number; expectedTitle: string }
  | { kind: 'backlog_add'; title: string; horizon?: GoalHorizon }
  | { kind: 'switch_focus'; goalId: number; expectedTitle: string }

export const focusGoalKey = (habitId: number) => ['focus-goals', habitId] as const
export const focusGoalScope = (data: FocusGoalDetails): FocusGoalScope => ({
  habitId: data.habitId, expectedFocusGoalId: data.focusedGoal?.id ?? null,
  nextStepId: data.focusedGoal?.steps.find(s => !s.doneOn)?.id ?? null,
})
export const getFocusGoals = (id: number, signal: AbortSignal) =>
  get<FocusGoalDetails>(`/api/habits/${id}/focus-goals`, { cache: 'no-store', signal })
export const applyFocusGoal = (scope: FocusGoalScope, command: FocusGoalCommand, requestId: string) =>
  send<{ applied: boolean; message: string }>('POST', `/api/habits/${scope.habitId}/focus-goals/actions`,
    { expectedFocusGoalId: scope.expectedFocusGoalId, command, requestId }, { headers: { 'X-Dashboard-Action': '1' } })

export async function refreshFocusGoals(cache: QueryClient, habitId: number, changed = false) {
  if (changed) notifySkillGoalsChanged()
  await Promise.all([
    cache.invalidateQueries({ queryKey: focusGoalKey(habitId) }),
    cache.invalidateQueries({ queryKey: SKILL_GOALS_KEY }),
  ])
}
