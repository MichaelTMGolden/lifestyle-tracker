const PREFIX = 'pd:ghostie-draft:'

export type SuggestionChoice = 'send' | 'keep' | 'ignore'

/** A suggestion asks only when the compose box is empty. A typed draft stays put. */
export function suggestionChoice(draft: string, busy: boolean): SuggestionChoice {
  if (busy) return 'ignore'
  return draft.trim() ? 'keep' : 'send'
}

export function ghostieDraftScope(oweItemKey?: string, goalHabitId?: number) {
  if (oweItemKey) return 'owe:' + oweItemKey
  if (goalHabitId != null) return 'goal:' + goalHabitId
  return 'main'
}

export function readGhostieDraft(scope: string) {
  try { return sessionStorage.getItem(PREFIX + scope) ?? '' } catch { return '' }
}

export function writeGhostieDraft(scope: string, draft: string) {
  try {
    if (draft) sessionStorage.setItem(PREFIX + scope, draft)
    else sessionStorage.removeItem(PREFIX + scope)
  } catch { /* The unsent text stays in memory when storage is unavailable. */ }
}
