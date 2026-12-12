import test from 'node:test'
import assert from 'node:assert/strict'
import { auditMatches, expires } from '../src/pages/chatAudit.ts'

const sample = { at: '2026-03-26T17:30:00Z', request: 'New goal for guitar', reply: 'Not available', scope: 'focus',
  outcome: 'unsupported', conversationId: 'first' }
const fields = [sample, { ...sample, request: 'Something else', outcome: 'replied', reply: 'Try a walk.' },
  { ...sample, conversationId: 'second' }]

test('the seven-day window remains 168 hours over clock changes', () => {
  assert.equal(expires(sample), Date.parse('2026-04-02T17:30:00Z'))
})

test('audit search narrows by scope, question, reply and outcome without reordering entries', () => {
  assert.deepEqual(auditMatches(fields, '  GuiTAR ', 'unsupported', null), [fields[0], fields[2]])
  assert.deepEqual(auditMatches(fields, 'WALK', '', null), [fields[1]])
  assert.deepEqual(auditMatches(fields, 'Focus', 'replied', null), [fields[1]])
  assert.deepEqual(auditMatches(fields, 'Available', 'failed', null), [])
})

test('showing one chat leaves other conversations and pre-session records out', () => {
  const other = { ...sample, conversationId: null }
  assert.deepEqual(auditMatches([...fields, other], '', '', 'first'), fields.slice(0, 2))
})
