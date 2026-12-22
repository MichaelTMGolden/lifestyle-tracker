import test from 'node:test'
import assert from 'node:assert/strict'
import { eligibleFollowUps, formatMinutes, formatPercent, hourPin, skillPin, taskContext, todayTaskRows } from '../src/contrast/present.ts'

test('minute labels stay in hours and leftover minutes', () => {
  assert.equal(formatMinutes(0), '0 min')
  assert.equal(formatMinutes(59), '59 min')
  assert.equal(formatMinutes(60), '1h')
  assert.equal(formatMinutes(7470), '124h 30m')
  assert.equal(formatMinutes(30000), '500h')
})

test('percentages use one decimal and cap the shown value at 100', () => {
  assert.equal(formatPercent(1, 0), '')
  assert.equal(formatPercent(50, 200), '25')
  assert.equal(formatPercent(1, 3), '33.3')
  assert.equal(formatPercent(300, 100), '100')
})

test('today tasks are the ones planned for this day, plus daily checks', () => {
  const rows = todayTaskRows([
    { id: 1, title: 'Today', completedAt: null, plannedFor: '2026-12-21', dueAt: '2026-12-21', priority: 1, scope: 'work' },
    { id: 2, title: 'Later', completedAt: null, plannedFor: '2026-12-22', dueAt: null, priority: 2 },
    { id: 3, title: 'Inbox', completedAt: null, plannedFor: null, dueAt: null, priority: 2 },
  ], [
    { id: 9, title: 'Check', done: false, scope: 'personal' },
  ], '2026-12-21')
  assert.deepEqual(rows.map(row => row.title), ['Check', 'Today'])
  assert.equal(taskContext(rows[1], '2026-12-21'), 'Work · Due today')
  assert.equal(taskContext(rows[0], '2026-12-21'), 'Personal')
})

test('follow-ups stay open slack or gmail items that are not snoozed ahead', () => {
  const items = [
    { id: 1, status: 'open', provider: 'slack', snoozedUntil: null },
    { id: 2, status: 'open', provider: 'work_gmail', snoozedUntil: '2026-12-21' },
    { id: 3, status: 'open', provider: 'personal_gmail', snoozedUntil: '2026-12-22' },
    { id: 4, status: 'open', provider: 'whatsapp', snoozedUntil: null },
    { id: 5, status: 'resolved', provider: 'slack', snoozedUntil: null },
  ]
  assert.deepEqual(eligibleFollowUps(items, '2026-12-21').map(item => item.id), [1, 2])
})

const hour = {
  id: 4, name: 'Practice', targetMinutes: 30000, accumulatedMinutes: 7470, weeklyMinutes: 56,
  remainingMinutes: 22530, archived: false, pinned: true, setupPending: false, state: 'active',
}

test('hour pins use the stored minutes and stay off the home list when hidden', () => {
  const pin = hourPin(hour)
  assert.equal(pin?.valueLabel, '124h 30m / 500h')
  assert.equal(pin?.context, '+56 min in 7 days')
  assert.equal(pin?.href, '/goals/hours/4')
  assert.equal(hourPin({ ...hour, pinned: false }), null)
  assert.equal(hourPin({ ...hour, archived: true }), null)
  assert.equal(hourPin({ ...hour, setupPending: true }), null)
})

test('only the skill goal placed in focus is pinned', () => {
  const goal = {
    id: 8, title: 'Scales', placement: 'focus', doneOn: null, countTarget: null, countValue: 0,
    countUnit: null, steps: [{ title: 'Warm up', doneOn: null }], horizon: 'short', note: null,
  }
  assert.equal(skillPin(goal, 'Piano')?.context, 'Next · Warm up')
  assert.equal(skillPin({ ...goal, placement: 'next' }, 'Piano'), null)
  assert.equal(skillPin({ ...goal, doneOn: '2026-12-21' }, 'Piano'), null)
})
