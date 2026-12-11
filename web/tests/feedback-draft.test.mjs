import assert from 'node:assert/strict'
import test from 'node:test'
import { feedbackDraft } from '../src/pages/work/feedbackDraft.ts'

test('new feedback applies only to the current brief or selected item', () => {
  const day = '2026-12-11'
  assert.deepEqual(feedbackDraft({ day }), { day, scope: 'once', target: 'brief', itemKey: null, text: '' })
  assert.deepEqual(feedbackDraft({ day, item: { key: 'q1' } }),
    { day, scope: 'once', target: 'item', itemKey: 'q1', text: '' })
})

test('editing old feedback from another brief preserves its scope, item and day', () => {
  const context = { day: '2026-12-11', item: { key: 'new' } }
  for (const [scope, target, itemKey] of [
    ['once', 'item', 'original'], ['ongoing', 'item', 'original'], ['ongoing', 'assistant', null],
    ['once', 'brief', null], ['ongoing', 'brief', null],
  ]) {
    const fields = { day: '2026-10-12', text: 'Example preference', scope, target, itemKey }
    assert.deepEqual(feedbackDraft(context, { ...fields, id: 8 }), fields)
  }
})
