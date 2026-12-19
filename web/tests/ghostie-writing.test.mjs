import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import {
  activeRun,
  BOOK_CURRICULA,
  buildContinuationDraft,
  buildOneOffDraft,
  buildPivotDraft,
  classify,
  completionLabel,
  conflictCompareLines,
  copyText,
  copyworkPromptView,
  CRAFT_DRILLS,
  currentStep,
  explainPreferenceInfluence,
  filterHistoryEntries,
  FIVE_ANGLES_FIELDS,
  formatHonestSummary,
  isCritiqueHidden,
  makePreview,
  neverDispatched,
  obsidianHref,
  parseMinutes,
  PREF_KEYS,
  previewValid,
  rankNextExercise,
  readBriefing,
  receiptView,
  savedExerciseTitle,
} from '../src/ghostie/writing/model.ts'
import { MemoryDb } from '../src/ghostie/writing/store.ts'
import { WritingSync, completionKey, draftKey, nextStepFor } from '../src/ghostie/writing/sync.ts'
import {
  canCritiqueSong,
  createBuffer,
  editSongBuffer,
  reconcileSongBuffers,
  setCritiqueApproval,
  undoSongBuffer,
} from '../src/pages/writing/songBuffers.ts'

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
    sent: [], pulls: [], down: false, lostReply: false, pages: {},
    async capabilities() { if (t.down) throw new TypeError('offline'); return { status: 200, body: caps } },
    async changes(scope, cursor) {
      if (t.down) throw new TypeError('offline')
      t.pulls.push({ scope, cursor })
      const f = t.pages[scope]
      return f ? f(cursor) : { status: 200, body: { scope, items: [], nextCursor: `${scope}-c`, hasMore: false } }
    },
    async command(env) {
      t.sent.push(structuredClone(env))
      if (t.down) throw new TypeError('offline')
      if (t.lostReply) { const err = new Error('The operation timed out'); err.name = 'TimeoutError'; throw err }
      return answer(env)
    },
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
  const a = await s.complete(r, r.steps[0], 'paper', null, 8)
  await s.flush()
  assert.equal(await s.undo(a.key), 'queued')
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
  const a = await s.complete(r, r.steps[0], 'paper', null, null)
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

// ------------------------------------------------------------ M02–M20 & Song Anvil proofs

test('capabilities.json carries catalogueVersion matching writing-catalogue.v1.json', () => {
  const caps = fixture('capabilities.json')
  const cat = JSON.parse(readFileSync(new URL('../src/ghostie/writing/writing-catalogue.v1.json', import.meta.url), 'utf8'))
  assert.equal(caps.catalogueVersion, 'writing-catalogue.v1')
  assert.equal(caps.catalogueVersion, cat.catalogueVersion)
})

test('all four modes update the single completion button label cleanly', () => {
  assert.equal(completionLabel('paper'), 'Done on paper')
  assert.equal(completionLabel('obsidian'), 'Done in Obsidian')
  assert.equal(completionLabel('typed'), 'Done writing')
  assert.equal(completionLabel('listening'), 'Done listening')
})

test('M02: Writing history filters by date, programme, skill, song and medium with honest counts', () => {
  const entries = [
    { id: '1', kind: 'challenge_step', date: '2026-12-17', occurredAt: '', title: 'A', programmeId: 'restart-7', runId: 'r1', purpose: 'Restart', purposeGroup: 'Restart', day: 1, totalDays: 7, area: 'observation_ideas', medium: 'paper', sessionId: 's1', sessionRevision: 1, recordedSeconds: 480, creditedMinutes: 8, untimed: false, estimated: true, state: 'active', source: 'phone', songId: null, songTitle: null, reasons: [], legacyGap: null, overlapReview: null, candidateState: null, decisionNote: null },
    { id: '2', kind: 'challenge_step', date: '2026-12-18', occurredAt: '', title: 'B', programmeId: 'restart-7', runId: 'r1', purpose: 'Restart', purposeGroup: 'Restart', day: 2, totalDays: 7, area: 'imagery_wordcraft', medium: 'obsidian', sessionId: 's2', sessionRevision: 1, recordedSeconds: null, creditedMinutes: 0, untimed: true, estimated: true, state: 'active', source: 'phone', songId: null, songTitle: null, reasons: ['duration_unknown'], legacyGap: null, overlapReview: null, candidateState: null, decisionNote: null },
    { id: '3', kind: 'challenge_step', date: '2026-12-19', occurredAt: '', title: 'C', programmeId: 'hooks-7', runId: 'r2', purpose: 'Hooks', purposeGroup: 'Sharpen', day: 1, totalDays: 7, area: 'hooks_central_line', medium: 'listening', sessionId: 's3', sessionRevision: 1, recordedSeconds: null, creditedMinutes: 0, untimed: true, estimated: true, state: 'active', source: 'phone', songId: 'song-1', songTitle: 'Harbour', reasons: ['duration_unknown'], legacyGap: null, overlapReview: null, candidateState: null, decisionNote: null },
  ]
  assert.equal(formatHonestSummary(3, 8, 2), '3 days done · 8 minutes reported · 2 sessions untimed')
  assert.equal(filterHistoryEntries(entries, { medium: 'paper' }).length, 1)
  assert.equal(filterHistoryEntries(entries, { programmeId: 'restart-7' }).length, 2)
  assert.equal(filterHistoryEntries(entries, { area: 'hooks_central_line' })[0].id, '3')
  assert.equal(filterHistoryEntries(entries, { songId: 'song-1' })[0].id, '3')
  assert.equal(filterHistoryEntries(entries, { dateFrom: '2026-12-18', dateTo: '2026-12-18' })[0].id, '2')
})

test('M03: suggestLyrics defaults off; forgetting a preference leaves completed challenge days intact', async () => {
  const t = fakeTransport(env => applied(env, { revision: env.expectedRevision + 1 }))
  const s = client(t)
  const r = run([step(0), step(1)])
  await s.complete(r, r.steps[0], 'paper', null, 10)
  await s.flush()

  assert.equal(readBriefing(await s.preferences()).suggestLyrics, false)
  const pref = await s.setPreference(PREF_KEYS.focus, 'hooks')
  await s.flush()
  assert.equal(readBriefing(await s.preferences()).focus, 'hooks')
  assert.ok(explainPreferenceInfluence(await s.preferences()).some(x => x.includes('hooks')))

  await s.forgetPreference(pref.id)
  await s.flush()
  assert.equal(readBriefing(await s.preferences()).focus, null)
  assert.equal((await s.locals())[0].state, 'done', 'completed challenge days stay intact after forgetting preference')
})

test('M04: one-off creation and Creative Ignition continuation (2 manual untimed days + 5 lyric days)', async () => {
  const cat = JSON.parse(readFileSync(new URL('../src/ghostie/writing/writing-catalogue.v1.json', import.meta.url), 'utf8'))
  const oneOff = buildOneOffDraft({ kind: 'catalogue', step: cat.programmes[1].steps[0] })
  assert.equal(oneOff.runKind, 'one_off')
  assert.equal(oneOff.steps.length, 1)
  assert.equal(oneOff.steps[0].minutes, 12)

  const ignition = buildContinuationDraft({
    title: 'Creative Ignition',
    completedDays: 2,
    totalDays: 7,
    focus: 'hooks',
    priorRangeLabel: '10–15 min',
    reviewRule: 'Day 7 review',
    catalogue: cat,
  })
  assert.equal(ignition.steps.length, 7)
  assert.equal(ignition.steps[0].promptText, null, 'never fabricates missing past prompts')
  assert.equal(ignition.steps[2].promptRef, 'hooks.0')

  const t = fakeTransport(env => applied(env))
  t.down = true
  const s = client(t)
  const started = await s.startContinuationRun(ignition, 'prev-ignition', cat.catalogueVersion)
  const next = nextStepFor(started, await s.locals())
  assert.equal(next.position, 2, 'opens directly on Day 3 after retaining Days 1–2')
  const locals = await s.locals()
  assert.ok(locals.every(l => l.minutes === null), 'never fabricates minutes for manual checkpoints')
})

test('M05 & M07: 5-min budget with 12-min step open chooses a short drill without closing the 12-min step; rest suggests silent work', () => {
  const cat = JSON.parse(readFileSync(new URL('../src/ghostie/writing/writing-catalogue.v1.json', import.meta.url), 'utf8'))
  const r = run([step(0, { promptRef: 'hooks.0', minutes: 12, reviewGate: 'Day 7 review' }), step(1)])

  const fiveMin = rankNextExercise({ run: r, locals: [], time: '5m', catalogue: cat })
  assert.equal(fiveMin.kind, 'short_drill')
  assert.equal(fiveMin.completesChallengeStep, false)

  const rest = rankNextExercise({ run: r, locals: [], time: '8_12m', restState: true, catalogue: cat })
  assert.equal(rest.kind, 'silent_prep')
  assert.equal(rest.completesChallengeStep, false)

  assert.equal(isCritiqueHidden(r, r.steps[0], []), true, 'delayed-review challenge hides critique during generation')
})

test('M20.1: 7-day 10-min -> 2 done -> pivot remaining 5 -> offline Day 3 on paper (8m) -> reconnect twice -> edit 8 to 6 -> reopen -> undo -> untimed repeat', async () => {
  const cat = JSON.parse(readFileSync(new URL('../src/ghostie/writing/writing-catalogue.v1.json', import.meta.url), 'utf8'))
  const restart = cat.programmes.find(p => p.programmeId === 'restart-7')
  const db = new MemoryDb('ghostie-writing:owner-a:dest-1')
  let serverRunRevision = 0
  let serverSessionRevision = 0
  let serverCompRevision = 0

  const t = fakeTransport(env => {
    if (env.kind === 'run.start' || env.kind === 'run.pivot') {
      serverRunRevision++
      return applied(env, { revision: serverRunRevision })
    }
    if (env.kind === 'step.complete') {
      serverCompRevision = 1
      serverSessionRevision = 1
      return applied(env, {
        revision: 1,
        completion: { completionId: env.entityId, runId: env.payload.runId, stepId: env.payload.stepId, stepRevision: env.payload.stepRevision, generation: env.payload.generation, state: 'active', responseId: null },
        session: env.payload.session ? { sessionId: env.payload.session.sessionId, revision: 1, state: 'active', primaryInstrument: 'writing', tags: ['writing'], localDate: '2026-12-19', recordedSeconds: env.payload.session.seconds, estimated: true } : null,
      })
    }
    if (env.kind === 'session.correct') {
      serverSessionRevision++
      return applied(env, { revision: serverSessionRevision })
    }
    if (env.kind === 'step.undo') {
      serverCompRevision++
      return applied(env, { revision: serverCompRevision })
    }
    return applied(env)
  })

  const s = new WritingSync({ db, cache: db, transport: t, owner: OWNER, deviceId: 'phone-test', clock, newId })
  const started = await s.startRun(restart, 'preview-start', cat.catalogueVersion)
  await s.flush()

  // Complete Days 1 and 2.
  const r1 = (await s.runs())[0]
  await s.complete(r1, nextStepFor(r1, await s.locals()), 'paper', null, 10)
  await s.complete(r1, nextStepFor(r1, await s.locals()), 'paper', null, 10)
  await s.flush()

  // Pivot remaining 5 days to lyric hooks, keeping Days 1–2 intact.
  const pivotPlan = buildPivotDraft(r1, (await s.locals()).map(l => ({ runId: l.runId, stepId: l.stepId, state: l.state })), 'hooks', cat)
  assert.equal(pivotPlan.keptSteps.length, 2)
  assert.equal(pivotPlan.replacementSteps.length, 5)
  const pivoted = await s.pivotRun({ ...r1, revision: serverRunRevision }, 'preview-pivot', pivotPlan.replacementSteps, 'Focus on lyrics', cat.catalogueVersion)
  await s.flush()

  // Offline Day 3 on paper with 8 minutes -> reconnect twice.
  t.down = true
  const day3Step = nextStepFor(pivoted, await s.locals())
  assert.equal(day3Step.position, 2)
  assert.equal(day3Step.revision, 2)
  const day3Local = await s.complete(pivoted, day3Step, 'paper', 'Notebook p. 7', 8)
  await s.flush() // offline attempt 1
  assert.equal(await s.remoteState(day3Local.key), 'pending')

  t.down = false
  for (const it of await s.outbox()) await db.write([{ store: 'outbox', key: it.operationId, value: { ...it, nextAt: 0 } }])
  await s.flush()
  await s.flush() // reconnect twice: no second completion sent!
  assert.equal(await s.remoteState(day3Local.key), 'synced')
  assert.equal(nextStepFor(pivoted, await s.locals()).position, 3, 'Day 4 is next')

  // Edit 8 minutes to 6 minutes.
  await s.setMinutes(day3Local.key, 6)
  await s.flush()
  const corr = t.sent.find(e => e.kind === 'session.correct')
  assert.equal(corr.payload.editedTotalSeconds, 360)

  // Reopen a brand-new client instance on the same storage (simulating clear chat / app restart) and undo once.
  const reopened = new WritingSync({ db, cache: db, transport: t, owner: OWNER, deviceId: 'phone-test', clock, newId })
  await reopened.load()
  assert.equal(await reopened.undo(day3Local.key), 'queued')
  await reopened.flush()
  assert.equal(t.sent.filter(e => e.kind === 'step.undo').length, 1)
  assert.equal(nextStepFor(pivoted, await reopened.locals()).position, 2, 'Day 3 reopened after undo')

  // Repeat untimed: blank duration stays null/unknown, never zero.
  const untimedLocal = await reopened.complete(pivoted, { ...day3Step, generation: 1 }, 'paper', null, null)
  await reopened.flush()
  const lastComplete = t.sent.filter(e => e.kind === 'step.complete').at(-1)
  assert.equal(lastComplete.payload.session.seconds, null)
  assert.equal(untimedLocal.minutes, null)
})

test('M20.3: Five Angles 12-min offline partial lock/reopen -> 5 angles + favourite -> candidate double-send -> Studio kept decision', async () => {
  const cat = JSON.parse(readFileSync(new URL('../src/ghostie/writing/writing-catalogue.v1.json', import.meta.url), 'utf8'))
  const hooks = cat.programmes.find(p => p.programmeId === 'hooks-7')
  const db = new MemoryDb('ghostie-writing:owner-a:dest-1')
  const t = fakeTransport(env => applied(env))
  t.down = true

  const s1 = new WritingSync({ db, cache: db, transport: t, owner: OWNER, deviceId: 'phone-test', clock, newId })
  const r = await s1.startRun(hooks, 'prev-hooks', cat.catalogueVersion)
  const step1 = r.steps[0]
  assert.equal(step1.minutes, 12)
  assert.equal(FIVE_ANGLES_FIELDS.length, 5)

  // Write 2 angles offline, lock/close phone, reopen fresh client and verify partial draft survived.
  const dKey = draftKey(r.id, step1.stepId, step1.revision)
  await s1.saveDraft(dKey, 'typed', '', { angles: { direct: 'We stayed too late', image: 'Salt on the speaker grille' } })

  const s2 = new WritingSync({ db, cache: db, transport: t, owner: OWNER, deviceId: 'phone-test', clock, newId })
  const restored = await s2.draft(dKey)
  assert.equal(restored.angles.image, 'Salt on the speaker grille')

  // Complete remaining 3 angles, star 'crowd', save responses and complete Day 1.
  const fullAngles = {
    ...restored.angles,
    symbol: 'The last ferry bell',
    crowd: 'Hold the harbour line',
    natural: 'I wasn’t ready to leave yet',
  }
  let favResp = null
  for (const f of FIVE_ANGLES_FIELDS) {
    const sr = await s2.saveFieldResponse(r, step1, f.id, 'typed', fullAngles[f.id], f.id === 'crowd')
    if (f.id === 'crowd') favResp = sr
  }
  await s2.complete(r, step1, 'typed', null, 12, favResp.id)

  // Send favourite line twice while offline -> single candidate.send operation.
  const cap = await s2.capture('line', fullAngles.crowd, r.id, step1.stepId)
  await s2.sendToStudio(cap.id, 'Chorus lift')
  await s2.sendToStudio(cap.id, 'Chorus lift')
  assert.equal((await s2.outbox()).filter(i => i.envelope.kind === 'candidate.send').length, 1)

  // Reconnect and sync -> awaiting_audition; then Studio publishes 'kept' decision -> visible on phone!
  t.down = false
  for (const it of await s2.outbox()) await db.write([{ store: 'outbox', key: it.operationId, value: { ...it, nextAt: 0 } }])
  await s2.flush()
  const sentCap = (await s2.captures())[0]
  assert.equal(sentCap.candidateState, 'awaiting_audition')

  t.pages.candidates = () => ({
    status: 200,
    body: {
      scope: 'candidates',
      items: [{
        phase: 'change',
        entityKind: 'candidate',
        entityId: sentCap.sent.candidateId,
        revision: 2,
        op: 'upsert',
        data: { id: sentCap.sent.candidateId, revision: 2, ideaId: sentCap.id, state: 'kept', decisionNote: 'Won blind A/B chorus check' },
      }],
      nextCursor: 'cand-2',
      hasMore: false,
    },
  })
  await s2.pull('candidates')
  const decidedCap = (await s2.captures())[0]
  assert.equal(decidedCap.candidateState, 'kept')
  assert.equal(decidedCap.decisionNote, 'Won blind A/B chorus check')
})

test('M17 & M18: book checkpoints award unit once; delayed Copywork never leaks source early; short drill leaves open challenge day open', async () => {
  let now = new Date('2026-12-19T20:00:00Z')
  const tickClock = { now: () => now, localDate: () => '2026-12-19', timeZone: () => 'Europe/Dublin' }
  const t = fakeTransport(env => applied(env))
  const s = new WritingSync({ db: new MemoryDb('d'), cache: new MemoryDb('c'), transport: t, owner: OWNER, deviceId: 'phone-test', clock: tickClock, newId })

  const r = run([step(0, { minutes: 12 }), step(1)])
  await s.cache.write([{ store: 'runs', key: r.id, value: r }])

  // Book checkpoint: pause 10-min stage at 90s, then complete -> unit session awarded once even if saved again.
  const unit = BOOK_CURRICULA[0]
  const stage2 = unit.stages[1]
  assert.equal(unit.stages[2].audioRequired, true, 'audio stage is reserved for desktop')
  const paused = await s.saveBookCheckpoint({ bookId: unit.bookId, unitId: unit.unitId, stageId: stage2.stageId, fieldId: stage2.fieldId, remainingSeconds: 90, text: 'Box 1' })
  assert.equal(paused.remainingSeconds, 90)
  await s.saveBookCheckpoint({ bookId: unit.bookId, unitId: unit.unitId, stageId: stage2.stageId, fieldId: stage2.fieldId, remainingSeconds: 0, text: 'Boxes 1-3', awardMinutesOnComplete: 17 })
  await s.saveBookCheckpoint({ bookId: unit.bookId, unitId: unit.unitId, stageId: stage2.stageId, fieldId: stage2.fieldId, remainingSeconds: 0, text: 'Boxes 1-3', awardMinutesOnComplete: 17 })
  await s.flush()
  assert.equal(t.sent.filter(e => e.kind === 'session.save' && e.payload.source === 'ghostie_book').length, 1, 'unit + warm-up awarded once')

  // Delayed Copywork: source stays hidden during cooling AND when due until reconstruction is submitted!
  const cwDrill = CRAFT_DRILLS.find(d => d.id === 'delayed-copywork')
  const card = await s.createCopyworkCard('Study Verse', 'THE-SECRET-SOURCE-STANZA', '4 lines, ABAB, harbour turn', 60)
  const coolingView = copyworkPromptView(card, now.getTime())
  assert.equal(coolingView.status, 'cooling')
  assert.equal(coolingView.revealedSource, null)
  await assert.rejects(() => s.submitCopyworkReconstruction(card.id, 'Too early', cwDrill, 5), /still cooling/)

  now = new Date('2026-12-19T21:05:00Z')
  const dueView = copyworkPromptView(card, now.getTime())
  assert.equal(dueView.status, 'due')
  assert.equal(dueView.revealedSource, null, 'still hidden while reconstructing')

  const completedCard = await s.submitCopyworkReconstruction(card.id, 'My reconstructed stanza', cwDrill, 5)
  const afterView = copyworkPromptView(completedCard, now.getTime())
  assert.equal(afterView.status, 'completed')
  assert.equal(afterView.revealedSource, 'THE-SECRET-SOURCE-STANZA')

  // Short drill saved its own record and NEVER completed the open challenge day!
  assert.equal((await s.locals()).length, 0)
  assert.equal(nextStepFor(r, await s.locals()).stepId, 'step-0')
})

test('M14 & M15 / M20.4: Song Anvil keeps independent dirty buffers across saves, undo, concurrent conflict and critique gate', () => {
  const songA = { id: 1, revision: 1, stage: 'anvil', title: 'Song A', centralLine: 'Hook A', currentLyricsText: 'Verse A1', notes: 'Note A', humanNotes: 'Note A' }
  const songB = { id: 2, revision: 1, stage: 'anvil', title: 'Song B', centralLine: 'Hook B', currentLyricsText: 'Verse B1', notes: 'Note B', humanNotes: 'Note B' }

  let buffers = reconcileSongBuffers({}, [songA, songB])
  // Edit both Song A and Song B independently.
  buffers = editSongBuffer(buffers, songA, { lyrics: 'Verse A2 (edited)' })
  buffers = editSongBuffer(buffers, songB, { lyrics: 'Verse B2 (unsaved work in progress)' })
  assert.equal(buffers[1].dirty, true)
  assert.equal(buffers[2].dirty, true)

  // Save Song A -> server returns fresh overview with Song A at Rev 2 and Song B still at Rev 1.
  const songASaved = { ...songA, revision: 2, currentLyricsText: 'Verse A2 (edited)' }
  buffers = reconcileSongBuffers(buffers, [songASaved, songB], 1)
  assert.equal(buffers[1].saveState, 'saved')
  assert.equal(buffers[1].baseRevision, 2)
  assert.equal(buffers[2].dirty, true, 'Song B dirty flag preserved across Song A save & refresh')
  assert.equal(buffers[2].fields.lyrics, 'Verse B2 (unsaved work in progress)', 'Song B unsaved lyrics survived refresh!')

  // Critique requires exact saved draft + explicit approval for that revision.
  assert.equal(canCritiqueSong(buffers[2], songB).ok, false, 'dirty buffer cannot run critique')
  assert.equal(canCritiqueSong(buffers[1], songASaved).ok, false, 'saved buffer still needs explicit approval')
  buffers = setCritiqueApproval(buffers, songASaved, true)
  assert.equal(canCritiqueSong(buffers[1], songASaved).ok, true)
  buffers = editSongBuffer(buffers, songASaved, { lyrics: 'Verse A3' })
  assert.equal(canCritiqueSong(buffers[1], songASaved).ok, false, 'newer edit invalidates critique approval')
  buffers = undoSongBuffer(buffers, 1)
  assert.equal(buffers[1].fields.lyrics, 'Verse A2 (edited)', 'undo restores previous snapshot')

  // Concurrent edit from desktop advances Song B to Rev 2 while Song B is still dirty locally -> conflict with both versions preserved!
  const songBRemote = { ...songB, revision: 2, currentLyricsText: 'Desktop competing Verse B' }
  buffers = reconcileSongBuffers(buffers, [songASaved, songBRemote])
  assert.equal(buffers[2].saveState, 'conflict')
  assert.equal(buffers[2].fields.lyrics, 'Verse B2 (unsaved work in progress)')
  assert.equal(buffers[2].conflictServer.currentLyricsText, 'Desktop competing Verse B')
})

test('conflict receipt title stays on the locally saved exercise, not the service replacement', () => {
  const cat = JSON.parse(readFileSync(new URL('../src/ghostie/writing/writing-catalogue.v1.json', import.meta.url), 'utf8'))
  const local = { promptRef: 'hooks.2', day: 3, stepRevision: 1 }
  const replacedLive = { promptRef: 'prosody.0', revision: 2 }
  assert.equal(savedExerciseTitle(cat, local), 'Chiasmus')
  assert.notEqual(savedExerciseTitle(cat, local), savedExerciseTitle(cat, { promptRef: replacedLive.promptRef, day: 3 }))
  assert.equal(`${savedExerciseTitle(cat, local)} saved`, 'Chiasmus saved')
})

test('ConflictPanel names both human prompt titles and never raw promptRef ids', () => {
  const cat = JSON.parse(readFileSync(new URL('../src/ghostie/writing/writing-catalogue.v1.json', import.meta.url), 'utf8'))
  const compare = conflictCompareLines({
    catalogue: cat,
    local: { promptRef: 'hooks.2', day: 3, mode: 'paper', minutes: null },
    current: { stepId: 'step-2', revision: 2, promptRef: 'prosody.0', minutes: 10 },
    currentRevision: 2,
  })
  assert.equal(compare.localTitle, 'Chiasmus')
  assert.equal(compare.serviceTitle, 'Stress map')
  assert.match(compare.localLine, /Chiasmus/)
  assert.match(compare.serviceLine, /Stress map/)
  assert.doesNotMatch(compare.localLine, /hooks\.2|prosody\.0/)
  assert.doesNotMatch(compare.serviceLine, /hooks\.2|prosody\.0/)
})

test('offline never-dispatched completion keeps attempts at 0', async () => {
  const t = fakeTransport(env => applied(env))
  const s = client(t)
  const r = run([step(0)])
  t.down = true
  const a = await s.complete(r, r.steps[0], 'paper', null, null)
  await s.flush()
  const [it] = await s.outbox()
  assert.equal(it.attempts, 0)
  assert.equal(await s.remoteState(a.key), 'pending')
  assert.equal(neverDispatched(new TypeError('offline')), true)
  const timeout = new Error('The operation timed out')
  timeout.name = 'TimeoutError'
  assert.equal(neverDispatched(timeout), false)
})

test('blank time can be cleared while the completion is still offline and never dispatched', async () => {
  const t = fakeTransport(env => applied(env))
  const s = client(t)
  const r = run([step(0)])
  t.down = true
  const a = await s.complete(r, r.steps[0], 'paper', null, null)
  await s.flush()
  await s.setMinutes(a.key, 8)
  const timed = await s.setMinutes(a.key, null)
  assert.equal(timed.minutes, null)
  const [it] = await s.outbox()
  assert.equal(it.attempts, 0)
  assert.equal(it.envelope.payload.session.seconds, null)
})

test('offline undo drops a never-dispatched completion instead of queuing step.undo', async () => {
  const t = fakeTransport(env => applied(env))
  const s = client(t)
  const r = run([step(0)])
  t.down = true
  const a = await s.complete(r, r.steps[0], 'paper', null, 8)
  await s.flush()
  assert.equal((await s.outbox())[0].attempts, 0)
  assert.equal(await s.undo(a.key), 'dropped')
  t.down = false
  await s.flush()
  assert.equal(t.sent.filter(e => e.kind === 'step.undo').length, 0)
  assert.equal((await s.locals()).length, 0)
  assert.equal((await s.outbox()).length, 0)
})

test('a timeout after dispatch keeps attempts and queues undo after the receipt', async () => {
  const t = fakeTransport(env => applied(env, env.kind === 'step.complete'
    ? { completion: { completionId: env.entityId, runId: 'run-1', stepId: 'step-0', stepRevision: 1, generation: 0, state: 'active', responseId: null }, session: { sessionId: env.payload.session.sessionId, revision: 1, state: 'active', primaryInstrument: 'writing', tags: ['writing'], localDate: '2026-12-19', recordedSeconds: 480, estimated: true } }
    : { revision: 2 }))
  const s = client(t)
  const r = run([step(0)])
  t.lostReply = true
  const a = await s.complete(r, r.steps[0], 'paper', null, 8)
  await s.flush()
  assert.equal((await s.outbox())[0].attempts, 1)
  await assert.rejects(() => s.setMinutes(a.key, null), /not cleared/)
  assert.equal(await s.undo(a.key), 'queued')
})
