import test from 'node:test'
import assert from 'node:assert/strict'
import { taskUpdate } from '../src/pages/plan/taskUpdate.ts'

function edited(fields) {
  const values = new FormData()
  for (const [name, text] of Object.entries(fields)) values.set(name, text)
  return values
}

test('editing task metadata keeps its hidden markers, exact due instant and distinct priority fields', () => {
  const old = {
    title: 'Rehearse', priority: 2, isPriority: true, plannedFor: '2026-12-22', scope: 'work',
    notes: '[weekly-review:abc:1]\nSession\n[weekly-review:def:2]', dueAt: '2026-12-21T17:15:00Z',
  }
  const input = taskUpdate(old, edited({ name: ' Review ', notes: 'Session', due: '2026-12-21', priority: 1, scope: 'work' }))
  assert.deepEqual(input, { title: 'Review', priority: 1, scope: 'work', notes: old.notes, dueAt: old.dueAt })
  assert.equal(old.isPriority, true)
  assert.equal(old.plannedFor, '2026-12-22')
})

test('changing a task calendar date and notes keeps every weekly-review link', () => {
  const old = { notes: '[weekly-review:abc:1]\nOther\n[weekly-review:def:2]', dueAt: '2026-12-21T15:00:00Z' }
  const input = taskUpdate(old, edited({ name: 'Session', notes: 'Two songs', due: '2026-12-22', priority: 3, scope: 'personal' }))
  assert.equal(input.notes, '[weekly-review:abc:1]\n[weekly-review:def:2]\nTwo songs')
  assert.equal(input.dueAt, '2026-12-22T00:00:00Z')
})

test('a new task with no deadline does not get scheduled by the metadata form', () => {
  const input = taskUpdate(undefined, edited({ name: 'Practice', notes: '', due: '', priority: 2, scope: 'personal' }))
  assert.deepEqual(input, { title: 'Practice', notes: null, dueAt: null, priority: 2, scope: 'personal' })
})
