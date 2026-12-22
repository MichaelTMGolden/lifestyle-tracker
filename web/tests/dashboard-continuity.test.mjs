import test from 'node:test'
import assert from 'node:assert/strict'
import { groupTaps, quickMinutes, saveDraft } from '../src/quickLogDraft.ts'
import { eligibleFollowUps, hourPin, skillPin, todayTaskRows } from '../src/contrast/present.ts'
import { plannedPriority } from '../src/pages/plan/taskUpdate.ts'

test('Today respects daily and planned order and brings planned priorities forward', () => {
  const day = '2026-12-21'
  const tasks = [9, 6, 8, 2].map(id => ({ id, plannedFor: day, isPriority: id === 8 }))
  const checks = [5, 1].map(id => ({ id, done: false }))
  assert.deepEqual(todayTaskRows(tasks, checks, day).map(row => row.id), [5, 1, 8, 9, 6, 2])
})

test('editing task details preserves a future priority without pinning a different day', () => {
  const task = { plannedFor: '2026-12-22', isPriority: true }
  assert.equal(plannedPriority(task, task.plannedFor, '2026-12-21', false), true)
  assert.equal(plannedPriority(task, '2026-12-23', '2026-12-21', true), false)
  assert.equal(plannedPriority(task, '2026-12-21', '2026-12-21', false), false)
})

test('a task stopwatch survives reload, ignores double taps and writes no practice', async () => {
  const saved = new Map()
  const previous = Object.getOwnPropertyDescriptor(globalThis, 'sessionStorage')
  Object.defineProperty(globalThis, 'sessionStorage', { configurable: true, value: {
    getItem: key => saved.get(key) ?? null,
    setItem: (key, value) => saved.set(key, value),
    removeItem: key => saved.delete(key),
  } })
  try {
    const timer = await import('../src/contrast/taskTimer.ts?original')
    const task = { title: 'Review', kind: 'todo', taskId: 3 }
    let updates = 0
    const unsubscribe = timer.subscribeTaskTimer(() => updates++)
    timer.startTaskTimer(task)
    const first = timer.taskTimerSnapshot()
    timer.startTaskTimer(task)
    assert.equal(timer.taskTimerSnapshot(), first)
    assert.equal(updates, 1)
    assert.deepEqual([...saved.keys()], ['pd:task-timer'])
    unsubscribe()
    const reload = await import('../src/contrast/taskTimer.ts?reload')
    assert.deepEqual(reload.taskTimerSnapshot(), first)
    assert.equal(reload.taskElapsedMs(first.startedAt + 65_000), 65_000)
    reload.stopTaskTimer()
    assert.equal(saved.size, 0)
    assert.equal(reload.taskTimerSnapshot(), null)
  } finally {
    if (previous) Object.defineProperty(globalThis, 'sessionStorage', previous)
    else delete globalThis.sessionStorage
  }
})

test('new quick log presets preserve additive receipts and retry only failed habits', async () => {
  assert.deepEqual(quickMinutes, [15,30,45,60])
  const taps = [{ id: 2, minutes: 45 }, { id: 1, minutes: 30 }, { id: 2, minutes: 15 }]
  assert.equal(groupTaps(taps).get(2).minutes, 60)
  const sent = []
  const { remaining } = await saveDraft(taps, async change => {
    if (change.id === 1) throw Error('Try later')
    sent.push(change)
  })
  assert.deepEqual(sent, [{ id: 2, minutes: 60 }])
  assert.deepEqual(remaining, [{ id: 1, minutes: 30 }])
})

test('a linked conversation stays out of the actionable preview when status changes', () => {
  const rows = [1,2,3].map(id => ({ id, provider:'slack', status:'open', promotedTodoId:id === 2 ? 17 : null }))
  assert.deepEqual(eligibleFollowUps(rows, '2026-12-21').map(q => q.id), [1,3])
})

test('pinned targets use the labelled seven dates, including a zero, independently of the older weekly total', () => {
  const goal = { id: 8, name: 'Practice', targetMinutes: 30000, accumulatedMinutes: 7470,
    weeklyMinutes: 180, remainingMinutes: 22530, pinned: true, archived: false, state: 'active' }
  assert.equal(hourPin({ ...goal, sevenDayMinutes: 130 }).context, '+2h 10m in 7 days')
  assert.equal(hourPin({ ...goal, sevenDayMinutes: 0 }).context, '375h 30m remaining')
})

test('skill and hour targets with the same ID lead to distinct details', () => {
  const time = hourPin({ id: 8, name: 'Practice', targetMinutes: 30_000, accumulatedMinutes: 7470,
    weeklyMinutes: 130, remainingMinutes: 22530, pinned: true, archived: false, state:'active' })
  const skill = skillPin({ id:8, title:'Steps', placement:'focus', steps:[{title:'Start',doneOn:null}],
    doneOn:null, countTarget:null, countValue:0, countUnit:null, horizon:'short', note:null }, 'Reading')
  assert.equal(time.href, '/goals/hours/8')
  assert.equal(skill.href, '/goals/8')
  assert.notEqual(time.key, skill.key)
})
