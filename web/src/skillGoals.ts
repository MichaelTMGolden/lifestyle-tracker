// Skill goals: something to work toward on a habit with no deadline ("learn the
// solo", "finish the song"), with optional steps.
import { get, send } from './api'
import { newRequestId } from './offline/habitSync'

export type SkillGoalStep = { id: number; title: string; doneOn: string | null }
export type GoalHorizon = 'short' | 'medium' | 'long'
export type GoalTier = 'trial' | 'ordeal' | 'great-boss'
export type GoalPlacement = 'focus' | 'next' | 'backlog' | 'done'
export type OpenPlacement = Exclude<GoalPlacement, 'done'>
export type GoalPlan = {
  horizon: GoalHorizon; tier: GoalTier; placement: GoalPlacement
  parentGoalId: number | null; challengeId: number | null; countTarget: number | null; countUnit: string | null
}
export type SkillGoal = {
  id: number; habitId: number; title: string; note: string | null
  createdOn: string; doneOn: string | null; steps: SkillGoalStep[]
  countValue: number; rewardXp: number; investedMinutes: number
} & GoalPlan
type GoalInput = { title: string; note: string | null; habitId?: number } & Partial<GoalPlan>
export const SKILL_GOALS_CHANGED = 'pd:skill-goals-changed'

async function write<T>(method: string, url: string, body?: unknown) {
  const result = await send<T>(method, url, body)
  // Invalidate other dashboard tabs only after the server commits the write.
  try { localStorage.setItem(SKILL_GOALS_CHANGED, newRequestId()) } catch { /* storage unavailable */ }
  return result
}

export const skillGoalsApi = {
  list: () => get<SkillGoal[]>('/api/skill-goals'),
  create: (body: GoalInput & { habitId: number; steps: string[] }) => write<SkillGoal>('POST', '/api/skill-goals', body),
  edit: (id: number, body: GoalInput) => write<SkillGoal>('PUT', `/api/skill-goals/${id}`, body),
  setPlacement: (id: number, placement: OpenPlacement) => write<SkillGoal>('PUT', `/api/skill-goals/${id}/placement`, { placement }),
  setCount: (id: number, value: number, expectedValue: number) => write<SkillGoal>('PUT', `/api/skill-goals/${id}/count`, { value, expectedValue, requestId: newRequestId() }),
  setDone: (id: number, done: boolean) => write<SkillGoal>('PUT', `/api/skill-goals/${id}/done`, { done }),
  remove: (id: number) => write<void>('DELETE', `/api/skill-goals/${id}`),
  addStep: (id: number, title: string) => write<SkillGoal>('POST', `/api/skill-goals/${id}/steps`, { title }),
  editStep: (id: number, stepId: number, body: { title?: string; done?: boolean }) => write<SkillGoal>('PUT', `/api/skill-goals/${id}/steps/${stepId}`, body),
  removeStep: (id: number, stepId: number) => write<SkillGoal>('DELETE', `/api/skill-goals/${id}/steps/${stepId}`),
}

export const MAX_TITLE = 120
export const MAX_NOTE = 500
export const MAX_STEPS = 30

/** Steps done and in all. */
export const stepCount = (g: SkillGoal) => ({ done: g.steps.filter(s => s.doneOn).length, total: g.steps.length })

/** Open goals oldest first (the one set first leads), then reached ones newest first. */
export function sortGoals(goals: SkillGoal[]) {
  const open = goals.filter(g => !g.doneOn).sort((a, b) => a.createdOn.localeCompare(b.createdOn) || a.id - b.id)
  const reached = goals.filter(g => g.doneOn).sort((a, b) => b.doneOn!.localeCompare(a.doneOn!) || b.id - a.id)
  return { open, reached }
}
