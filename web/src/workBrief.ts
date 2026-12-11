import { get, send } from './api'
import { useQuery } from '@tanstack/react-query'

export type WorkSource = 'gmail' | 'calendar' | 'slack'
export const workSources: WorkSource[] = ['gmail', 'calendar', 'slack']
export const workTrackers = ['github', 'jira'] as const
export const workSourceNames = { gmail: 'Work Gmail', calendar: 'Work calendar', slack: 'Slack', github: 'GitHub', jira: 'Jira' }
type WorkTrackerSetup = Partial<Record<typeof workTrackers[number], boolean>>
export type WorkConnections = Partial<Record<WorkSource, { configured: boolean; connected: boolean; viaPersonalAccount?: boolean }>>
export type BriefItem = { key: string; title: string; reason: string; sources: { label: string; url: string }[] }
export type WorkBrief = { day: string; first: BriefItem | null; owe: BriefItem[]; waiting: BriefItem[]; inProgress?: BriefItem[]; warnings: string[]; calendarEventCount?: number | null }
export type WorkFeedback = {
  id: number
  scope: 'once' | 'ongoing'
  target: 'brief' | 'item' | 'assistant'
  itemKey: string | null
  text: string
  day: string
}
export type FeedbackInput = Omit<WorkFeedback, 'id' | 'day'> & { day?: string }
export type FeedbackContext = { item?: BriefItem; day?: string }
export type OpenFeedback = (context?: FeedbackContext) => void

const base = '/api/work-brief'
const workRead = { cache: 'no-store' } as const
const workWrite = { ...workRead, headers: { 'X-Work-Brief': '1' } }
export const workSetupKey = ['work-brief-setup'] as const
export const workFeedbackKey = ['work-brief-feedback'] as const
export const workResultKey = ['work-brief-result'] as const
export const workBriefApi = {
  async setup() {
    const [connections, status] = await Promise.all([
      get<WorkConnections>(base + '/connections', workRead),
      get<{ assistantConfigured?: boolean; trackerSetup?: WorkTrackerSetup }>(base + '/status', workRead),
    ])
    return { connections, ...status }
  },
  connect: (source: WorkSource) => send<{ url: string }>('POST', base + '/connections/' + source + '/start', undefined, workWrite),
  disconnect: (source: WorkSource) => send<void>('DELETE', base + '/connections/' + source, undefined, workWrite),
  generate: () => send<WorkBrief>('POST', base + '/generate', undefined, workWrite),
  feedback: () => get<WorkFeedback[]>(base + '/feedback', workRead),
  saveFeedback: (id: number | null, input: FeedbackInput) => id == null
    ? send<unknown>('POST', base + '/feedback', input, workWrite)
    : send<unknown>('PUT', base + '/feedback/' + id, input, workWrite),
  forgetFeedback: (id: number) => send<void>('DELETE', base + '/feedback/' + id, undefined, workWrite),
}

export function useWorkSetup() {
  return useQuery({ queryKey: workSetupKey, queryFn: workBriefApi.setup, staleTime: 0, retry: false, networkMode: 'always' })
}
