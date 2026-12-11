import type { FeedbackContext, FeedbackInput, WorkFeedback } from '../../workBrief'

export function feedbackDraft(context: FeedbackContext, note?: WorkFeedback | null): FeedbackInput {
  if (note) {
    const { scope, target, day, itemKey, text } = note
    return { scope, target, day, itemKey, text }
  }
  return { scope: 'once', target: context.item ? 'item' : 'brief', day: context.day,
    itemKey: context.item?.key ?? null, text: '' }
}
