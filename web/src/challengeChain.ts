// Don't-break-the-chain maths for Daily challenges, shared by the Challenges page,
// Today's strip and the evening check-in. No imports: the node tests load this file.
//
// "do" chains count a day when it is ticked. "avoid" chains count every past day
// as clean unless a slip was logged; today counts once confirmed clean, so an
// unlogged day never breaks a chain. Mirrors the server's ChallengeProgress.

export type BeadState = 'clean' | 'slip' | 'miss' | 'today' | 'future'
export type Bead = { date: string; state: BeadState }
export type ChainEntry = { date: string; isSlip?: boolean }
export type ChainSource = { kind?: string; mode?: string; target: number; startDate: string; entries: ChainEntry[] }
export type TodayState = 'pending' | 'clean' | 'slip'

export type Chain = {
  beads: Bead[]
  /** Consecutive counted days ending today (or yesterday while today is still open). */
  current: number
  best: number
  /** Days still needed to finish, today included while it is still open. */
  toGo: number
  today: TodayState
  finished: boolean
}

const parse = (key: string) => Date.parse(`${key}T12:00:00Z`)
export const addDays = (key: string, n: number) => new Date(parse(key) + n * 86_400_000).toISOString().slice(0, 10)
export const daysBetween = (from: string, to: string) => Math.round((parse(to) - parse(from)) / 86_400_000)

export const isAvoid = (c: { kind?: string; mode?: string }) => c.kind === 'avoid' && (c.mode ?? 'Daily') === 'Daily'

export function chainOf(c: ChainSource, today: string): Chain {
  const avoid = isAvoid(c)
  const slips = new Set(c.entries.filter(e => e.isSlip).map(e => e.date))
  const ticks = new Set(c.entries.filter(e => !e.isSlip).map(e => e.date))
  const start = c.startDate > today ? today : c.startDate
  const beads: Bead[] = []

  for (let d = start; d < today; d = addDays(d, 1))
    beads.push({ date: d, state: avoid ? (slips.has(d) ? 'slip' : 'clean') : (ticks.has(d) ? 'clean' : 'miss') })

  const todayState: TodayState = avoid
    ? (slips.has(today) ? 'slip' : ticks.has(today) ? 'clean' : 'pending')
    : (ticks.has(today) ? 'clean' : 'pending')
  beads.push({ date: today, state: todayState === 'pending' ? 'today' : todayState })

  // Runs: an open today neither extends nor breaks one.
  let best = 0, run = 0
  for (const b of beads) {
    if (b.state === 'clean') { run++; best = Math.max(best, run) }
    else if (b.state !== 'today') run = 0
  }
  let i = beads.length - 1
  if (beads[i].state === 'today') i--
  let current = 0
  while (i >= 0 && beads[i].state === 'clean') { current++; i-- }

  const finished = best >= c.target
  // Assume an open today goes well: the finish line sits that many days ahead.
  const throughToday = todayState === 'slip' ? 0 : todayState === 'clean' ? current : current + 1
  const afterToday = finished ? 0 : Math.max(0, c.target - throughToday)
  for (let n = 1; n <= afterToday; n++) beads.push({ date: addDays(today, n), state: 'future' })

  const toGo = finished ? 0 : todayState === 'slip' ? c.target : Math.max(0, c.target - current)
  return { beads, current, best, toGo, today: todayState, finished }
}

/** Grid columns for the bead chain: weeks for short chains, tens for long ones. */
export const chainColumns = (target: number) => (target <= 21 ? 7 : 10)

/** "Today", "Yesterday", or a short date ("Wed 2 Dec") for a YYYY-MM-DD key. */
export function dayName(key: string, today: string) {
  const diff = daysBetween(key, today)
  if (diff === 0) return 'Today'
  if (diff === 1) return 'Yesterday'
  return new Date(`${key}T12:00:00`).toLocaleDateString(undefined, { weekday: 'short', day: 'numeric', month: 'short' })
}
