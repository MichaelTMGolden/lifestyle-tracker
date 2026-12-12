import test from 'node:test'
import assert from 'node:assert/strict'
import { confirmLabel, groupTaps, saveDraft } from '../src/quickLogDraft.ts'

const writing = { id: 8, minutes: 10 }
const guitar = { id: 2, minutes: 5 }
const tick = { id: 6, done: true }

test('a repeated preset accumulates a delta, with Undo removing just the last tap', () => {
  const taps = [writing, writing, { ...writing, minutes: 5 }]
  assert.deepEqual([...groupTaps(taps).values()], [{ id: 8, minutes: 25 }])
  assert.equal(confirmLabel(groupTaps(taps)), 'Log 25 min')
  assert.equal(confirmLabel(groupTaps(taps.slice(0, -1))), 'Log 20 min')
  assert.equal(groupTaps([]).size, 0)
})

test('interleaved habits each get one write, and a second tick cancels an untimed change', async () => {
  const taps = [writing, tick, guitar, writing, { id: 6, done: false }]
  const writes = []
  await saveDraft(taps, async change => writes.push(change))
  assert.deepEqual(writes, [{ id: 8, minutes: 20 }, guitar])
  assert.equal(confirmLabel(groupTaps(taps)), 'Log 25 min')
  assert.equal(confirmLabel(groupTaps(taps.slice(0, -1))), 'Save 3 habits')
  assert.deepEqual([...groupTaps([{ id: 6, done: false }]).values()], [{ id: 6, done: false }])
})

test('after partial failure only rejected taps remain, never committed or queued ones', async () => {
  const taps = [writing, tick, guitar, writing]
  const result = await saveDraft(taps, async change => {
    if (change.id === writing.id) throw new Error('Rejected')
    if (change.id === tick.id) return 'queued'
    return {}
  })
  assert.equal(result.failed.get(writing.id), 'Rejected')
  assert.equal(result.saved.get(tick.id), 'queued')
  assert.equal(result.saved.size, 2)
  assert.deepEqual(result.remaining, [writing, writing])
  const retry = await saveDraft(result.remaining, async change => change.minutes)
  assert.deepEqual([...retry.saved], [[8, 20]])
  assert.deepEqual(retry.remaining, [])
})
