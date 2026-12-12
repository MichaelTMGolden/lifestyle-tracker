import { useEffect } from 'react'
import { useMutation, useMutationState, useQueryClient, useQuery } from '@tanstack/react-query'
import type { ApiError } from '../../api'
import { useToast } from '../../ui/hooks'
import { oweDetailKey, workBriefApi, workResultKey, type BriefItem, type WorkBrief } from '../../workBrief'
import { withoutDoneItem } from './briefQuestions'
import { nextBriefRead } from './briefDates'

// Today and the full brief read the same saved result, including new agent handoffs.
export function useWorkBrief() {
  const brief = useQuery({ queryKey: workResultKey, queryFn: ({ signal }) => workBriefApi.latest(signal),
    refetchOnMount: 'always', refetchOnWindowFocus: 'always', refetchInterval: query => nextBriefRead(query.state.data?.refreshedAt),
    retry: false, gcTime: 30 * 60_000, networkMode: 'always' })
  const revision = useQuery({ queryKey: ['work-brief-agent-log-revision'], queryFn: ({ signal }) => workBriefApi.agentLogRevision(signal),
    refetchInterval: 60_000, refetchIntervalInBackground: false, refetchOnWindowFocus: false, retry: false })
  const savedRevision = brief.data?.agentLogRevision ?? 0
  const { isFetched, refetch } = brief
  useEffect(() => {
    if (isFetched && (revision.data ?? 0) > savedRevision) void refetch({ cancelRefetch: false })
  }, [isFetched, revision.data, revision.dataUpdatedAt, savedRevision, refetch])
  return brief
}

export const tickMutationKey = ['work-brief-completion']

type TickAction = { item: Pick<BriefItem, 'key' | 'title'>; followingUp: boolean; owe: boolean }

// Today, Plan and the full brief share tick state, cache updates and Undo.
export function useBriefCompletion() {
  const cache = useQueryClient()
  const toast = useToast()
  const undo = useMutation({
    mutationKey: [...tickMutationKey, 'undo'],
    mutationFn: workBriefApi.undoItemDone,
    retry: false, networkMode: 'always',
    onSuccess: (_result, key) => Promise.all([
      cache.invalidateQueries({ queryKey: workResultKey }),
      cache.invalidateQueries({ queryKey: oweDetailKey(key) }),
      cache.invalidateQueries({ queryKey: ['day-plan'] }),
    ]),
    onError: () => toast.show({ message: 'Couldn’t undo that tick. Refresh the brief to check its status.', tone: 'error' }),
  })
  const completion = useMutation({
    mutationKey: tickMutationKey,
    mutationFn: ({ item, owe }: TickAction) => owe ? workBriefApi.markHandled(item.key) : workBriefApi.markItemDone(item.key),
    retry: false, networkMode: 'always',
    onSuccess: async (_result, { item, followingUp }) => {
      await cache.cancelQueries({ queryKey: workResultKey })
      cache.setQueryData<WorkBrief | null>(workResultKey, old => withoutDoneItem(old, item.key))
      void cache.invalidateQueries({ queryKey: oweDetailKey(item.key) })
      void cache.invalidateQueries({ queryKey: ['day-plan'] })
      toast.show({ message: `${followingUp ? 'Followed up' : 'Done'} · ${item.title}`,
        action: { label: 'Undo', onClick: () => undo.mutate(item.key) } })
    },
    onError: error => {
      if ((error as Partial<ApiError>).status === 404) void cache.invalidateQueries({ queryKey: workResultKey })
      toast.show({ message: error.message || 'Couldn’t save that tick. Try again.', tone: 'error' })
    },
  })
  const pending = useMutationState({ filters: { mutationKey: tickMutationKey, exact: true, status: 'pending' },
    select: mutation => (mutation.state.variables as TickAction).item.key })
  const complete = (item: TickAction['item'], followingUp = false, owe = true) => {
    if (!pending.includes(item.key)) completion.mutate({ item, followingUp, owe })
  }
  return { complete, pending, completeOwed: (key: string, title: string) => complete({ key, title }) }
}
