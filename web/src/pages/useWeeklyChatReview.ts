import { useQuery } from '@tanstack/react-query'
import { get } from '../api'
import { nextReviewRead, type ReviewState, type Summary } from './weeklyChatReview'

// The daily brief only reads availability and counts. Findings stay on the private audit page.
export function useWeeklyChatReview<T extends 'full' | 'summary'>(mode: T) {
  const url = '/api/assistant/weekly-review' + (mode === 'summary' ? '?summary=true' : '')
  return useQuery({
    queryKey: ['chat-review', mode],
    queryFn: ({ signal }) => get<T extends 'summary' ? Summary : ReviewState>(url, { cache: 'no-store', signal }),
    retry: false, gcTime: 0, networkMode: 'always', refetchOnWindowFocus: 'always',
    refetchInterval: query => nextReviewRead(query.state.data),
  })
}
