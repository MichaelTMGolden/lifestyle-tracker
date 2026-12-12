import test from 'node:test'
import assert from 'node:assert/strict'
import { todaySuggestions } from '../src/pages/today/suggestions.ts'

const now = new Date(2026, 6, 14, 11)
const at = minutes => new Date(now.getTime() + minutes * 60_000).toISOString()
const meeting = minutes => ({ title: 'Review', startsAt: at(minutes) })
const event = (start, end) => ({ ...meeting(start), endsAt: at(end), allDay: false })
const data = (...events) => ({ schedule: { events } })
const practice = { id: 1, tracksTime: true, doneToday: false }
const check = { id: 2, tracksTime: false, doneToday: false }
const done = { id: 3, tracksTime: true, doneToday: true }

test('offers unfinished timed focus habits, active goals first, preserving order for cycling', () => {
  const focus = [practice, check, done, { ...practice, id: 4 }, { ...practice, id: 5 }]
  const active = { habitId: 5, placement: 'focus', doneOn: null }
  const goals = [active, { ...active, habitId: 1, placement: 'next' }, { ...active, habitId: 4, doneOn: '2026-07-13' }]
  const result = todaySuggestions(data(), focus, goals, now)
  assert.equal(result.state, 'ready')
  assert.deepEqual(result.options.map(o => o.habit.id), [5, 1, 4])
  assert.deepEqual(result.options.map(o => o.goal), [active, null, null])
  assert.equal(result.options[0].minutes, 25)
  assert.equal(result.minutesUntil, null)
})

test('light days, no timed habits and completed practice have distinct resting states', () => {
  const next = event(10, 30)
  for (const [mode, focus, state] of [
    ['travel', [practice], 'light'], ['sick', [practice], 'light'], ['light', [practice], 'light'],
    [null, [check], 'empty'], [null, [done, check], 'done'],
  ]) {
    const result = todaySuggestions({ ...data(next), lightDayMode: mode }, focus, [], now)
    assert.deepEqual(result, { state, nextEvent: next, minutesUntil: 10, options: [] })
  }
})

test('the earliest timed appointment today wins across calendars, without inventing work meeting ends', () => {
  const first = meeting(15)
  const later = event(30, 60)
  const bundle = data({ ...event(5, 65), allDay: true }, event(-20, 0), event(60, 90), later)
  const view = (...work) => todaySuggestions(bundle, [practice], [], now, work)
  assert.equal(view(meeting(50), first).nextEvent, first)
  assert.equal(view(first).minutesUntil, 15)
  assert.equal(view(meeting(-2), meeting(0)).nextEvent, later)
  assert.equal(view(meeting(-2)).state, 'ready')
  assert.equal(todaySuggestions(data(), [], [], now, [meeting(1440)]).nextEvent, null)
})

test('sessions fit the actual gap with five minutes to spare, and pause during events', () => {
  for (const [gap, length] of [[30, 25], [20, 15], [15, 10]]) {
    const result = todaySuggestions(data(), [practice], [], now, [meeting(gap)])
    assert.equal(result.options[0].minutes, length)
  }
  for (const current of [event(-5, 10), event(0, 10), event(14.99, 20)]) {
    const result = todaySuggestions(data(current), [practice], [], now)
    assert.equal(result.state, 'busy')
    assert.deepEqual(result.options, [])
  }
})
