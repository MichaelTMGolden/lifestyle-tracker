import type { WorkPromise } from '../workBrief'

export function trackedSuggestion(title: string, promises: WorkPromise[]) {
  const normalize = (text: string) => text.trim().replace(/\s+/g, ' ').toUpperCase()
  const matches = promises.filter(p => normalize(p.title) === normalize(title))
  return matches.find(p => !p.completedAt) ?? matches[0]
}

export function acceptsSuggestedPromise(text: string) {
  return /^(?:please\s+)?track\s+(?:it|this promise)[.!]?$/i.test(text.trim())
}
