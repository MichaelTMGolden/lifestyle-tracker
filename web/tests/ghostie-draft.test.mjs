import test from 'node:test'
import assert from 'node:assert/strict'
import { ghostieDraftScope, readGhostieDraft, suggestionChoice, writeGhostieDraft } from '../src/components/ghostieDraft.ts'

test('an empty Ghostie draft sends the chosen suggestion', () => {
  assert.equal(suggestionChoice('', false), 'send')
  assert.equal(suggestionChoice('   ', false), 'send')
})

test('a typed Ghostie draft is kept when a suggestion is chosen', () => {
  assert.equal(suggestionChoice('Keep this unsent question', false), 'keep')
})

test('a suggestion is ignored while a reply is already pending', () => {
  assert.equal(suggestionChoice('', true), 'ignore')
  assert.equal(suggestionChoice('Still typing', true), 'ignore')
})

test('Ghostie drafts stay in this tab and stay separate by chat', () => {
  const store = new Map()
  globalThis.sessionStorage = {
    getItem: key => store.has(key) ? store.get(key) : null,
    setItem: (key, value) => { store.set(key, String(value)) },
    removeItem: key => { store.delete(key) },
  }
  assert.equal(ghostieDraftScope(), 'main')
  assert.equal(ghostieDraftScope('thread-1'), 'owe:thread-1')
  assert.equal(ghostieDraftScope(undefined, 4), 'goal:4')
  writeGhostieDraft('main', 'Unsent question')
  writeGhostieDraft('goal:4', 'About this habit')
  assert.equal(readGhostieDraft('main'), 'Unsent question')
  assert.equal(readGhostieDraft('goal:4'), 'About this habit')
  writeGhostieDraft('main', '')
  assert.equal(readGhostieDraft('main'), '')
  assert.equal(readGhostieDraft('goal:4'), 'About this habit')
})
