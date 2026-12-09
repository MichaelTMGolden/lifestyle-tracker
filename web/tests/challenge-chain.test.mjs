import test from 'node:test'
import assert from 'node:assert/strict'
import { addDays, chainColumns, chainOf, daysBetween } from '../src/challengeChain.ts'

const today = '2026-12-08'
const avoid = (entries = [], target = 30, start = addDays(today, -10)) => ({ kind: 'avoid', mode: 'Daily', target, startDate: start, entries })

test('date helpers cross months', () => {
  assert.equal(addDays('2026-11-30', 1), '2026-12-01')
  assert.equal(daysBetween('2026-11-28', '2026-12-08'), 10)
})

test('avoid: unlogged past days are clean, today stays open, the finish line sits ahead', () => {
  const c = chainOf(avoid(), today)
  assert.equal(c.current, 10)
  assert.equal(c.best, 10)
  assert.equal(c.today, 'pending')
  assert.equal(c.toGo, 20)
  assert.equal(c.beads.filter(b => b.state === 'clean').length, 10)
  assert.equal(c.beads.find(b => b.date === today).state, 'today')
  assert.equal(c.beads.length, 30) // 10 done + today + 19 still to come
})

test('avoid: a slip breaks the chain, keeps the best run and pushes the finish line out', () => {
  const c = chainOf(avoid([{ date: addDays(today, -4), isSlip: true }]), today)
  assert.equal(c.current, 3)
  assert.equal(c.best, 6)
  assert.equal(c.toGo, 27)
  assert.equal(c.beads.find(b => b.date === addDays(today, -4)).state, 'slip')
  assert.equal(c.beads.length, 11 + 26) // history and today, then the 26 days after today
})

test('avoid: confirming today extends the chain; slipping today restarts it', () => {
  assert.equal(chainOf(avoid([{ date: today }]), today).current, 11)
  const slipped = chainOf(avoid([{ date: today, isSlip: true }]), today)
  assert.equal(slipped.current, 0)
  assert.equal(slipped.today, 'slip')
  assert.equal(slipped.toGo, 30)
})

test('do: only ticked days count, a gap is a miss, and back-filling it repairs the chain', () => {
  const start = addDays(today, -3)
  const ticks = [addDays(today, -3), addDays(today, -1)].map(date => ({ date }))
  const gap = chainOf({ kind: 'do', mode: 'Daily', target: 30, startDate: start, entries: ticks }, today)
  assert.equal(gap.current, 1)
  assert.equal(gap.beads.find(b => b.date === addDays(today, -2)).state, 'miss')
  const filled = chainOf({ kind: 'do', mode: 'Daily', target: 30, startDate: start, entries: [...ticks, { date: addDays(today, -2) }] }, today)
  assert.equal(filled.current, 3)
})

test('a finished chain stops growing and stays finished after a later slip', () => {
  const c = chainOf(avoid([{ date: today, isSlip: true }], 5), today)
  assert.equal(c.finished, true)
  assert.equal(c.toGo, 0)
  assert.equal(c.beads.at(-1).date, today)
})

test('short chains lay out in weeks, long ones in tens', () => {
  assert.equal(chainColumns(21), 7)
  assert.equal(chainColumns(30), 10)
})
