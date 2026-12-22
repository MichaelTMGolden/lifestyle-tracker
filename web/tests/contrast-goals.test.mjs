import test from 'node:test'
import assert from 'node:assert/strict'
import { hourGoalInput, hourTargetField, hourTargetMinutes } from '../src/pages/goals/hourGoalInput.ts'

test('both layouts keep exact targets on edit, including fractions of an hour', () => {
  for (const n of [1, 29, 30, 59, 60, 75, 95, 119, 29999, 30000, 30001, 2147483647]) {
    assert.equal(hourTargetMinutes(hourTargetField({ targetMinutes: n })), n)
  }
  assert.equal(hourTargetField({ setupPending: true, targetMinutes: 0 }), '')
  for (const value of ['', ' ', '-2', '0', 'NaN', 'Infinity', '1e100', '0.001']) {
    assert.equal(hourTargetMinutes(value), 0)
  }
})

test('the write retains nullable metadata and compares original sources independently of progress', () => {
  const original = {
    name: 'Practice', targetMinutes: 95, countAllTime: true, startDate: '2026-10-10', targetDate: null,
    colorHex: null, archived: false, setupPending: false,
  }
  const goal = { ...original, pinned: true, accumulatedMinutes: 53, sources: [{ habitId: 8 }, { habitId: 9 }] }
  const updated = hourGoalInput(goal, {
    name: 'Perform', targetMinutes: 103, sourceHabitIds: [9, 10], countAllTime: true,
    startDate: original.startDate, targetDate: null,
  })
  assert.deepEqual(updated.expected, { ...original, sourceHabitIds: [8, 9] })
  assert.deepEqual(updated.sourceHabitIds, [9, 10])
  assert.equal(updated.targetMinutes, 103)
  assert.equal(updated.colorHex, null)
})
