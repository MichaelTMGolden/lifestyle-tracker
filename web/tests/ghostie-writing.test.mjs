import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import {
  activeRun, classify, completionLabel, copyText, currentStep, makePreview, obsidianHref, parseMinutes, previewValid, receiptView,
} from '../src/ghostie/writing/model.ts'
import { MemoryDb } from '../src/ghostie/writing/store.ts'
import { WritingSync, completionKey, nextStepFor } from '../src/ghostie/writing/sync.ts'

const OWNER = { ownerId: 'owner-a', destinationId: 'dest-1' }
const fixture = name => JSON.parse(readFileSync(new URL(`../../api/PersonalDashboard.Api/Contracts/PractiseHubV2/fixtures/v2/${name}`, import.meta.url), 'utf8'))

let n = 0
const newId = () => `00000000-0000-4000-8000-${String(++n).padStart(12, '0')}`
const clock = { now: () => new Date('2026-12-19T20:00:00Z'), localDate: () => '2026-12-19', timeZone: () => 'Europe/Dublin' }

function step(i, over = {}) {
  return { stepId: `step-${i}`, revision: 1, position: i, area: 'unknown', minutes: 10, stoppingRule: 'timebox:10m', reviewGate: null, promptRef: `hooks.${i}`, state: 'open', generation: 0, equipment: [], promptText: `Prompt ${i}`, ...over }
}
function run(steps, over = {}) {
  return { id: 'run-1', revision: 3, programmeId: 'hooks-7', programmeVersion: 'writing-catalogue.v1', purpose: 'Hooks', runKind: 'programme', state: 'active', currentStepId: null, steps, ...over }
}

/** A scripted service: `answer(env)` decides each command's reply; every request is recorded. */
function fakeTransport(answer, caps = { ...fixture('capabilities.json'), ownerId: OWNER.ownerId, destinationId: OWNER.destinationId, grantVersion: 0 }) {
  const t = {
    sent: [], pulls: [], down: false, pages: {},
    async capabilities() { if (t.down) throw new TypeError('offline'); return { status: 200, body: caps } },
    async changes(scope, cursor) {
      if (t.down) throw new TypeError('offline')
      t.pulls.push({ scope, cursor })
      const f = t.pages[scope]
      return f ? f(cursor) : { status: 200, body: { scope, items: [], nextCursor: `${scope}-c`, hasMore: false } }
    },
    async command(env) { t.sent.push(structuredClone(env)); if (t.down) throw new TypeError('offline'); return answer(env) },
  }
  return t
}
const applied = (env, extra = {}) => ({ status: 200, body: { operationId: env.operationId, entityId: env.entityId, status: 'applied', revision: 1, changedIds: [env.entityId], serverTime: '2026-12-19T20:00:01Z', ...extra } })

function client(transport, db = new MemoryDb('d'), owner = OWNER) {
  return new WritingSync({ db, cache: new MemoryDb('c'), transport, owner, deviceId: 'phone-test', clock, newId })
}

// ------------------------------------------------------------ prompt screen

test('the completion action changes its label with the mode', () => {
  assert.equal(completionLabel('paper'), 'Done on paper')
  assert.equal(completionLabel('obsidian'), 'Done in Obsidian')
})

test('Copy carries the exercise only', () => {
  assert.equal(copyText('Find the hook', 'Write three titles.', 10), 'Find the hook\n\nWrite three titles.\n\n10 min')
})

test('Obsidian opens only the chosen reference; nothing else is opened', () => {
  assert.equal(obsidianHref(''), null)
  assert.equal(obsidianHref('Songs/Hook ideas.md'), 'obsidian://open?file=Songs%2FHook%20ideas.md')
  assert.equal(obsidianHref('obsidian://open?vault=V&file=a'), 'obsidian://open?vault=V&file=a')
  assert.equal(obsidianHref('https://example.com'), null)
  assert.equal(obsidianHref('javascript:alert(1)'), null)
})

// ------------------------------------------------------------ time

test('blank time stays unknown, never zero', () => {
  assert.deepEqual(parseMinutes(''), { ok: true, minutes: null })
  assert.deepEqual(parseMinutes('  '), { ok: true, minutes: null })
  assert.deepEqual(parseMinutes('8'), { ok: true, minutes: 8 })
  assert.deepEqual(parseMinutes('0'), { ok: true, minutes: 0 })
  assert.equal(parseMinutes('8.5').ok, false)
  assert.equal(parseMinutes('2000').ok, false)
})

test('an untimed completion sends unknown seconds, not zero', async () => {
  const t = fakeTransport(env => applied(env))
  t.down = true
  const s = client(t)
  const r = run([step(0), step(1)])
  const local = await s.complete(r, r.steps[0], 'paper', null, null)
  assert.equal(local.minutes, null)
  const [item] = await s.outbox()
  assert.equal(item.envelope.payload.session.seconds, null)
  assert.equal(item.envelope.payload.mode, 'paper')
  assert.equal(item.envelope.payload.responseId, null) // paper needs no words
})

// ------------------------------------------------------------ receipt

test('the success treatment appears only after a durable save', () => {
  assert.equal(receiptView('saving', 'pending').success, false)
  assert.equal(receiptView('failed', 'pending').success, false)
  assert.equal(receiptView('failed', 'synced').success, false)
  assert.equal(receiptView('failed', 'pending').localLine, 'Save failed')
  const ok = receiptView('saved', 'pending')
  assert.deepEqual([ok.success, ok.localLine, ok.remoteLine], [true, 'Saved on this phone', 'Sync pending'])
  assert.equal(receiptView('saved', 'synced').remoteLine, 'Synced')
  assert.equal(receiptView('saved', 'conflict').remoteLine, 'Needs review')
})

test('a storage failure saves nothing and leaves no receipt', async () => {
  const db = new MemoryDb('d')
  const s = client(fakeTransport(env => applied(env)), db)
  const r = run([step(0)])
  db.failWrites = 1
  await assert.rejects(() => s.complete(r, r.steps[0], 'paper', 'p. 12', 8))
  assert.equal((await s.locals()).length, 0)
  assert.equal((await s.outbox()).length, 0)
})

// ------------------------------------------------------------ next exercise

test('the next step is the first unfinished one, whatever the date', () => {
  const r = run([step(2), step(0, { state: 'completed' }), step(1)])
  assert.equal(currentStep(r).stepId, 'step-1')
  // A superseded revision never counts; the live revision does.
  const pivoted = run([step(0, { state: 'completed' }), step(1, { state: 'superseded' }), step(1, { revision: 2 }), step(2)])
  assert.equal(currentStep(pivoted).revision, 2)
  // This phone's unsent completion moves it on; an unsent undo moves it back.
  assert.equal(currentStep(r, [{ runId: 'run-1', stepId: 'step-1', state: 'done' }]).stepId, 'step-2')
  assert.equal(currentStep(run([step(0, { state: 'completed' })]), [{ runId: 'run-1', stepId: 'step-0', state: 'undone' }]).stepId, 'step-0')
  assert.equal(currentStep(run([step(0)], { state: 'archived' })), null)
})

test('Writing opens the primary programme, else a lone one-off', () => {
  const p = run([step(0)], { id: 'p' }), o = run([step(0)], { id: 'o', runKind: 'one_off' })
  assert.equal(activeRun([o, p]).id, 'p')
  assert.equal(activeRun([o]).id, 'o')
  assert.equal(activeRun([o, { ...o, id: 'o2' }]), null)
})

// ------------------------------------------------------------ preview (M04)

test('a preview is single-use and any newer edit invalidates it', () => {
  const draft = { programmeId: 'hooks-7', steps: ['hooks.0', 'hooks.1'] }
  const p = makePreview(draft, 0, 'writing-catalogue.v1', newId)
  assert.ok(previewValid(p, draft, 0, 'writing-catalogue.v1'))
  assert.ok(previewValid(p, { steps: ['hooks.0', 'hooks.1'], programmeId: 'hooks-7' }, 0, 'writing-catalogue.v1')) // key order does not matter
  assert.equal(previewValid(p, { ...draft, steps: ['hooks.0'] }, 0, 'writing-catalogue.v1'), false)
  assert.equal(previewValid(p, draft, 1, 'writing-catalogue.v1'), false)
  assert.equal(previewValid(p, draft, 0, 'writing-catalogue.v2'), false)
  assert.equal(previewValid({ ...p, used: true }, draft, 0, 'writing-catalogue.v1'), false)
  assert.equal(previewValid(null, draft, 0, null), false)
})

test('a started run carries its preview id and catalogue version and is usable offline', async () => {
  const t = fakeTransport(env => applied(env))
  t.down = true
  const s = client(t)
  const cat = JSON.parse(readFileSync(new URL('../src/ghostie/writing/writing-catalogue.v1.json', import.meta.url), 'utf8'))
  const programme = cat.programmes.find(p => p.programmeId === 'hooks-7')
  const r = await s.startRun(programme, 'preview-1', cat.catalogueVersion)
  const [item] = await s.outbox()
  assert.equal(item.envelope.kind, 'run.start')
  assert.equal(item.envelope.payload.previewId, 'preview-1')
  assert.equal(item.envelope.payload.catalogueVersion, 'writing-catalogue.v1')
  assert.equal(item.envelope.payload.steps[0].minutes, 12) // Five Angles stays twelve minutes
  const runs = await s.runs()
  assert.equal(runs.length, 1)
  assert.equal(currentStep(runs[0]).promptRef, programme.steps[0].promptRef)
  // Completing a step of the unacknowledged run waits for the run's receipt.
  await s.complete(runs[0], runs[0].steps[0], 'paper', null, 8)
  const items = await s.outbox()
  assert.deepEqual(items[1].dependsOn, [items[0].operationId])
  assert.equal(r.pendingOp, items[0].operationId)
})

// ------------------------------------------------------------ outbox

test('results map to the contract dispositions', () => {
  const receipt = s => ({ operationId: 'o', entityId: 'e', status: s, changedIds: [], serverTime: '' })
  assert.equal(classify(200, receipt('applied')).kind, 'settled')
  assert.equal(classify(200, receipt('duplicate')).kind, 'settled')
  assert.equal(classify(409, receipt('conflict')).kind, 'conflict')
  assert.equal(classify(422, receipt('rejected')).kind, 'repair')
  assert.equal(classify(401, null).kind, 'pause')
  assert.equal(classify(426, { error: 'unsupported_version', message: 'Update' }).kind, 'pause')
  assert.equal(classify(409, { error: 'grant_changed', message: 'Refresh' }).kind, 'pause')
  assert.deepEqual(classify(503, null, '30'), { kind: 'retry', afterMs: 30000 })
  assert.deepEqual(classify(429, null), { kind: 'retry', afterMs: null })
})

test('a lost reply is retried with the same operation id and body; applied clears it once', async () => {
  const t = fakeTransport(env => applied(env, { completion: { completionId: env.entityId, runId: 'run-1', stepId: 'step-0', stepRevision: 1, generation: 0, state: 'active', responseId: null }, session: { sessionId: env.payload.session.sessionId, revision: 1, state: 'active', primaryInstrument: 'writing', tags: ['writing'], localDate: '2026-12-19', recordedSeconds: 480, estimated: true } }))
  const s = client(t)
  const r = run([step(0), step(1)])
  t.down = true
  const local = await s.complete(r, r.steps[0], 'paper', 'p. 12', 8)
  await s.flush()
  assert.equal(await s.remoteState(local.key), 'pending')
  t.down = false
  // The backoff is honoured; force it due for the test.
  const [it] = await s.outbox(); await s.db.write([{ store: 'outbox', key: it.operationId, value: { ...it, nextAt: 0 } }])
  await s.flush()
  assert.equal(t.sent.length, 2)
  assert.equal(t.sent[0].operationId, t.sent[1].operationId)
  assert.deepEqual(t.sent[0].payload, t.sent[1].payload)
  assert.equal((await s.outbox()).length, 0)
  assert.equal(await s.remoteState(local.key), 'synced')
  assert.equal((await s.locals())[0].sessionRevision, 1)
  assert.ok(t.pulls.length > 0, 'pulls after a write')
})

test('409 keeps both versions for review; 422 asks for a repair sent as a new operation', async () => {
  let mode = 'conflict'
  const t = fakeTransport(env => mode === 'conflict'
    ? { status: 409, body: { operationId: env.operationId, entityId: env.entityId, status: 'conflict', changedIds: [], serverTime: '', conflict: { reason: 'prompt_replaced', currentRevision: 2, current: { revision: 2 }, submitted: env.payload } } }
    : mode === 'reject'
      ? { status: 422, body: { operationId: env.operationId, entityId: env.entityId, status: 'rejected', changedIds: [], serverTime: '', errors: [{ field: 'session.seconds', rule: 'range', message: 'Too long' }] } }
      : applied(env))
  const s = client(t)
  const r = run([step(0), step(1)])
  const a = await s.complete(r, r.steps[0], 'paper', null, 8)
  await s.flush()
  assert.equal(await s.remoteState(a.key), 'conflict')
  const [c] = await s.outbox()
  assert.equal(c.conflict.reason, 'prompt_replaced')
  assert.ok(c.conflict.submitted && c.conflict.current, 'both versions kept')
  assert.equal((await s.locals()).length, 1, 'the phone version stays')

  mode = 'reject'
  const b = await s.complete(r, r.steps[1], 'obsidian', null, 9)
  await s.flush()
  assert.equal(await s.remoteState(b.key), 'rejected')
  const rejectedOp = (await s.outbox()).find(i => i.localKey === b.key).operationId
  mode = 'ok'
  await s.repairMinutes(b.key, 7)
  await s.flush()
  assert.equal(await s.remoteState(b.key), 'synced')
  const last = t.sent.at(-1)
  assert.notEqual(last.operationId, rejectedOp)
  assert.equal(last.payload.session.seconds, 420)
})

test('sign-in expiry pauses delivery and keeps the work', async () => {
  const t = fakeTransport(() => ({ status: 401, body: null }))
  const s = client(t)
  const r = run([step(0), step(1)])
  const a = await s.complete(r, r.steps[0], 'paper', null, null)
  await s.complete(r, r.steps[1], 'paper', null, null)
  await s.flush()
  assert.equal(t.sent.length, 1, 'stops at the first 401')
  assert.equal(s.status.paused.reason, 'auth')
  assert.equal(await s.remoteState(a.key), 'paused')
  assert.equal((await s.outbox()).length, 2)
})

test('undo of an unsent completion drops it: it is never replayed', async () => {
  const t = fakeTransport(env => applied(env))
  const s = client(t)
  const realFlush = s.flush
  s.flush = async () => {} // offline: nothing attempted yet
  const r = run([step(0)])
  const a = await s.complete(r, r.steps[0], 'paper', null, 8)
  assert.equal(await s.undo(a.key), 'dropped')
  s.flush = realFlush
  await s.flush()
  assert.equal(t.sent.length, 0)
  assert.equal((await s.locals()).length, 0)
  assert.equal((await s.outbox()).length, 0)
  assert.equal(nextStepFor(r, await s.locals()).stepId, 'step-0')
})

test('undo after a send waits for the receipt and names the accepted completion', async () => {
  const t = fakeTransport(env => env.kind === 'step.complete'
    // Another device finished first: the service answers with its completion.
    ? { status: 200, body: { operationId: env.operationId, entityId: 'other-completion', status: 'duplicate', revision: 1, changedIds: [], serverTime: '', completion: { completionId: 'other-completion', runId: 'run-1', stepId: 'step-0', stepRevision: 1, generation: 0, state: 'active', responseId: null } } }
    : applied(env, { revision: 2 }))
  const s = client(t)
  const r = run([step(0)])
  t.down = true
  const a = await s.complete(r, r.steps[0], 'paper', null, 8)
  await s.flush() // attempted once: may have reached the server
  assert.equal(await s.undo(a.key), 'queued')
  t.down = false
  for (const it of await s.outbox()) await s.db.write([{ store: 'outbox', key: it.operationId, value: { ...it, nextAt: 0 } }])
  await s.flush()
  const undo = t.sent.find(e => e.kind === 'step.undo')
  assert.equal(undo.entityId, 'other-completion')
  assert.equal(undo.expectedRevision, 1)
  assert.ok(t.sent.findIndex(e => e.kind === 'step.complete') < t.sent.indexOf(undo))
})

test('once sent, a new estimate becomes session.correct against the receipt\'s session revision', async () => {
  const t = fakeTransport(env => applied(env, env.kind === 'step.complete'
    ? { completion: { completionId: env.entityId, runId: 'run-1', stepId: 'step-0', stepRevision: 1, generation: 0, state: 'active', responseId: null }, session: { sessionId: env.payload.session.sessionId, revision: 1, state: 'active', primaryInstrument: 'writing', tags: ['writing'], localDate: '2026-12-19', recordedSeconds: null, estimated: true } }
    : { revision: 2 }))
  const s = client(t)
  const r = run([step(0)])
  t.down = true
  const a = await s.complete(r, r.steps[0], 'paper', null, null)
  await s.flush() // attempted while offline: the body is now frozen
  t.down = false
  for (const it of await s.outbox()) await s.db.write([{ store: 'outbox', key: it.operationId, value: { ...it, nextAt: 0 } }])
  await s.flush()
  await s.setMinutes(a.key, 6)
  await s.flush()
  const correct = t.sent.find(e => e.kind === 'session.correct')
  assert.equal(correct.entityId, a.sessionId)
  assert.equal(correct.expectedRevision, 1)
  assert.equal(correct.payload.editedTotalSeconds, 360)
  await assert.rejects(() => s.setMinutes(a.key, null), /not cleared/)
})

test('an unsent completion changes its own seconds instead of adding a correction', async () => {
  const db = new MemoryDb('d')
  const t = fakeTransport(env => applied(env))
  const s = client(t, db)
  s.flush = async () => {} // keep it unsent
  const r = run([step(0)])
  const a = await s.complete(r, r.steps[0], 'paper', null, null)
  await s.setMinutes(a.key, 8)
  const items = await s.outbox()
  assert.equal(items.length, 1)
  assert.equal(items[0].envelope.payload.session.seconds, 480)
})

// ------------------------------------------------------------ owners

test('a different owner signing in stops delivery; another owner\u2019s items are never sent', async () => {
  const t = fakeTransport(env => applied(env), { ...fixture('capabilities.json'), ownerId: 'owner-b', destinationId: 'dest-1' })
  const db = new MemoryDb('ghostie-writing:owner-a:dest-1')
  const s = client(t, db)
  s.flush = async () => {}
  const r = run([step(0)])
  await s.complete(r, r.steps[0], 'paper', null, 8)
  assert.equal(await s.refreshCapabilities(), 'owner_changed')
  delete s.flush
  await WritingSync.prototype.flush.call(s)
  assert.equal(t.sent.length, 0)
  assert.equal((await s.outbox()).length, 1, 'kept for owner A')

  // A client for owner B on the same storage sees none of owner A's pending work.
  const b = client(fakeTransport(env => applied(env)), db, { ownerId: 'owner-b', destinationId: 'dest-1' })
  assert.equal((await b.outbox()).length, 0)
  await b.flush()
  assert.equal(b.transport.sent.length, 0)
})

// ------------------------------------------------------------ pull

test('a failed cache write leaves neither the run nor the cursor', async () => {
  const t = fakeTransport(env => applied(env))
  const s = client(t)
  t.pages.prompts = () => ({ status: 200, body: { scope: 'prompts', items: [{ phase: 'snapshot', entityKind: 'run', entityId: 'run-1', revision: 3, op: 'upsert', data: run([step(0)]) }], nextCursor: 'p1', hasMore: false } })
  s.cache.failWrites = 1
  await assert.rejects(() => s.pull('prompts'))
  assert.equal(await s.cache.get('cursors', 'prompts'), undefined)
  assert.equal((await s.runs()).length, 0)
  assert.ok(await s.pull('prompts'))
  assert.equal(await s.cache.get('cursors', 'prompts'), 'p1')
  assert.equal((await s.runs()).length, 1)
})

test('an expired cursor restarts from a snapshot and keeps local work', async () => {
  const t = fakeTransport(env => applied(env))
  const s = client(t)
  await s.cache.write([{ store: 'cursors', key: 'prompts', value: 'stale' }])
  s.flush = async () => {}
  const r = run([step(0)])
  await s.complete(r, r.steps[0], 'paper', null, null)
  t.pages.prompts = cursor => cursor === 'stale'
    ? { status: 410, body: { error: 'cursor_expired', message: 'Refresh' } }
    : { status: 200, body: { scope: 'prompts', items: [], nextCursor: 'fresh', hasMore: false } }
  assert.ok(await s.pull('prompts'))
  assert.deepEqual(t.pulls.map(p => p.cursor), ['stale', null])
  assert.equal(await s.cache.get('cursors', 'prompts'), 'fresh')
  assert.equal((await s.outbox()).length, 1)
})

// ------------------------------------------------------------ captures and Studio

test('a capture is local only: no minutes, no completion, nothing sent', async () => {
  const t = fakeTransport(env => applied(env))
  const s = client(t)
  await s.capture('page', 'Notebook 2, p. 14', 'run-1', 'step-0')
  await s.capture('line', 'a line that arrived', null, null)
  assert.equal((await s.outbox()).length, 0)
  assert.equal((await s.locals()).length, 0)
  assert.equal(t.sent.length, 0)
})

test('sending a favourite twice makes one candidate with one delivery id', async () => {
  const t = fakeTransport(env => applied(env))
  t.down = true
  const s = client(t)
  const c = await s.capture('line', 'a line that arrived', 'run-1', 'step-0')
  await s.sendToStudio(c.id, 'Sharper image')
  await s.sendToStudio(c.id, 'Sharper image')
  const items = await s.outbox()
  assert.equal(items.length, 1)
  assert.equal(items[0].envelope.kind, 'candidate.send')
  assert.equal(items[0].envelope.payload.ideaId, c.id)
  assert.equal(items[0].envelope.payload.targetSongId, null)
  t.down = false
  await s.db.write([{ store: 'outbox', key: items[0].operationId, value: { ...items[0], nextAt: 0 } }])
  await s.flush()
  const sends = t.sent.filter(e => e.kind === 'candidate.send')
  assert.ok(sends.every(e => e.operationId === items[0].operationId))
  assert.equal((await s.captures())[0].candidateState, 'awaiting_audition')
})

// ------------------------------------------------------------ contract copies

test('the phone ships the contract catalogue unchanged', () => {
  const contract = JSON.parse(readFileSync(new URL('../../api/PersonalDashboard.Api/Contracts/PractiseHubV2/catalogue/writing-catalogue.v1.json', import.meta.url), 'utf8'))
  const phone = JSON.parse(readFileSync(new URL('../src/ghostie/writing/writing-catalogue.v1.json', import.meta.url), 'utf8'))
  assert.deepEqual(phone, contract)
})

test('envelopes have exactly the fixture fields', async () => {
  const t = fakeTransport(env => applied(env))
  t.down = true
  const s = client(t)
  const r = run([step(0)])
  await s.complete(r, r.steps[0], 'paper', null, 8)
  const [item] = await s.outbox()
  const f = fixture('step.complete.request.json')
  assert.deepEqual(Object.keys(item.envelope).sort(), Object.keys(f).sort())
  assert.deepEqual(Object.keys(item.envelope.payload).sort(), Object.keys(f.payload).sort())
  assert.deepEqual(Object.keys(item.envelope.payload.session).sort(), Object.keys(f.payload.session).sort())
  assert.equal(completionKey('a', 'b'), 'a:b')
})
