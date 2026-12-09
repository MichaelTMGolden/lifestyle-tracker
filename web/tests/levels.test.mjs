import test from 'node:test'
import assert from 'node:assert/strict'
import { badges, challengeXp, forgeBonusXp, goalXp, levelOf, nextTitleAt, titleFor, xpFor, xpForLevel } from '../src/pages/habits/levels.ts'

const timed = { name: 'Guitar', tracksTime: true, cadence: 'daily', totalMinutes: 600, totalCompletions: 20, bestStreak: 7 }

test('xp: timed habits reward consistent daily practice, exclude Work, and weigh streaks', () => {
  // 600m / 20 days = 30m/day <= 60m -> 30 * 1.5 * 20 = 900 + 20*12 (240) + 7*6 (42) = 1182
  assert.equal(xpFor(timed), 1182)
  assert.equal(xpFor({ ...timed, tracksTime: false }), 35 * 20 + 7 * 6)
  assert.equal(xpFor({ ...timed, cadence: 'weekly', bestStreak: 3 }), 900 + 240 + 75)
  assert.equal(xpFor({ ...timed, name: 'Work' }), 0)

  // Diminishing returns: 1 day x 120m earns less than 2 days x 60m
  const marathon = xpFor({ name: 'Guitar', tracksTime: true, cadence: 'daily', totalMinutes: 120, totalCompletions: 1, bestStreak: 1 })
  const steady = xpFor({ name: 'Guitar', tracksTime: true, cadence: 'daily', totalMinutes: 120, totalCompletions: 2, bestStreak: 2 })
  assert.ok(steady > marathon)
})

test('goalXp pays tiered rewards for trials, ordeals, and great bosses, plus forge bonuses', () => {
  const xp = goalXp([
    { doneOn: '2026-11-10', tier: 'trial', steps: [{ doneOn: '2026-11-08' }] },
    { doneOn: '2026-11-12', tier: 'ordeal', steps: [] },
    { doneOn: '2026-11-15', tier: 'boss', steps: [] },
  ])
  assert.equal(xp, 250 + 20 + 600 + 1500)
  assert.equal(forgeBonusXp({ ironMarksCount: 2, lockedTiersTotal: 3 }), 2 * 75 + 3 * 150)
})

test('challenges pay only when finished: 250, or 600 for chains of 60 days or more', () => {
  assert.equal(challengeXp([
    { mode: 'Daily', target: 30, isComplete: true },
    { mode: 'Daily', target: 90, isComplete: true },
    { mode: 'Quantity', target: 100, isComplete: true },
    { mode: 'Daily', target: 30, isComplete: false },
    { mode: 'Daily', target: 30, isComplete: true, archived: true },
  ]), 250 + 600 + 250)
})

test('levels follow 50 × (level − 1)² and report progress to the next', () => {
  assert.equal(xpForLevel(1), 0)
  assert.equal(xpForLevel(2), 50)
  assert.deepEqual(levelOf(0), { level: 1, xp: 0, floor: 0, next: 50, fraction: 0 })
  assert.equal(levelOf(49).level, 1)
  assert.equal(levelOf(50).level, 2)
  const l = levelOf(125)
  assert.equal(l.level, 2)
  assert.equal(l.fraction, 0.5)
})

test('titles change at their levels', () => {
  assert.equal(titleFor(1), 'Initiate')
  assert.equal(titleFor(9), 'Acolyte')
  assert.equal(titleFor(10), 'Adept')
  assert.equal(titleFor(60), 'Legend')
  assert.equal(nextTitleAt(10), 15)
  assert.equal(nextTitleAt(50), null)
})

test('badges read across personal habits (excluding Work) and show progress', () => {
  const list = badges([
    timed,
    { ...timed, name: 'Work', totalMinutes: 99999, totalCompletions: 500, bestStreak: 200 },
    { ...timed, name: 'Reading', tracksTime: false, totalMinutes: 0, bestStreak: 31 },
  ])
  const by = Object.fromEntries(list.map(b => [b.id, b]))
  assert.ok(by['first-light'].earned)
  assert.ok(by['moon-cycle'].earned)
  assert.ok(!by['centurion'].earned) // Work's 200-day streak excluded
  assert.ok(by['ten-hours'].earned)
  assert.ok(!by['hundred-hours'].earned)
  assert.equal(by['hundred-hours'].progress, '10 / 100 h')
  assert.equal(by['polymath'].progress, '2 / 5 habits')
})
