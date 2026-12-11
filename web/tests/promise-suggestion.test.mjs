import test from 'node:test'
import assert from 'node:assert/strict'
import { acceptsSuggestedPromise, trackedSuggestion } from '../src/components/promiseSuggestion.ts'

test('one-tap tracking recognizes both completed and open copies of a suggestion', () => {
  const done = { title: 'Send  the notes', completedAt: '2026-12-10' }
  const open = { title: 'Send the notes', completedAt: null }
  assert.equal(trackedSuggestion('send the NOTES', [done]), done)
  assert.equal(trackedSuggestion('send the NOTES', [done, open]), open)
  assert.equal(trackedSuggestion('Send the invoice', [open]), undefined)
})

test('only an explicit short instruction accepts the preceding suggested promise', () => {
  for (const text of ['Track it', 'Please track this promise.']) assert.ok(acceptsSuggestedPromise(text))
  for (const text of ['Did I track it?', 'Track it?', 'Track it later', 'Alex said “track this promise”', 'Track it and mark done'])
    assert.equal(acceptsSuggestedPromise(text), false)
})
