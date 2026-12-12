import { useEffect } from 'react'
import { useQuery } from '@tanstack/react-query'
import { workBriefApi, workResultKey } from '../../workBrief'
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
