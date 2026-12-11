import test from 'node:test'
import assert from 'node:assert/strict'
import { questionCoverage, withoutDoneItem, youOwe } from '../src/pages/work/briefQuestions.ts'

const question = { key: 'ask1', isTrackedQuestion: true }
const followup = { key: 'ask2', isTrackedQuestion: true }
const design = { key: 'design' }

test('older scan counts show provider units and distinguish zero from an unavailable read', () => {
  assert.equal(questionCoverage({ Gmail: 8, Slack: 1 }), 'Older search this refresh · 8 Gmail threads · 1 Slack message')
  assert.equal(questionCoverage({ Gmail: 1, Slack: 0 }), 'Older search this refresh · 1 Gmail thread · 0 Slack messages')
  assert.equal(questionCoverage({ Slack: 2 }), 'Older search this refresh · 2 Slack messages')
  assert.equal(questionCoverage({}), 'Older search unavailable this refresh.')
  assert.equal(questionCoverage(undefined), null)
})

test('a sole tracked question is visible in You owe even when it leads the brief', () => {
  assert.deepEqual(youOwe({ first: question, owe: [] }), [question])
  assert.deepEqual(youOwe({ first: question, owe: [question, followup] }), [question, followup])
  assert.deepEqual(youOwe({ first: design, owe: [question] }), [question])
})

test('completion removes the exact question, promotes the next action and preserves a later ask', () => {
  const saved = { first: question, owe: [followup, design], waiting: [design] }
  const visible = withoutDoneItem(saved, question.key)
  assert.deepEqual(visible, { first: followup, owe: [design], waiting: [design] })
  assert.deepEqual(withoutDoneItem(saved, followup.key), { ...saved, owe: [design] })
  assert.deepEqual(withoutDoneItem({ first: question, owe: [], waiting: [] }, question.key), { first: null, owe: [], waiting: [] })
  assert.deepEqual(youOwe(visible), [followup, design])
})

test('following up clears the waiting reminder while preserving other messages and agent activity', () => {
  const saved = { first: design, owe: [], waiting: [question, followup], inProgress: [design] }
  assert.deepEqual(withoutDoneItem(saved, question.key), { ...saved, waiting: [followup] })
  assert.deepEqual(withoutDoneItem(saved, design.key), { ...saved, first: null })
})
