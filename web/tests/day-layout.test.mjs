import test from 'node:test'
import assert from 'node:assert/strict'
import { alternatives, layoutKey, nextCommitment, previewOwed } from '../src/pages/today/dayLayout.ts'
import { agendaRows } from '../src/pages/today/agenda.ts'

const now = new Date(2026, 11, 12, 10, 5)
const at = (hours, minutes = 0) => new Date(2026, 11, 12, hours, minutes).toISOString()
const event = (source, start, end) => ({ title: source, source, startsAt: at(start), endsAt: at(end) })

test('the brief shows protected time and recovery, while flexible blocks can still end a reservation', () => {
  const blocks = [
    { id: 1, startMinutes: 480, activity: 'Family breakfast', ghostProtected: true },
    { id: 2, startMinutes: 540, activity: 'Deep work', protected: true, ghostProtected: false },
    { id: 3, startMinutes: 660, activity: 'Recovery time', durationMinutes: 30 },
  ]
  assert.deepEqual(agendaRows(blocks, [], 510).map(r => r.title), ['Family breakfast', 'Recovery time'])
  assert.deepEqual(agendaRows(blocks, [], 540).map(r => r.title), ['Recovery time'])
  assert.deepEqual(agendaRows(blocks, [], 690), [])
})

test('one optional backlog idea, no after-hours work or displaced deadlines and pins', () => {
  const music = { kind: 'habit' }, books = { kind: 'task' }, admin = { kind: 'backlog' }
  const work = { kind: 'brief', outsideWork: true }, deadline = { ...books, urgent: true }
  const pin = { ...music, pinned: true }
  assert.deepEqual(alternatives([work, music, books, music, admin, admin]), [music, books, admin])
  assert.deepEqual(alternatives([music, books, admin], admin), [music, books])
  assert.deepEqual(alternatives([deadline, pin, pin, admin]), [deadline, pin, pin])
  assert.deepEqual(alternatives([admin, admin, work]), [admin])
})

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
