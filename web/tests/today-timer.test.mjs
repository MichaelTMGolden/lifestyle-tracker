import test from 'node:test'
import assert from 'node:assert/strict'
import { loadTarget, saveTarget, saveSessionTarget } from '../src/pages/focus/alerts.ts'

test('a session from Today never changes the usual focus duration or a later timer', t => {
  const descriptor = Object.getOwnPropertyDescriptor(globalThis, 'localStorage')
  const store = new Map()
  Object.defineProperty(globalThis, 'localStorage', { configurable: true, value: {
    setItem: (key, value) => store.set(key, value),
    getItem: key => store.get(key) ?? null,
    removeItem: key => store.delete(key),
  } })
  t.after(() => {
    if (descriptor) Object.defineProperty(globalThis, 'localStorage', descriptor)
    else delete globalThis.localStorage
  })
  const usual = { minutes: 45, rolled: false }
  saveTarget(1, usual)
  saveSessionTarget(1, 21, 10)
  assert.deepEqual(loadTarget(1, 21), { minutes: 10, rolled: false })
  assert.equal(loadTarget(2, 21), null)
  assert.deepEqual(loadTarget(1), usual)
  assert.deepEqual(loadTarget(1, 22), usual)
  saveTarget(1, null)
  assert.equal(loadTarget(1, 21), null)
})
