import { get, send } from './api'
import { useQuery } from '@tanstack/react-query'

export type WorkSource = 'gmail' | 'calendar' | 'slack'
export type ConnectionSource = WorkSource | 'personal-gmail'
export const workSources: WorkSource[] = ['gmail', 'calendar', 'slack']
export const workTrackers = ['github', 'jira'] as const
export const workSourceNames = { gmail: 'Work Gmail', calendar: 'Work calendar', slack: 'Slack', github: 'GitHub', jira: 'Jira' }
type WorkTrackerSetup = Partial<Record<typeof workTrackers[number], boolean>>
export type WorkConnections = Partial<Record<ConnectionSource, { configured: boolean; connected: boolean; viaPersonalAccount?: boolean }>>
export type BriefItem = {
  key: string; title: string; reason: string; sources: { label: string; url: string }[]
  requestedBy?: string | null
  isTrackedQuestion?: boolean; askedAt?: string | null
  agentLog?: { agent: string; ticket: string | null; at: string; note?: string | null; actor?: string | null } | null
}
export type WorkPromise = {
  id: string; itemKey: string; title: string; sourceTitle: string; createdAt: string; completedAt: string | null
}
export type TrackedLink = { id: string; title: string; url: string; createdAt: string }
export type OweDetail = {
  key: string; title: string; reason: string; sources: BriefItem['sources']
  requestedBy: string | null; askedAt: string | null; briefCheckedAt: string | null; checkNote: string | null
  status: 'open' | 'handled' | 'answered' | 'off_brief'; reply: { at: string; url: string } | null
  promises: WorkPromise[]
}
export type PersonalBrief = {
  calendar: { title: string; startsAt: string; endsAt: string; allDay: boolean }[]
  todos: { title: string; date: string; kind: 'due' | 'planned' | 'checklist' }[]
  goals: { title: string; habit: string; habitId: number }[]
  activity: { habit: string; habitId: number; date: string; minutes: number; completed: boolean }[]
  calendarSyncedAt: string | null
  calendarNotice: string | null
  truncated: string[]
}
export type BriefWorkCalendar = {
  checkedAt: string | null; isPartial: boolean; isStale: boolean
  meetings: { title: string; startsAt: string; tentative: boolean }[]
}
export type WorkBrief = {
  day: string; first: BriefItem | null; owe: BriefItem[]; waiting: BriefItem[]; inProgress?: BriefItem[]
  warnings: string[]; calendarEventCount?: number | null; personal?: PersonalBrief | null
  refreshedAt?: string | null; workRefreshedAt?: string | null
  workCalendar?: BriefWorkCalendar | null
  questionScan?: Record<string, number> | null
  agentFinished?: BriefItem[]; agentLogRevision?: number; promises?: WorkPromise[]
  trackedLinks?: TrackedLink[]
}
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

const base = '/api/work-brief'
const workRead = { cache: 'no-store' } as const
const workWrite = { ...workRead, headers: { 'X-Work-Brief': '1' } }
export const workSetupKey = ['work-brief-setup'] as const
export const workFeedbackKey = ['work-brief-feedback'] as const
export const workResultKey = ['work-brief-result'] as const
export const oweDetailKey = (key: string) => ['work-brief-owe-detail', key] as const
const owePath = (key: string) => base + '/owe/' + encodeURIComponent(key)
export const workBriefApi = {
  async setup() {
    const [connections, status] = await Promise.all([
      get<WorkConnections>(base + '/connections', workRead),
      get<{ assistantConfigured?: boolean; trackerSetup?: WorkTrackerSetup }>(base + '/status', workRead),
    ])
    return { connections, ...status }
  },
  connect: (source: ConnectionSource) => send<{ url: string }>('POST', base + '/connections/' + source + '/start', undefined, workWrite),
  disconnect: (source: ConnectionSource) => send<void>('DELETE', base + '/connections/' + source, undefined, workWrite),
  latest: (signal?: AbortSignal) => get<WorkBrief | null>(base + '/latest', { ...workRead, signal }),
  agentLogRevision: (signal?: AbortSignal) => get<number>(base + '/agent-log/revision', { ...workRead, signal }),
  generate: () => send<WorkBrief>('POST', base + '/generate', undefined, workWrite),
  markItemDone: (key: string) => send<void>('POST', base + '/items/' + encodeURIComponent(key) + '/done', undefined, workWrite),
  oweDetail: (key: string, signal?: AbortSignal) => get<OweDetail>(owePath(key), { ...workRead, signal }),
  markHandled: (key: string) => send<void>('POST', owePath(key) + '/handled', undefined, workWrite),
  trackPromise: (key: string, title: string, requestId: string) =>
    send<WorkPromise>('POST', owePath(key) + '/promises', { title, requestId }, workWrite),
  finishPromise: (id: string) => send<void>('POST', base + '/promises/' + encodeURIComponent(id) + '/done', undefined, workWrite),
  finishTrackedLink: (id: string) => send<void>('POST', base + '/tracked-links/' + encodeURIComponent(id) + '/done', undefined, workWrite),
  undoItemDone: (key: string) => send<void>('DELETE', base + '/items/' + encodeURIComponent(key) + '/done', undefined, workWrite),
  feedback: () => get<WorkFeedback[]>(base + '/feedback', workRead),
  saveFeedback: (id: number | null, input: FeedbackInput) => id == null
    ? send<unknown>('POST', base + '/feedback', input, workWrite)
    : send<unknown>('PUT', base + '/feedback/' + id, input, workWrite),
  forgetFeedback: (id: number) => send<void>('DELETE', base + '/feedback/' + id, undefined, workWrite),
}

export function useWorkSetup() {
  return useQuery({ queryKey: workSetupKey, queryFn: workBriefApi.setup, staleTime: 0, retry: false, networkMode: 'always' })
}
