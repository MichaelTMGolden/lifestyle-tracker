// Each tap is reversible until confirmation. Group by stable habit ID, never by
// display order or name, and send additions rather than overwriting today's time.
export const increments = [5, 10, 30] as const
export const quickMinutes = [15, 30, 45, 60] as const
export const dayLimit = 24 * 60

export type Tap = { id: number; minutes: typeof increments[number] | typeof quickMinutes[number] } | { id: number; done: boolean }
export type Change = { id: number; minutes: number } | { id: number; done: boolean }

export function groupTaps(taps: readonly Tap[]) {
  const changes = new Map<number, Change>()
  for (const tap of taps) {
    const earlier = changes.get(tap.id)
    if ('minutes' in tap) {
      const prior = earlier && 'minutes' in earlier ? earlier.minutes : 0
      changes.set(tap.id, { id: tap.id, minutes: prior + tap.minutes })
    } else if (earlier) {
      // The second tick restores the initial state, so no write is needed.
      changes.delete(tap.id)
    } else {
      changes.set(tap.id, tap)
    }
  }
  return changes
}

export function confirmLabel(changes: Map<number, Change>) {
  let total = 0
  for (const change of changes.values()) {
    if ('done' in change) return changes.size === 1 ? 'Save change' : `Save ${changes.size} habits`
    total += change.minutes
  }
  return `Log ${total} min`
}

// Successful and offline-queued writes both leave the draft. Only rejected
// habits can be retried, otherwise retrying one can add another habit twice.
export async function saveDraft<T>(taps: readonly Tap[], write: (change: Change) => Promise<T>) {
  const changes = [...groupTaps(taps).values()]
  const results = await Promise.allSettled(changes.map(async change => write(change)))
  const failed = new Map<number, string>()
  const saved = new Map<number, T>()
  results.forEach((result, index) => {
    const id = changes[index].id
    if (result.status === 'fulfilled') saved.set(id, result.value)
    else failed.set(id, result.reason instanceof Error ? result.reason.message : String(result.reason))
  })
  return { saved, failed, remaining: taps.filter(t => failed.has(t.id)) }
}
