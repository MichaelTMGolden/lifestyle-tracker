import { useQuery } from '@tanstack/react-query'
import { get, send } from './api'
import {
  attentionLabel,
  filterOpenQuestions,
  flagKindLabel,
  formatQuestionAge,
  kindLabel,
  nextMondayIso,
  providerLabel,
  tomorrowIso,
  type FlagFeedbackKind,
  type QuestionAttention,
  type QuestionFocusFilter,
  type QuestionImportance,
  type QuestionKind,
  type QuestionProvider,
  type QuestionProviderFilter,
  type QuestionStatus,
} from './openQuestionHelpers'

export {
  attentionLabel,
  filterOpenQuestions,
  flagKindLabel,
  formatQuestionAge,
  kindLabel,
  nextMondayIso,
  providerLabel,
  tomorrowIso,
  type FlagFeedbackKind,
  type QuestionAttention,
  type QuestionFocusFilter,
  type QuestionImportance,
  type QuestionKind,
  type QuestionProvider,
  type QuestionProviderFilter,
  type QuestionStatus,
}

export type OpenQuestionItem = {
  promotedTodoId?: number | null
  updatedAt?: string
  id: number
  questionKey: string
  provider: QuestionProvider
  scope: 'work' | 'personal'
  kind: QuestionKind
  importance: QuestionImportance
  attentionType: QuestionAttention
  estimatedMinutes: number
  whyMine: string | null
  status: QuestionStatus
  channelName: string | null
  threadId: string | null
  senderName: string
  title: string
  summary: string
  quote: string | null
  sourceUrl: string | null
  priorityChannel: boolean
  askedAt: string
  lastActivityAt: string
  ownerAckAt: string | null
  ownerAckNote: string | null
  snoozedUntil: string | null
  resolvedAt: string | null
  resolutionReason: string | null
  replyUrl: string | null
  ageHours: number
}

export type OpenQuestionCounts = {
  totalActive: number
  open: number
  promisedFollowup: number
  snoozed: number
  reviewsAndAlerts: number
  byProvider: Record<string, number>
}

export type ProviderSyncStatus = {
  provider: QuestionProvider
  connected: boolean
  lastCheckedAt: string | null
  lastFullSweepAt: string | null
  watermarkUtc: string | null
  lastDeltaCount: number
  lastError: string | null
}

export type OpenQuestionScheduleInfo = {
  timeZone: string
  morningSweepLocal: string
  deltaCheckpointsLocal: string[]
  nextRunUtc: string
  nextIsFullSweep: boolean
}

export type OpenQuestionFeedbackItem = {
  id: number
  questionId: number | null
  kind: FlagFeedbackKind
  provider: string
  channelName: string | null
  senderName: string
  originalTitle: string
  patternSummary: string
  resolutionChannel: string | null
  active: boolean
  createdAt: string
}

export type OpenQuestionBundle = {
  items: OpenQuestionItem[]
  snoozedItems: OpenQuestionItem[]
  recentlyResolved: OpenQuestionItem[]
  learnedRules?: OpenQuestionFeedbackItem[]
  counts: OpenQuestionCounts
  providers: ProviderSyncStatus[]
  schedule: OpenQuestionScheduleInfo
  warnings: string[]
}

export type WhatsAppConnectionStatus = {
  configured: boolean
  reachable: boolean
  connected: boolean
  loggedIn: boolean
  account: string | null
  pushName: string | null
  pairingState: 'idle' | 'waiting_qr' | 'paired' | 'error' | 'offline'
  qrDataUrl: string | null
  pairCode: string | null
  bufferedCount: number
  lastMessageAt: string | null
  lastError: string | null
  hasIngestKey?: boolean
  ingestPath?: string
}

export const openQuestionsKey = ['open-questions-bundle'] as const
export const whatsAppStatusKey = ['whatsapp-connection-status'] as const

const noStore = { cache: 'no-store' } as const

export const openQuestionsApi = {
  bundle: (signal?: AbortSignal) => get<OpenQuestionBundle>('/api/open-questions', { ...noStore, signal }),
  sync: (fullSweep = false, providers?: QuestionProvider[]) =>
    send<OpenQuestionBundle>('POST', '/api/open-questions/sync', { fullSweep, providers }, noStore),
  triage: (id: number, body: { action: 'resolve' | 'dismiss' | 'snooze' | 'promised' | 'reopen' | 'todo'; snoozeUntil?: string | null; note?: string | null }) =>
    send<OpenQuestionItem>('POST', `/api/open-questions/${id}/triage`, body, noStore),
  promoteToday: (id: number, body: { requestId: string; expectedUpdatedAt?: string | null }) =>
    send<{ outcome: string; questionId: number; todoId: number | null; plannedFor: string | null; questionStatus: string | null }>(
      'POST', `/api/open-questions/${id}/promote-today`, body, noStore),
  undoPromote: (id: number, expectedTodoId?: number | null) =>
    send<{ outcome: string; questionId: number; todoId: number | null; plannedFor: string | null; questionStatus: string | null }>(
      'POST', `/api/open-questions/${id}/promote-today/undo${expectedTodoId != null ? '?expectedTodoId=' + expectedTodoId : ''}`, undefined, noStore),
  flag: (id: number, body: { kind: FlagFeedbackKind; resolutionChannel?: string | null; customRule?: string | null }) =>
    send<OpenQuestionItem>('POST', `/api/open-questions/${id}/flag`, body, noStore),
  deleteFeedback: (id: number) =>
    send<void>('DELETE', `/api/open-questions/feedback/${id}`, undefined, noStore),
  whatsAppStatus: (signal?: AbortSignal) =>
    get<WhatsAppConnectionStatus>('/api/connections/whatsapp', { ...noStore, signal }),
  whatsAppStartQr: () =>
    send<WhatsAppConnectionStatus>('POST', '/api/connections/whatsapp/pair', undefined, noStore),
  whatsAppPairPhone: (phone: string) =>
    send<WhatsAppConnectionStatus>('POST', '/api/connections/whatsapp/pair-phone', { phone }, noStore),
  whatsAppDisconnect: () =>
    send<WhatsAppConnectionStatus>('DELETE', '/api/connections/whatsapp', undefined, noStore),
  whatsAppCreateIngestKey: () =>
    send<{ key: string; path: string }>('POST', '/api/connections/whatsapp/ingest-key', undefined, noStore),
}

export function useOpenQuestions() {
  return useQuery({
    queryKey: openQuestionsKey,
    queryFn: ({ signal }) => openQuestionsApi.bundle(signal),
    staleTime: 30_000,
  })
}
