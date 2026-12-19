// Ghostie Writing's local-first client: every action is saved on this phone first
// (one atomic write of the local record and its pending command), then an outbox
// delivers one command per request in order (contract §2):
//  - a retry reuses the same operationId and body; the body is frozen once sent;
//  - 409 keeps both versions for review, 422 asks for a field repair (a fix is a new
//    operation), 401/403/426 pause delivery and keep everything;
//  - a successor waits for its parent's receipt, and an undone unsent action is
//    dropped, never replayed;
//  - a pulled page and its cursor are saved in the same write.
// The owner's work lives in that owner's database only, and every item carries the
// owner it was made for: a different owner signing in never sends it.
import { backoffMs, classify, currentStep, dayOf, liveSteps, type LocalSave, type RemoteState } from './model.ts'
import type { LocalDb, Op } from './store.ts'
import type { Capabilities, ChangesPage, CommandEnvelope, CommandReceipt, ConflictReceipt, FieldError, RunStep, RunView, WorkMode } from './types.ts'
import { PROTOCOL_VERSION } from './types.ts'

export type Reply = { status: number; body: unknown; retryAfter?: string | null }
export interface Transport {
  capabilities(): Promise<Reply>
  changes(scope: string, cursor: string | null): Promise<Reply>
  command(env: CommandEnvelope): Promise<Reply>
}

export type Clock = { now: () => Date; localDate: () => string; timeZone: () => string }

/** Fill a field of a not-yet-sent command from its parent's receipt. */
type Fill = { field: 'entityId' | 'expectedRevision'; fromOp: string; path: 'revision' | 'completion.completionId' | 'session.revision' }

export type OutboxItem = {
  operationId: string
  seq: number
  ownerId: string
  destinationId: string
  /** The local record this command belongs to (for its status). */
  localKey: string
  /** Commands for one entity go in order. */
  entityKey: string
  dependsOn: string[]
  fills: Fill[]
  envelope: CommandEnvelope
  /** Greater than zero once it may have reached the server: the body is then frozen. */
  attempts: number
  state: 'pending' | 'conflict' | 'repair'
  nextAt: number
  conflict?: ConflictReceipt | null
  errors?: FieldError[] | null
}

/** One completion made on this phone, from the tap until the service has it. */
export type LocalCompletion = {
  key: string
  ownerId: string
  runId: string
  stepId: string
  stepRevision: number
  generation: number
  day: number
  total: number
  promptRef: string
  mode: WorkMode
  /** Notebook page or a chosen Obsidian reference. Kept on this phone. */
  place: string | null
  /** Blank stays unknown. */
  minutes: number | null
  completionId: string
  sessionId: string
  segmentId: string
  completeOp: string
  state: 'done' | 'undone'
  savedAt: string
  completionRevision?: number
  sessionRevision?: number
}

export type Draft = { key: string; mode: WorkMode; place: string; updatedAt: string }

export type Capture = {
  id: string
  ownerId: string
  kind: 'page' | 'note' | 'line'
  text: string
  runId: string | null
  stepId: string | null
  createdAt: string
  favourite: boolean
  /** One delivery id per idea: sending again reuses it. */
  sent?: { candidateId: string; operationId: string; intendedEffect: string; sentAt: string }
  candidateState?: string
}

export type SyncStatus = { paused: null | { reason: string; message: string }; pending: number; lastPullAt: string | null; online: boolean }

export const completionKey = (runId: string, stepId: string) => `${runId}:${stepId}`
export const draftKey = (runId: string, stepId: string, revision: number) => `${runId}:${stepId}:${revision}`

const PULL_SCOPES = ['prompts', 'candidates'] as const

export class WritingSync {
  readonly db: LocalDb
  /** Runs and cursors: the owner's database when offline use is chosen, otherwise memory. */
  cache: LocalDb
  readonly transport: Transport
  readonly owner: { ownerId: string; destinationId: string }
  readonly deviceId: string
  readonly clock: Clock
  readonly newId: () => string
  grantVersion = 0
  catalogueVersion: string | null = null
  status: SyncStatus = { paused: null, pending: 0, lastPullAt: null, online: true }
  private flushing: Promise<void> | null = null
  private flushAgain = false
  private listeners = new Set<() => void>()

  constructor(o: { db: LocalDb; cache: LocalDb; transport: Transport; owner: { ownerId: string; destinationId: string }; deviceId: string; clock: Clock; newId: () => string }) {
    this.db = o.db; this.cache = o.cache; this.transport = o.transport; this.owner = o.owner
    this.deviceId = o.deviceId; this.clock = o.clock; this.newId = o.newId
  }

  subscribe(fn: () => void) { this.listeners.add(fn); return () => { this.listeners.delete(fn) } }
  private emit() { this.listeners.forEach(fn => fn()) }

  // ------------------------------------------------------------ reads

  /** Runs from the service, plus any run started on this phone that the service has not acknowledged. */
  async runs(): Promise<(RunView & { pendingOp?: string })[]> {
    const served = await this.cache.all<RunView>('runs')
    const mine = (await this.db.all<RunView & { pendingOp?: string }>('runs')).filter(r => !served.some(s => s.id === r.id))
    return [...served, ...mine]
  }
  locals() { return this.db.all<LocalCompletion>('local') }
  outbox() { return this.db.all<OutboxItem>('outbox').then(items => items.filter(i => i.ownerId === this.owner.ownerId).sort((a, b) => a.seq - b.seq)) }
  captures() { return this.db.all<Capture>('captures').then(c => c.sort((a, b) => b.createdAt.localeCompare(a.createdAt))) }
  draft(key: string) { return this.db.get<Draft>('drafts', key) }

  /** The service's view of one local record, kept apart from the local save. */
  async remoteState(localKey: string): Promise<RemoteState> {
    const items = (await this.outbox()).filter(i => i.localKey === localKey)
    if (items.length === 0) return 'synced'
    if (items.some(i => i.state === 'conflict')) return 'conflict'
    if (items.some(i => i.state === 'repair')) return 'rejected'
    if (this.status.paused) return 'paused'
    return 'pending'
  }

  // ------------------------------------------------------------ capabilities

  /**
   * Check who is signed in. A different owner than this client's means the page must
   * switch databases: this client stops and sends nothing more.
   */
  async refreshCapabilities(): Promise<'ok' | 'offline' | 'owner_changed' | 'paused'> {
    let r: Reply
    try { r = await this.transport.capabilities() } catch { this.setOnline(false); return 'offline' }
    this.setOnline(true)
    if (r.status !== 200) {
      const d = classify(r.status, r.body)
      if (d.kind === 'pause') { await this.pause(d.reason, d.message); return 'paused' }
      return 'offline'
    }
    const caps = r.body as Capabilities
    if (caps.ownerId !== this.owner.ownerId || caps.destinationId !== this.owner.destinationId) { await this.pause('owner', 'Signed in as someone else. This phone keeps the earlier work and sends none of it.'); return 'owner_changed' }
    this.grantVersion = caps.grantVersion
    this.catalogueVersion = caps.catalogueVersion
    if (this.status.paused && this.status.paused.reason !== 'owner') await this.resume()
    return 'ok'
  }

  private setOnline(online: boolean) { if (this.status.online !== online) { this.status = { ...this.status, online }; this.emit() } }

  private async pause(reason: string, message: string) {
    this.status = { ...this.status, paused: { reason, message } }
    try { await this.db.write([{ store: 'meta', key: 'paused', value: { reason, message } }]) } catch { /* shown on screen anyway */ }
    this.emit()
  }

  async resume() {
    this.status = { ...this.status, paused: null }
    try { await this.db.write([{ store: 'meta', key: 'paused' }]) } catch { /* in memory still resumes */ }
    this.emit()
  }

  async load() {
    const paused = await this.db.get<{ reason: string; message: string }>('meta', 'paused')
    this.status = { ...this.status, paused: paused ?? null, pending: (await this.outbox()).length }
  }

  // ------------------------------------------------------------ commands

  private envelope(kind: string, entityId: string, expectedRevision: number, payload: Record<string, unknown>): CommandEnvelope {
    return {
      operationId: this.newId(), deviceId: this.deviceId, protocolVersion: PROTOCOL_VERSION, grantVersion: this.grantVersion,
      kind, entityId, expectedRevision, occurredAtUtc: this.clock.now().toISOString(), localDate: this.clock.localDate(),
      timeZone: this.clock.timeZone(), payload,
    }
  }

  private async nextSeq() {
    const n = ((await this.db.get<number>('meta', 'seq')) ?? 0) + 1
    return n
  }

  private item(env: CommandEnvelope, seq: number, localKey: string, entityKey: string, dependsOn: string[] = [], fills: Fill[] = []): OutboxItem {
    return { operationId: env.operationId, seq, ownerId: this.owner.ownerId, destinationId: this.owner.destinationId, localKey, entityKey, dependsOn, fills, envelope: env, attempts: 0, state: 'pending', nextAt: 0 }
  }

  /** Save one change locally, atomically. Resolves only once it is on disk. */
  private async commit(ops: Op[], seq?: number) {
    if (seq !== undefined) ops = [...ops, { store: 'meta', key: 'seq', value: seq }]
    await this.db.write(ops)
    this.status = { ...this.status, pending: (await this.outbox()).length }
    this.emit()
  }

  /** Save the working place while the prompt is open (on change and when hidden). */
  async saveDraft(key: string, mode: WorkMode, place: string) {
    await this.db.write([{ store: 'drafts', key, value: { key, mode, place, updatedAt: this.clock.now().toISOString() } satisfies Draft }])
  }

  /**
   * Done on paper / in Obsidian. Returns the durable local record, or throws when
   * this phone could not save it (the caller keeps the input and shows Save failed).
   */
  async complete(run: RunView & { pendingOp?: string }, step: RunStep, mode: WorkMode, place: string | null, minutes: number | null): Promise<LocalCompletion> {
    const { day, total } = dayOf(run, step)
    const completionId = this.newId(), sessionId = this.newId(), segmentId = this.newId()
    const env = this.envelope('step.complete', completionId, 0, {
      runId: run.id, stepId: step.stepId, stepRevision: step.revision, generation: step.generation, mode, responseId: null,
      // The session always exists so a later estimate corrects it and Undo reverses it once. Blank time stays unknown.
      session: { sessionId, segmentId, seconds: minutes === null ? null : minutes * 60, estimated: true },
    })
    const key = completionKey(run.id, step.stepId)
    const local: LocalCompletion = {
      key, ownerId: this.owner.ownerId, runId: run.id, stepId: step.stepId, stepRevision: step.revision, generation: step.generation,
      day, total, promptRef: step.promptRef, mode, place: place?.trim() || null, minutes, completionId, sessionId, segmentId,
      completeOp: env.operationId, state: 'done', savedAt: this.clock.now().toISOString(),
    }
    const seq = await this.nextSeq()
    await this.commit([
      { store: 'local', key, value: local },
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, key, `completion:${completionId}`, run.pendingOp && (await this.outbox()).some(i => i.operationId === run.pendingOp) ? [run.pendingOp] : []) },
      { store: 'drafts', key: draftKey(run.id, step.stepId, step.revision) },
    ], seq)
    void this.flush()
    return local
  }

  /**
   * Start a catalogue programme from a confirmed preview. The preview id is single-use on
   * the server too; the run is usable on this phone at once and marked pending until acknowledged.
   */
  async startRun(programme: { programmeId: string; title: string; runKind: 'programme' | 'one_off'; steps: { promptRef: string; promptText: string; minutes: number; area: string; stoppingRule: string; reviewGate: string | null; equipment: string[] }[] },
    previewId: string, catalogueVersion: string, replaces: { runId: string; revision: number } | null = null): Promise<RunView> {
    const runId = this.newId()
    const steps = programme.steps.map((s, i) => ({
      stepId: this.newId(), revision: 1, position: i, area: s.area, minutes: s.minutes, stoppingRule: s.stoppingRule,
      reviewGate: s.reviewGate, equipment: s.equipment, promptRef: s.promptRef, promptText: s.promptText,
    }))
    const env = this.envelope('run.start', runId, 0, {
      programmeId: programme.programmeId, programmeVersion: catalogueVersion, purpose: programme.title, runKind: programme.runKind,
      previewId, steps, replacesRunId: replaces?.runId ?? null, catalogueVersion,
    })
    // Replacing the active programme is only ever an explicit choice, naming the run and the revision that was shown.
    if (replaces) env.related = [{ kind: 'run', entityId: replaces.runId, revision: replaces.revision }]
    const run: RunView & { pendingOp: string } = {
      id: runId, revision: 0, programmeId: programme.programmeId, programmeVersion: catalogueVersion, purpose: programme.title,
      runKind: programme.runKind, state: 'active', currentStepId: steps[0]?.stepId ?? null,
      steps: steps.map(s => ({ ...s, state: 'open' as const, generation: 0 })), pendingOp: env.operationId,
    }
    const seq = await this.nextSeq()
    await this.commit([
      { store: 'runs', key: runId, value: run },
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, `run:${runId}`, `run:${runId}`) },
    ], seq)
    void this.flush()
    return run
  }

  /** Correct the estimate on the receipt. Blank is allowed until the completion has been sent. */
  async setMinutes(key: string, minutes: number | null): Promise<LocalCompletion> {
    const local = await this.db.get<LocalCompletion>('local', key)
    if (!local || local.state !== 'done') throw new Error('Nothing to correct.')
    const items = await this.outbox()
    const complete = items.find(i => i.operationId === local.completeOp)
    const next = { ...local, minutes }
    if (complete && complete.attempts === 0) {
      // Not sent yet: change the one pending command instead of adding a correction.
      const env = { ...complete.envelope, payload: { ...complete.envelope.payload, session: { ...(complete.envelope.payload.session as object), seconds: minutes === null ? null : minutes * 60 } } }
      await this.commit([{ store: 'local', key, value: next }, { store: 'outbox', key: complete.operationId, value: { ...complete, envelope: env } }])
      return next
    }
    if (minutes === null) throw new Error('Once sent, the time can be corrected but not cleared.')
    const corrections = items.filter(i => i.entityKey === `session:${local.sessionId}`)
    const unsent = corrections.find(i => i.attempts === 0)
    if (unsent) {
      const env = { ...unsent.envelope, payload: { ...unsent.envelope.payload, editedTotalSeconds: minutes * 60 } }
      await this.commit([{ store: 'local', key, value: next }, { store: 'outbox', key: unsent.operationId, value: { ...unsent, envelope: env } }])
      return next
    }
    const parent = corrections.at(-1)?.operationId ?? (complete ? complete.operationId : null)
    const env = this.envelope('session.correct', local.sessionId, local.sessionRevision ?? 0, { editedTotalSeconds: minutes * 60, segments: null, tags: null, split: null, reason: null, reconcile: null })
    const fills: Fill[] = parent ? [{ field: 'expectedRevision', fromOp: parent, path: parent === local.completeOp ? 'session.revision' : 'revision' }] : []
    const seq = await this.nextSeq()
    await this.commit([
      { store: 'local', key, value: next },
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, key, `session:${local.sessionId}`, parent ? [parent] : [], fills) },
    ], seq)
    void this.flush()
    return next
  }

  /** The notebook page or note reference on the receipt. Kept on this phone only. */
  async setPlace(key: string, place: string): Promise<LocalCompletion> {
    const local = await this.db.get<LocalCompletion>('local', key)
    if (!local) throw new Error('Nothing to change.')
    const next = { ...local, place: place.trim() || null }
    await this.commit([{ store: 'local', key, value: next }])
    return next
  }

  /** Undo the completion. Unsent: drop it (never replay). Possibly sent: send step.undo after its receipt. */
  async undo(key: string): Promise<'dropped' | 'queued'> {
    const local = await this.db.get<LocalCompletion>('local', key)
    if (!local || local.state !== 'done') throw new Error('Nothing to undo.')
    const items = (await this.outbox()).filter(i => i.localKey === key)
    const complete = items.find(i => i.operationId === local.completeOp)
    const dropUnsent: Op[] = items.filter(i => i.attempts === 0 && i.operationId !== local.completeOp).map(i => ({ store: 'outbox', key: i.operationId }))
    if (complete && complete.attempts === 0) {
      await this.commit([{ store: 'local', key }, ...items.map(i => ({ store: 'outbox' as const, key: i.operationId }))])
      return 'dropped'
    }
    const env = this.envelope('step.undo', local.completionId, local.completionRevision ?? 1, { runId: local.runId, stepId: local.stepId, reason: null })
    const fills: Fill[] = complete ? [{ field: 'entityId', fromOp: complete.operationId, path: 'completion.completionId' }, { field: 'expectedRevision', fromOp: complete.operationId, path: 'revision' }] : []
    const seq = await this.nextSeq()
    await this.commit([
      ...dropUnsent,
      { store: 'local', key, value: { ...local, state: 'undone' } satisfies LocalCompletion },
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, key, `completion:${local.completionId}`, complete ? [complete.operationId] : [], fills) },
    ], seq)
    void this.flush()
    return 'queued'
  }

  /** Resolve a conflict: drop the phone's version, or retry the same completion against the current step as a new operation. */
  async discard(localKey: string) {
    const items = (await this.outbox()).filter(i => i.localKey === localKey)
    await this.commit([{ store: 'local', key: localKey }, ...items.map(i => ({ store: 'outbox' as const, key: i.operationId }))])
  }

  // ------------------------------------------------------------ captures (M12, M13)

  /** A page, a chosen note link or a line. Local only: no session, no minutes, no completion. */
  async capture(kind: Capture['kind'], text: string, runId: string | null, stepId: string | null): Promise<Capture> {
    const c: Capture = { id: this.newId(), ownerId: this.owner.ownerId, kind, text: text.trim(), runId, stepId, createdAt: this.clock.now().toISOString(), favourite: false }
    await this.commit([{ store: 'captures', key: c.id, value: c }])
    return c
  }

  async setFavourite(id: string, favourite: boolean) {
    const c = await this.db.get<Capture>('captures', id)
    if (c) await this.commit([{ store: 'captures', key: id, value: { ...c, favourite } }])
  }

  async removeCapture(id: string) {
    const c = await this.db.get<Capture>('captures', id)
    if (c?.sent) throw new Error('A line sent to Studio stays until Studio decides.')
    await this.commit([{ store: 'captures', key: id }])
  }

  /** Send a favourite line to Studio as a candidate. One delivery id: a second send reuses it. */
  async sendToStudio(id: string, intendedEffect: string): Promise<Capture> {
    const c = await this.db.get<Capture>('captures', id)
    if (!c) throw new Error('That line is gone.')
    if (c.sent) { void this.flush(); return c }
    const candidateId = this.newId()
    const env = this.envelope('candidate.send', candidateId, 0, {
      ideaId: c.id, passage: c.text, intendedEffect: intendedEffect.trim(), sourceRunId: c.runId, sourceStepId: c.stepId,
      targetSongId: null, targetSongRevision: null, section: null,
    })
    const next: Capture = { ...c, favourite: true, sent: { candidateId, operationId: env.operationId, intendedEffect: intendedEffect.trim(), sentAt: this.clock.now().toISOString() } }
    const seq = await this.nextSeq()
    await this.commit([
      { store: 'captures', key: c.id, value: next },
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, `capture:${c.id}`, `candidate:${candidateId}`) },
    ], seq)
    void this.flush()
    return next
  }

  // ------------------------------------------------------------ delivery

  /** Deliver what is due. A call during a delivery runs one more pass after it, so nothing waits for the timer. */
  flush(): Promise<void> {
    if (this.flushing) { this.flushAgain = true; return this.flushing }
    this.flushing = (async () => {
      try { do { this.flushAgain = false; await this.flushNow() } while (this.flushAgain) } finally { this.flushing = null }
    })()
    return this.flushing
  }

  private async receiptOf(op: string) { return this.db.get<CommandReceipt>('meta', `receipt:${op}`) }

  private async flushNow() {
    if (this.status.paused) return
    let wrote = false
    for (;;) {
      const items = await this.outbox()
      const ids = new Set(items.map(i => i.operationId))
      const blockedEntities = new Set<string>()
      let sent = false
      for (const it of items) {
        if (it.ownerId !== this.owner.ownerId || it.destinationId !== this.owner.destinationId) continue // never cross owners
        if (blockedEntities.has(it.entityKey)) continue
        if (it.state !== 'pending' || it.dependsOn.some(d => ids.has(d)) || it.nextAt > this.clock.now().getTime()) { blockedEntities.add(it.entityKey); continue }
        const outcome = await this.send(it)
        if (outcome === 'stop') return
        wrote = true
        sent = true
        break // re-read: dependants may now be free
      }
      if (!sent) break
    }
    if (wrote) await this.pullAll()
  }

  /** Freeze the body (fills, grant) before the first attempt, record the attempt, then send. */
  private async send(it: OutboxItem): Promise<'next' | 'stop'> {
    let env = it.envelope
    if (it.attempts === 0) {
      for (const f of it.fills) {
        const r = await this.receiptOf(f.fromOp)
        const v = f.path === 'revision' ? r?.revision : f.path === 'session.revision' ? r?.session?.revision : r?.completion?.completionId
        if (v !== undefined && v !== null) env = { ...env, [f.field]: v }
      }
      env = { ...env, grantVersion: this.grantVersion }
    }
    const attempt = { ...it, envelope: env, attempts: it.attempts + 1 }
    try { await this.db.write([{ store: 'outbox', key: it.operationId, value: attempt }]) } catch { return 'stop' }

    let reply: Reply
    try { reply = await this.transport.command(env) } catch {
      this.setOnline(false)
      await this.db.write([{ store: 'outbox', key: it.operationId, value: { ...attempt, nextAt: this.clock.now().getTime() + backoffMs(attempt.attempts, null) } }]).catch(() => {})
      return 'stop'
    }
    this.setOnline(true)
    const d = classify(reply.status, reply.body, reply.retryAfter ?? null)
    switch (d.kind) {
      case 'settled': {
        const ops: Op[] = [{ store: 'outbox', key: it.operationId }, { store: 'meta', key: `receipt:${it.operationId}`, value: d.receipt }]
        ops.push(...await this.afterReceipt(it, d.receipt))
        await this.commit(ops)
        return 'next'
      }
      case 'conflict':
      case 'repair':
        await this.commit([{ store: 'outbox', key: it.operationId, value: { ...attempt, state: d.kind, conflict: d.receipt.conflict ?? null, errors: d.receipt.errors ?? null } }])
        return 'next'
      case 'pause':
        await this.pause(d.reason, d.message)
        return 'stop'
      case 'retry':
        await this.db.write([{ store: 'outbox', key: it.operationId, value: { ...attempt, nextAt: this.clock.now().getTime() + backoffMs(attempt.attempts, d.afterMs) } }]).catch(() => {})
        return 'stop'
    }
  }

  /** Record what the receipt taught us (ids and revisions) on the local record. */
  private async afterReceipt(it: OutboxItem, r: CommandReceipt): Promise<Op[]> {
    if (it.localKey.startsWith('capture:')) {
      const c = await this.db.get<Capture>('captures', it.localKey.slice(8))
      return c ? [{ store: 'captures', key: c.id, value: { ...c, candidateState: c.candidateState ?? 'awaiting_audition' } }] : []
    }
    const local = await this.db.get<LocalCompletion>('local', it.localKey)
    if (!local) return []
    const next = { ...local }
    if (it.envelope.kind === 'step.complete' && r.completion) { next.completionId = r.completion.completionId; next.completionRevision = r.revision ?? 1 }
    if (r.session) next.sessionRevision = r.session.revision
    if (it.envelope.kind === 'session.correct' && r.revision) next.sessionRevision = r.revision
    if (it.envelope.kind === 'step.undo' && r.revision) next.completionRevision = r.revision
    return [{ store: 'local', key: local.key, value: next }]
  }

  /** Fix a rejected command: the corrected command is a new operation; the rejected one is kept as history. */
  async repairMinutes(localKey: string, minutes: number | null) {
    const items = (await this.outbox()).filter(i => i.localKey === localKey && i.state === 'repair')
    for (const it of items) {
      const env = { ...it.envelope, operationId: this.newId(), payload: it.envelope.kind === 'step.complete'
        ? { ...it.envelope.payload, session: { ...(it.envelope.payload.session as object), seconds: minutes === null ? null : minutes * 60 } }
        : { ...it.envelope.payload, editedTotalSeconds: minutes === null ? null : minutes * 60 } }
      const local = await this.db.get<LocalCompletion>('local', localKey)
      const seq = await this.nextSeq()
      await this.commit([
        { store: 'outbox', key: it.operationId },
        { store: 'meta', key: `rejected:${it.operationId}`, value: { envelope: it.envelope, errors: it.errors } },
        { store: 'outbox', key: env.operationId, value: { ...this.item(env, seq, localKey, it.entityKey, it.dependsOn, []), envelope: env } },
        ...(local ? [{ store: 'local' as const, key: localKey, value: { ...local, minutes, completeOp: it.envelope.kind === 'step.complete' ? env.operationId : local.completeOp } }] : []),
      ], seq)
    }
    void this.flush()
  }

  /** Retry a conflicted completion against the step as it is now: a new operation with current revisions. */
  async retryAgainstCurrent(localKey: string, run: RunView) {
    const local = await this.db.get<LocalCompletion>('local', localKey)
    if (!local) return
    const step = liveSteps(run).find(s => s.stepId === local.stepId)
    await this.discard(localKey)
    if (step && step.state === 'open') await this.complete(run, step, local.mode, local.place, local.minutes)
  }

  // ------------------------------------------------------------ reads from the service

  async pullAll() {
    if (this.status.paused) return
    for (const scope of PULL_SCOPES) if (!(await this.pull(scope))) return
    this.status = { ...this.status, lastPullAt: this.clock.now().toISOString() }
    this.emit()
  }

  /** Read a scope to its end. Each page is saved with its cursor in one write. */
  async pull(scope: string): Promise<boolean> {
    let cursor = (await this.cache.get<string>('cursors', scope)) ?? null
    let refreshed = false
    for (let page = 0; page < 50; page++) {
      let r: Reply
      try { r = await this.transport.changes(scope, cursor) } catch { this.setOnline(false); return false }
      this.setOnline(true)
      if (r.status === 410 && !refreshed) {
        // Expired cursor: refresh this scope from a new snapshot. Local drafts and pending work are untouched.
        refreshed = true
        cursor = null
        await this.cache.write([{ store: 'cursors', key: scope }])
        continue
      }
      if (r.status !== 200) {
        const d = classify(r.status, r.body)
        if (d.kind === 'pause') await this.pause(d.reason, d.message)
        return false
      }
      const body = r.body as ChangesPage
      const ops: Op[] = []
      const dbOps: Op[] = []
      for (const item of body.items) {
        if (item.entityKind === 'run') {
          ops.push({ store: 'runs', key: item.entityId, value: item.op === 'remove' ? undefined : item.data })
          if (this.db !== this.cache && await this.db.get('runs', item.entityId)) dbOps.push({ store: 'runs', key: item.entityId })
        }
        if (item.entityKind === 'candidate') ops.push(...await this.candidateUpdate(item.entityId, item.op === 'remove' ? 'removed' : String((item.data as { state?: string })?.state ?? '')))
      }
      dbOps.push(...ops.filter(o => o.store === 'captures'))
      await this.cache.write([...ops.filter(o => o.store !== 'captures'), { store: 'cursors', key: scope, value: body.nextCursor }])
      if (dbOps.length) await this.db.write(dbOps)
      cursor = body.nextCursor
      if (!body.hasMore) break
    }
    this.emit()
    return true
  }

  private async candidateUpdate(candidateId: string, state: string): Promise<Op[]> {
    const c = (await this.db.all<Capture>('captures')).find(x => x.sent?.candidateId === candidateId)
    return c ? [{ store: 'captures', key: c.id, value: { ...c, candidateState: state } }] : []
  }

  /** Switch where runs and cursors live (the owner chose, or stopped choosing, offline use). */
  async useCache(next: LocalDb) {
    const runs = await this.cache.all<RunView>('runs')
    const cursors = await Promise.all(PULL_SCOPES.map(async s => [s, await this.cache.get<string>('cursors', s)] as const))
    // Copy runs and their cursors together so a later read never skips the snapshot.
    await next.write([
      ...runs.map(r => ({ store: 'runs' as const, key: r.id, value: r })),
      ...cursors.filter(([, c]) => c).map(([s, c]) => ({ store: 'cursors' as const, key: s, value: c })),
    ])
    this.cache = next
    this.emit()
  }
}

/** The phone's next step, taking this phone's unsent completions and undos into account. */
export function nextStepFor(run: RunView, locals: LocalCompletion[]) {
  return currentStep(run, locals.map(l => ({ runId: l.runId, stepId: l.stepId, state: l.state })))
}

export type { LocalSave }
