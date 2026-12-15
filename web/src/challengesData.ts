// Challenges shared between the Challenges page, Today's Chains strip and the
// evening check-in: one React Query cache, so a slip logged anywhere shows everywhere.
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { api, type Challenge } from './api'

export const CHALLENGES_KEY = ['challenges'] as const

export function useChallenges() {
  return useQuery({ queryKey: CHALLENGES_KEY, queryFn: api.challenges })
}

/** Writes that hand back the recomputed challenge: swap it into the shared cache. */
export function useChallengeCache() {
  const qc = useQueryClient()
  const put = (c: Challenge) => qc.setQueryData<Challenge[]>(CHALLENGES_KEY, list => {
    if (!list) return [c]
    return list.some(x => x.id === c.id) ? list.map(x => (x.id === c.id ? c : x)) : [c, ...list]
  })
  const drop = (id: number) => qc.setQueryData<Challenge[]>(CHALLENGES_KEY, list => (list ?? []).filter(x => x.id !== id))
  const refetch = () => qc.invalidateQueries({ queryKey: CHALLENGES_KEY })
  return { put, drop, refetch }
}

export const isRunning = (c: Challenge) => !c.archived && !c.isComplete
