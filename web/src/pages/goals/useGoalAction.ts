import { useMutation, useQueryClient } from '@tanstack/react-query'
import type { SkillGoal } from '../../skillGoals'
import { SKILL_GOALS_KEY } from '../habits/useSkillGoals'

/** One shared list powers Goals, Habits, Focus and levels. A focus switch can update two goals. */
export function useGoalAction() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (operation: () => Promise<SkillGoal>) => operation(),
    onSuccess: saved => {
      queryClient.setQueryData<SkillGoal[]>(SKILL_GOALS_KEY, goals => {
        if (!goals) return goals
        const rows = goals.map(goal => {
          if (goal.id === saved.id) return saved
          if (saved.placement === 'focus' && saved.habitId === goal.habitId && goal.placement === 'focus')
            return { ...goal, placement: 'next' as const }
          return goal
        })
        return rows.some(g => g.id === saved.id) ? rows : [...rows, saved]
      })
    },
    // Also refresh stale counts if a concurrent edit was rejected.
    onSettled: () => queryClient.invalidateQueries({ queryKey: SKILL_GOALS_KEY }),
    retry: false,
  })
}
