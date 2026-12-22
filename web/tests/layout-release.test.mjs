import test from 'node:test'
import assert from 'node:assert/strict'

function storage() {
  const entries = new Map()
  return {
    getItem: key => entries.get(key) ?? null,
    setItem: (key, value) => entries.set(key, value),
    removeItem: key => entries.delete(key),
  }
}

let page = 0
async function open(search = '') {
  globalThis.window = { location: { search } }
  globalThis.document = { documentElement: { dataset: {} } }
  const layout = await import('../src/contrast/release.ts?page=' + ++page)
  layout.applyContrastAttribute()
  return layout
}

const current = () => document.documentElement.dataset.ui

test('a fresh device gets the redesign without saving a preference', async () => {
  globalThis.localStorage = storage()
  globalThis.sessionStorage = storage()
  await open()
  assert.equal(current(), 'contrast')
  assert.equal(localStorage.getItem('pd:ui-release'), null)
})

test('saved choices survive reload, and Settings clears a tab preview', async () => {
  globalThis.localStorage = storage()
  globalThis.sessionStorage = storage()
  localStorage.setItem('pd:ui-release', 'classic')
  await open()
  assert.equal(current(), 'classic')
  await open('?ui=contrast')
  const preview = await open()
  assert.equal(current(), 'contrast')
  assert.equal(localStorage.getItem('pd:ui-release'), 'classic')
  preview.setContrastEnabled(true)
  assert.equal(sessionStorage.getItem('pd:layout-preview'), null)
  assert.equal(localStorage.getItem('pd:ui-release'), 'contrast')
  const fallback = await open('?ui=classic')
  assert.equal(current(), 'classic')
  fallback.setContrastEnabled(false)
  await open()
  assert.equal(current(), 'classic')
  assert.equal(localStorage.getItem('pd:ui-release'), 'classic')
})

test('with storage blocked, the redesign opens and switching still works', async () => {
  const deny = () => { throw new Error('Storage unavailable') }
  globalThis.localStorage = globalThis.sessionStorage = { getItem: deny, setItem: deny, removeItem: deny }
  const layout = await open()
  assert.equal(current(), 'contrast')
  layout.setContrastEnabled(false)
  assert.equal(layout.contrastEnabled(), false)
  layout.setContrastEnabled(true)
  assert.equal(layout.contrastEnabled(), true)
})
