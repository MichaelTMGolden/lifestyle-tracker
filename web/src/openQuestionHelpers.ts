export type QuestionProvider = 'slack' | 'work_gmail' | 'personal_gmail' | 'whatsapp'
export type QuestionKind = 'question' | 'decision' | 'review' | 'alert' | 'action'
export type QuestionImportance = 'critical' | 'high' | 'normal' | 'low'
export type QuestionAttention = 'reply' | 'investigate' | 'decision' | 'review'
export type QuestionStatus = 'open' | 'promised_followup' | 'snoozed' | 'answered' | 'dismissed'
export type QuestionProviderFilter = 'all' | QuestionProvider
export type QuestionFocusFilter = 'all' | 'promised' | 'reviews_alerts' | 'aging'
export type FlagFeedbackKind = 'answered_elsewhere' | 'not_for_me' | 'fyi_or_forward' | 'handled_by_other' | 'custom_rule'

export function flagKindLabel(kind: FlagFeedbackKind | string): string {
  switch (kind) {
    case 'answered_elsewhere': return 'Answered elsewhere'
    case 'not_for_me': return 'Not directed at me'
    case 'fyi_or_forward': return 'FYI / Forwarded'
    case 'handled_by_other': return 'Teammate / Agent owns'
    case 'custom_rule': return 'Standing rule'
    default: return kind
  }
}

export function attentionLabel(attention: QuestionAttention | string): string {
  switch (attention) {
    case 'investigate': return 'Needs investigation'
    case 'decision': return 'Decision needed'
    case 'review': return 'PR Review'
    default: return 'Needs reply'
  }
}

export type FilterableQuestion = {
  provider: QuestionProvider
  kind: QuestionKind
  status: QuestionStatus
  ageHours: number
}

export function providerLabel(provider: QuestionProvider | string): string {
  switch (provider) {
    case 'slack': return 'Slack'
    case 'work_gmail': return 'Work Email'
    case 'personal_gmail': return 'Personal Email'
    case 'whatsapp': return 'WhatsApp'
    default: return provider
  }
}

export function kindLabel(kind: QuestionKind | string): string {
  switch (kind) {
    case 'decision': return 'Decision'
    case 'review': return 'PR Review'
    case 'alert': return 'Alert / Stability'
    case 'action': return 'Request'
    default: return 'Question'
  }
}

export function formatQuestionAge(ageHours: number): string {
  if (!Number.isFinite(ageHours) || ageHours < 1) return 'just now'
  if (ageHours < 24) return `${Math.round(ageHours)}h`
  const days = Math.floor(ageHours / 24)
  return `${days}d`
}

export function nextMondayIso(fromIsoDate: string): string {
  const d = new Date(fromIsoDate + 'T12:00:00Z')
  const day = d.getUTCDay()
  const delta = day === 0 ? 1 : 8 - day
  d.setUTCDate(d.getUTCDate() + delta)
  return d.toISOString().slice(0, 10)
}

export function tomorrowIso(fromIsoDate: string): string {
  const d = new Date(fromIsoDate + 'T12:00:00Z')
  d.setUTCDate(d.getUTCDate() + 1)
  return d.toISOString().slice(0, 10)
}

export function filterOpenQuestions<T extends FilterableQuestion>(
  items: T[],
  providerFilter: QuestionProviderFilter,
  focusFilter: QuestionFocusFilter,
): T[] {
  return items.filter(item => {
    if (providerFilter !== 'all' && item.provider !== providerFilter) return false
    if (focusFilter === 'promised' && item.status !== 'promised_followup') return false
    if (focusFilter === 'reviews_alerts' && item.kind !== 'review' && item.kind !== 'alert') return false
    if (focusFilter === 'aging' && item.ageHours < 24) return false
    return true
  })
}
