// Levels: XP, levels, titles and badges, all worked out from what is already
// logged and the skill goals reached (nothing extra is stored, so they can't drift from your history).
// No imports: the node tests load this file directly.

export type Practice = {
  name: string
  tracksTime: boolean
  cadence: string
  totalMinutes: number
  totalCompletions: number
  /** Longest run in the past year: days, or weeks for weekly habits. */
  bestStreak: number
}

export const isWorkPractice = (p: { name: string }) => p.name.trim().toLowerCase() === 'work'

export const FORGE_BONUS = { ironMark: 75, lockedTier: 150 } as const
export const BOSS_XP = { trial: 250, ordeal: 600, boss: 1500 } as const

/**
 * Forge XP for one personal habit (Work is strictly excluded from Sanctuary XP).
 * Timed sessions apply diminishing daily returns past 60 min/day to reward steady cadence over bingeing.
 */
export function xpFor(p: Practice): number {
  if (isWorkPractice(p)) return 0
  let work: number
  if (p.tracksTime) {
    const days = Math.max(1, p.totalCompletions || (p.totalMinutes > 0 ? 1 : 0))
    const avg = p.totalMinutes / days
    const dailyWeighted =
      Math.min(avg, 60) * 1.5
      + Math.max(0, Math.min(avg, 120) - 60) * 0.75
      + Math.max(0, avg - 120) * 0.35
    work = dailyWeighted * days + 12 * p.totalCompletions
  } else {
    work = 35 * p.totalCompletions
  }
  const run = p.cadence === 'weekly' ? 25 * p.bestStreak : 6 * p.bestStreak
  return Math.max(0, Math.round(work + run))
}

/** Bonus XP for unified Boss / Ordeal / Trial skill goals and ticked steps. */
export const GOAL_XP = BOSS_XP.trial
export const STEP_XP = 20
type GoalLike = { doneOn: string | null; tier?: string | null; steps: { doneOn: string | null }[] }
export const goalXp = (goals: GoalLike[]) =>
  goals.reduce((s, g) => {
    const payout = g.tier === 'boss' ? BOSS_XP.boss : g.tier === 'ordeal' ? BOSS_XP.ordeal : BOSS_XP.trial
    return s + (g.doneOn ? payout : 0) + STEP_XP * g.steps.filter(x => x.doneOn).length
  }, 0)

export const forgeBonusXp = (extras?: { ironMarksCount?: number; lockedTiersTotal?: number }) =>
  (extras?.ironMarksCount ?? 0) * FORGE_BONUS.ironMark + (extras?.lockedTiersTotal ?? 0) * FORGE_BONUS.lockedTier

/** XP for finishing challenges: only the finish pays, never the individual days. */
export const CHALLENGE_XP = { standard: 250, long: 600 } as const
type ChallengeLike = { mode: string; target: number; isComplete: boolean; archived?: boolean }
export const challengeXp = (challenges: ChallengeLike[]) =>
  challenges.reduce((s, c) => !c.isComplete || c.archived ? s
    : s + (c.mode === 'Daily' && c.target >= 60 ? CHALLENGE_XP.long : CHALLENGE_XP.standard), 0)

/** XP needed to reach `level` (level 1 is free): 50 × (level − 1)². */
export const xpForLevel = (level: number) => 50 * (level - 1) ** 2

export type Level = { level: number; xp: number; floor: number; next: number; fraction: number }

export function levelOf(xp: number): Level {
  const level = 1 + Math.floor(Math.sqrt(Math.max(0, xp) / 50))
  const floor = xpForLevel(level), next = xpForLevel(level + 1)
  return { level, xp, floor, next, fraction: (xp - floor) / (next - floor) }
}

const TITLES: [number, string][] = [
  [45, 'Legend'], [36, 'Grandmaster'], [28, 'Master'], [21, 'Virtuoso'],
  [15, 'Disciple'], [10, 'Adept'], [6, 'Acolyte'], [3, 'Novice'], [1, 'Initiate'],
]
export const titleFor = (level: number) => TITLES.find(([min]) => level >= min)![1]
/** The level the next title starts at, or null at the top. */
export const nextTitleAt = (level: number) => [...TITLES].reverse().find(([min]) => min > level)?.[0] ?? null

export type Badge = { id: string; name: string; detail: string; earned: boolean; progress: string }

/** Badges across all personal habits (Work excluded), earned or not, in display order. */
export function badges(habits: Practice[], goalsReached = 0): Badge[] {
  const personal = habits.filter(h => !isWorkPractice(h))
  const best = (f: (p: Practice) => number) => personal.reduce((m, p) => Math.max(m, f(p)), 0)
  const dayRun = best(p => p.cadence === 'weekly' ? 0 : p.bestStreak)
  const topHours = best(p => p.tracksTime ? p.totalMinutes / 60 : 0)
  const allHours = personal.reduce((s, p) => s + (p.tracksTime ? p.totalMinutes / 60 : 0), 0)
  const days = personal.reduce((s, p) => s + p.totalCompletions, 0)
  const broad = personal.filter(p => p.totalCompletions >= 10).length
  const b = (id: string, name: string, detail: string, have: number, need: number, unit: string): Badge =>
    ({ id, name, detail, earned: have >= need, progress: `${Math.min(Math.floor(have), need)} / ${need} ${unit}` })
  return [
    b('first-light', 'First Light', 'Log your first practice', days, 1, 'day'),
    b('seven-nights', 'Seven Nights', 'A 7-day run on any habit', dayRun, 7, 'days'),
    b('moon-cycle', 'Moon Cycle', 'A 30-day run on any habit', dayRun, 30, 'days'),
    b('centurion', 'Centurion', 'A 100-day run on any habit', dayRun, 100, 'days'),
    b('ten-hours', 'Ten Hours', '10 hours on one habit', topHours, 10, 'h'),
    b('hundred-hours', 'The Hundred', '100 hours on one habit', topHours, 100, 'h'),
    b('five-hundred', 'Five Hundred', '500 hours on one habit', topHours, 500, 'h'),
    b('thousand', 'The Thousand', '1,000 hours across everything', allHours, 1000, 'h'),
    b('polymath', 'Polymath', '10+ days on five different habits', broad, 5, 'habits'),
    b('devotion', 'Devotion', '365 practice days in all', days, 365, 'days'),
    b('first-summit', 'First Summit', 'Reach a skill goal', goalsReached, 1, 'goal'),
    b('ten-summits', 'Ten Summits', 'Reach 10 skill goals', goalsReached, 10, 'goals'),
  ]
}
