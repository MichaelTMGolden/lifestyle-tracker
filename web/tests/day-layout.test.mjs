import test from 'node:test'
import assert from 'node:assert/strict'
import { layoutKey, nextCommitment, previewOwed } from '../src/pages/today/dayLayout.ts'

const now = new Date(2026, 11, 12, 10, 5)
const at = (hours, minutes = 0) => new Date(2026, 11, 12, hours, minutes).toISOString()
const event = (source, start, end) => ({ title: source, source, startsAt: at(start), endsAt: at(end) })

test('phone and desktop store independent Today layouts', () => {
  const layouts = new Map([[layoutKey(true), 'plan'], [layoutKey(false), 'focus']])
  assert.equal(layouts.get(layoutKey(true)), 'plan')
  assert.equal(layouts.get(layoutKey(false)), 'focus')
})

test('the header keeps a protected block current and advances to the next fixed event', () => {
  const current = event('protected', 10, 11)
  const next = event('work', 12, 13)
  const events = [next, event('personal', 8, 9), current, event('personal', 24, 25)]
  assert.equal(nextCommitment(now, events, []), current)
  assert.equal(nextCommitment(new Date(at(11)), events, []), next)
  assert.equal(nextCommitment(new Date(at(13)), events, []), undefined)
})

test('without a plan, only timed personal events and upcoming work meetings are used', () => {
  const calendar = [{ ...event('personal', 0, 24), allDay: true }, event('personal', 12, 14)]
  const meetings = [{ title: 'Earlier', startsAt: at(9) }, { title: 'Review', startsAt: at(11) }]
  assert.equal(nextCommitment(now, undefined, calendar, meetings).title, 'Review')
  assert.equal(nextCommitment(new Date(at(11)), undefined, calendar, meetings).source, 'personal')
  assert.equal(nextCommitment(new Date(at(12)), undefined, calendar, meetings).source, 'personal')
})

test('brief preview skips agents and visible plan items before taking two follow-ups', () => {
  const owed = [{ key: 'agent', agentLog: {} }, { key: 'first' }, { key: 'later' }, { key: '1' }, { key: '2' }, { key: '3' }]
  const visible = [{ kind: 'brief', sourceId: 'first' }, { kind: 'task', sourceId: '1' }, { kind: 'brief', sourceId: 'later' }]
  assert.deepEqual(previewOwed(owed, visible), [{ key: '1' }, { key: '2' }])
  assert.deepEqual(previewOwed(owed, [null]), [{ key: 'first' }, { key: 'later' }])
})
