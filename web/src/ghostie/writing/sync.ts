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
import {
  backoffMs,
  classify,
  currentStep,
  dayOf,
  liveSteps,
  neverDispatched,
  type AngleFieldId,
  type CopyworkCard,
  type CraftDrillDef,
  type LocalSave,
  type PivotStepSnapshot,
  type RemoteState,
} from './model.ts'
import type { LocalDb, Op } from './store.ts'
import type {
  BookCheckpointView,
  CandidateView,
  Capabilities,
  ChangesPage,
  CommandEnvelope,
  CommandReceipt,
  ConflictReceipt,
  CreditReceipt,
  FieldError,
  PreferenceView,
  RunStep,
  RunView,
  WorkMode,
} from './types.ts'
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
  /** Greater than zero once dispatch may have reached the server: the body is then frozen. */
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
  credit?: CreditReceipt | null
}

export type Draft = {
  key: string
  mode: WorkMode
  place: string
  text?: string
  angles?: Partial<Record<AngleFieldId, string>>
  favouriteAngle?: AngleFieldId | null
  updatedAt: string
}

export type SavedResponse = {
  id: string
  revision: number
  runId: string
  stepId: string
  stepRevision: number
  fieldId: string
  mode: WorkMode
  text: string | null
  noteRef: string | null
  favourite: boolean
  updatedAt: string
  pendingOp?: string
}

export type LocalBookState = BookCheckpointView & {
  text?: string
  pendingOp?: string
  unitAwarded?: boolean
}

export type LocalDrillRecord = {
  id: string
  drillId: CraftDrillDef['id']
  title: string
  area: string
  minutes: number | null
  responseText: string
  sessionId: string
  completedAt: string
  copywork?: CopyworkCard | null
}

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
  sent?: {
    candidateId: string
    operationId: string
    intendedEffect: string
    targetSongId?: string | null
    targetSongRevision?: number | null
    section?: string | null
    sentAt: string
  }
  candidateState?: string
  candidateRevision?: number
  decisionNote?: string | null
}

export type SyncStatus = { paused: null | { reason: string; message: string }; pending: number; lastPullAt: string | null; online: boolean }

export const completionKey = (runId: string, stepId: string) => `${runId}:${stepId}`
export const draftKey = (runId: string, stepId: string, revision: number) => `${runId}:${stepId}:${revision}`

const PULL_SCOPES = ['prompts', 'candidates', 'writing_progress', 'coaching_summaries'] as const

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
  grantedScopes: string[] | null = null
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
    const mine = (await this.db.all<RunView & { pendingOp?: string }>('runs')).filter(r => !served.some(s => s.id === r.id && s.revision >= r.revision))
    const byId = new Map<string, RunView & { pendingOp?: string }>()
    for (const s of served) byId.set(s.id, s)
    for (const m of mine) {
      const prev = byId.get(m.id)
      if (!prev || m.revision >= prev.revision || m.pendingOp) byId.set(m.id, m)
    }
    return [...byId.values()]
  }
  locals() { return this.db.all<LocalCompletion>('local') }
  outbox() { return this.db.all<OutboxItem>('outbox').then(items => items.filter(i => i.ownerId === this.owner.ownerId).sort((a, b) => a.seq - b.seq)) }
  captures() { return this.db.all<Capture>('captures').then(c => c.sort((a, b) => b.createdAt.localeCompare(a.createdAt))) }
  draft(key: string) { return this.db.get<Draft>('drafts', key) }
  drafts() { return this.db.all<Draft>('drafts') }
  preferences() { return this.db.all<PreferenceView>('preferences').then(p => p.filter(x => x.state === 'active')) }
  responses(runId?: string, stepId?: string) {
    return this.db.all<SavedResponse>('responses').then(rs => rs.filter(r => (!runId || r.runId === runId) && (!stepId || r.stepId === stepId)))
  }
  books() { return this.db.all<LocalBookState>('books').then(b => b.sort((x, y) => y.updatedAt.localeCompare(x.updatedAt))) }
  drills() { return this.db.all<LocalDrillRecord>('drills').then(d => d.sort((x, y) => y.completedAt.localeCompare(x.completedAt))) }
  copyworkCards() { return this.db.all<CopyworkCard>('meta').then(all => all.filter((x): x is CopyworkCard => !!x && typeof x === 'object' && 'sourceText' in x && 'dueAtMs' in x)) }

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
    const wasOffline = !this.status.online
    let r: Reply
    try { r = await this.transport.capabilities() } catch { this.setOnline(false); return 'offline' }
    this.setOnline(true)
    if (r.status !== 200) {
      const d = classify(r.status, r.body)
      if (d.kind === 'pause') { await this.pause(d.reason, d.message); return 'paused' }
      return 'offline'
    }
    const caps = r.body as Capabilities
    if (caps.ownerId !== this.owner.ownerId || caps.destinationId !== this.owner.destinationId) {
      await this.pause('owner', 'Signed in as someone else. This phone keeps the earlier work and sends none of it.')
      return 'owner_changed'
    }
    this.grantVersion = caps.grantVersion
    this.catalogueVersion = caps.catalogueVersion
    this.grantedScopes = caps.scopes
    if (wasOffline) {
      const dueNow = (await this.outbox()).filter(i => i.state === 'pending' && i.nextAt > 0)
      if (dueNow.length > 0) {
        await this.db.write(dueNow.map(i => ({ store: 'outbox' as const, key: i.operationId, value: { ...i, nextAt: 0 } }))).catch(() => {})
      }
    }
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

  /** Save the working place and optional partial in-app work while the prompt is open (on change and when hidden). */
  async saveDraft(
    key: string,
    mode: WorkMode,
    place: string,
    extras?: { text?: string; angles?: Partial<Record<AngleFieldId, string>>; favouriteAngle?: AngleFieldId | null },
  ) {
    const prev = await this.db.get<Draft>('drafts', key)
    const value: Draft = {
      key,
      mode,
      place,
      text: extras?.text !== undefined ? extras.text : prev?.text,
      angles: extras?.angles !== undefined ? extras.angles : prev?.angles,
      favouriteAngle: extras?.favouriteAngle !== undefined ? extras.favouriteAngle : prev?.favouriteAngle,
      updatedAt: this.clock.now().toISOString(),
    }
    await this.db.write([{ store: 'drafts', key, value }])
  }

  /** Save a structured in-app field response (e.g. Five Angles fields + favourite star) via response.save when responses scope is allowed. */
  async saveFieldResponse(
    run: RunView & { pendingOp?: string },
    step: RunStep,
    fieldId: string,
    mode: WorkMode,
    text: string | null,
    favourite: boolean,
  ): Promise<SavedResponse> {
    const existing = (await this.responses(run.id, step.stepId)).find(r => r.fieldId === fieldId)
    const responseId = existing?.id ?? this.newId()
    const expectedRev = existing?.revision ?? 0
    const shareText = !this.grantedScopes || this.grantedScopes.includes('responses') ? text : null
    const env = this.envelope('response.save', responseId, expectedRev, {
      runId: run.id,
      stepId: step.stepId,
      stepRevision: step.revision,
      fieldId,
      mode,
      text: shareText,
      noteRef: null,
      favourite,
    })
    const outbox = await this.outbox()
    const deps: string[] = []
    if (run.pendingOp && outbox.some(i => i.operationId === run.pendingOp)) deps.push(run.pendingOp)
    if (existing?.pendingOp && outbox.some(i => i.operationId === existing.pendingOp)) deps.push(existing.pendingOp)
    const fills: Fill[] = existing?.pendingOp && deps.includes(existing.pendingOp)
      ? [{ field: 'expectedRevision', fromOp: existing.pendingOp, path: 'revision' }]
      : []
    const row: SavedResponse = {
      id: responseId,
      revision: expectedRev,
      runId: run.id,
      stepId: step.stepId,
      stepRevision: step.revision,
      fieldId,
      mode,
      text,
      noteRef: null,
      favourite,
      updatedAt: this.clock.now().toISOString(),
      pendingOp: env.operationId,
    }
    const seq = await this.nextSeq()
    await this.commit([
      { store: 'responses', key: responseId, value: row },
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, `response:${responseId}`, `response:${responseId}`, deps, fills) },
    ], seq)
    void this.flush()
    return row
  }

  /**
   * Done on paper / in Obsidian / Write here / Listening. Returns the durable local record, or throws when
   * this phone could not save it (the caller keeps the input and shows Save failed).
   */
  async complete(
    run: RunView & { pendingOp?: string },
    step: RunStep,
    mode: WorkMode,
    place: string | null,
    minutes: number | null,
    responseId: string | null = null,
  ): Promise<LocalCompletion> {
    const { day, total } = dayOf(run, step)
    const completionId = this.newId(), sessionId = this.newId(), segmentId = this.newId()
    const env = this.envelope('step.complete', completionId, 0, {
      runId: run.id, stepId: step.stepId, stepRevision: step.revision, generation: step.generation, mode, responseId,
      // The session always exists so a later estimate corrects it and Undo reverses it once. Blank time stays unknown.
      session: { sessionId, segmentId, seconds: minutes === null ? null : minutes * 60, estimated: true },
    })
    const key = completionKey(run.id, step.stepId)
    const local: LocalCompletion = {
      key, ownerId: this.owner.ownerId, runId: run.id, stepId: step.stepId, stepRevision: step.revision, generation: step.generation,
      day, total, promptRef: step.promptRef, mode, place: place?.trim() || null, minutes, completionId, sessionId, segmentId,
      completeOp: env.operationId, state: 'done', savedAt: this.clock.now().toISOString(),
    }
    const outbox = await this.outbox()
    const deps = run.pendingOp && outbox.some(i => i.operationId === run.pendingOp) ? [run.pendingOp] : []
    const seq = await this.nextSeq()
    await this.commit([
      { store: 'local', key, value: local },
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, key, `completion:${completionId}`, deps) },
      { store: 'drafts', key: draftKey(run.id, step.stepId, step.revision) },
    ], seq)
    void this.flush()
    return local
  }

  /**
   * Start a catalogue programme or one-off from a confirmed preview. The preview id is single-use on
   * the server too; the run is usable on this phone at once and marked pending until acknowledged.
   */
  async startRun(
    programme: {
      programmeId: string
      title: string
      runKind: 'programme' | 'one_off'
      steps: { promptRef: string; promptText: string | null; minutes: number; area: string; stoppingRule: string; reviewGate: string | null; equipment: string[] }[]
    },
    previewId: string,
    catalogueVersion: string | null,
    replaces: { runId: string; revision: number } | null = null,
  ): Promise<RunView & { pendingOp: string }> {
    const runId = this.newId()
    const steps = programme.steps.map((s, i) => ({
      stepId: this.newId(), revision: 1, position: i, area: s.area, minutes: s.minutes, stoppingRule: s.stoppingRule,
      reviewGate: s.reviewGate, equipment: s.equipment, promptRef: s.promptRef, promptText: s.promptText,
    }))
    const env = this.envelope('run.start', runId, 0, {
      programmeId: programme.programmeId, programmeVersion: catalogueVersion ?? 'custom.v1', purpose: programme.title, runKind: programme.runKind,
      previewId, steps, replacesRunId: replaces?.runId ?? null, catalogueVersion,
    })
    // Replacing the active programme is only ever an explicit choice, naming the run and the revision that was shown.
    if (replaces) env.related = [{ kind: 'run', entityId: replaces.runId, revision: replaces.revision }]
    const run: RunView & { pendingOp: string } = {
      id: runId, revision: 0, programmeId: programme.programmeId, programmeVersion: catalogueVersion ?? 'custom.v1', purpose: programme.title,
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

  /**
   * Continue an existing challenge (M04): starts the run and records the already-completed manual
   * checkpoint days without fabricating past prompts or durations, opening cleanly at the next unfinished day.
   */
  async startContinuationRun(
    draft: {
      programmeId: string
      title: string
      runKind: 'programme'
      completedDays: number
      steps: { promptRef: string; promptText: string | null; minutes: number; area: string; stoppingRule: string; reviewGate: string | null; equipment: string[] }[]
    },
    previewId: string,
    catalogueVersion: string | null,
    replaces: { runId: string; revision: number } | null = null,
  ): Promise<RunView> {
    const started = await this.startRun(draft, previewId, catalogueVersion, replaces)
    for (let i = 0; i < draft.completedDays && i < started.steps.length; i++) {
      // Untimed manual checkpoint: session: null so zero minutes are fabricated for old manual days!
      const step = started.steps[i]
      const completionId = this.newId()
      const env = this.envelope('step.complete', completionId, 0, {
        runId: started.id, stepId: step.stepId, stepRevision: step.revision, generation: 0, mode: 'paper', responseId: null, session: null,
      })
      const key = completionKey(started.id, step.stepId)
      const local: LocalCompletion = {
        key, ownerId: this.owner.ownerId, runId: started.id, stepId: step.stepId, stepRevision: step.revision, generation: 0,
        day: i + 1, total: started.steps.length, promptRef: step.promptRef, mode: 'paper', place: 'Manual checkpoint', minutes: null,
        completionId, sessionId: '', segmentId: '', completeOp: env.operationId, state: 'done', savedAt: this.clock.now().toISOString(),
      }
      const seq = await this.nextSeq()
      await this.commit([
        { store: 'local', key, value: local },
        { store: 'outbox', key: env.operationId, value: this.item(env, seq, key, `completion:${completionId}`, [started.pendingOp]) },
      ], seq)
    }
    void this.flush()
    return started
  }

  /**
   * Change only the remaining unfinished days of an active run (M11: run.pivot).
   * Preserves completed steps and any current draft buffer under its prior revision key.
   */
  async pivotRun(
    run: RunView & { pendingOp?: string },
    previewId: string,
    replacementSteps: PivotStepSnapshot[],
    reason: string,
    catalogueVersion: string | null,
  ): Promise<RunView> {
    const wireSteps = replacementSteps.map(s => ({
      stepId: s.stepId, revision: s.revision, position: s.position, area: s.area, minutes: s.minutes,
      stoppingRule: s.stoppingRule, reviewGate: s.reviewGate, equipment: s.equipment, promptRef: s.promptRef, promptText: s.promptText,
    }))
    const env = this.envelope('run.pivot', run.id, run.revision, {
      previewId, steps: wireSteps, reason: reason.trim() || 'Redirect remaining days', catalogueVersion,
    })
    const replacedIds = new Set(replacementSteps.map(s => s.stepId))
    const nextSteps: RunStep[] = [
      ...run.steps.map(s => replacedIds.has(s.stepId) && s.state === 'open' ? { ...s, state: 'superseded' as const } : s),
      ...wireSteps.map(s => ({ ...s, state: 'open' as const, generation: 0 })),
    ]
    const updatedRun: RunView & { pendingOp: string } = {
      ...run,
      revision: run.revision + 1,
      steps: nextSteps,
      pendingOp: env.operationId,
    }
    const outbox = await this.outbox()
    const runOps = outbox.filter(i => i.entityKey === `run:${run.id}`).map(i => i.operationId)
    const fills: Fill[] = runOps.length > 0 ? [{ field: 'expectedRevision', fromOp: runOps[runOps.length - 1], path: 'revision' }] : []
    const seq = await this.nextSeq()
    await this.commit([
      { store: 'runs', key: run.id, value: updatedRun },
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, `run:${run.id}`, `run:${run.id}`, runOps, fills) },
    ], seq)
    void this.flush()
    return updatedRun
  }

  /** Archive a run cleanly without deleting past completed days. */
  async archiveRun(run: RunView & { pendingOp?: string }, reason: string | null = 'archived'): Promise<void> {
    const env = this.envelope('run.archive', run.id, run.revision, { reason })
    const outbox = await this.outbox()
    const runOps = outbox.filter(i => i.entityKey === `run:${run.id}`).map(i => i.operationId)
    const fills: Fill[] = runOps.length > 0 ? [{ field: 'expectedRevision', fromOp: runOps[runOps.length - 1], path: 'revision' }] : []
    const seq = await this.nextSeq()
    await this.commit([
      { store: 'runs', key: run.id, value: { ...run, state: 'archived' as const, revision: run.revision + 1, pendingOp: env.operationId } },
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, `run:${run.id}`, `run:${run.id}`, runOps, fills) },
    ], seq)
    void this.flush()
  }

  // ------------------------------------------------------------ coaching preferences & notes (M03, M19)

  async setPreference(
    key: string,
    value: string,
    kind: PreferenceView['kind'] = 'preference',
  ): Promise<PreferenceView> {
    const all = await this.db.all<PreferenceView>('preferences')
    const existing = all.find(p => p.key === key && p.kind === kind)
    const id = existing?.id ?? this.newId()
    const expected = existing?.revision ?? 0
    const env = this.envelope('preference.set', id, expected, {
      kind, key, value, consented: kind === 'preference' ? true : false,
    })
    const outbox = await this.outbox()
    const deps = outbox.filter(i => i.entityKey === `preference:${id}`).map(i => i.operationId)
    const fills: Fill[] = deps.length > 0 ? [{ field: 'expectedRevision', fromOp: deps[deps.length - 1], path: 'revision' }] : []
    const view: PreferenceView = {
      id, revision: expected || 1, kind, key, value, consented: kind === 'preference', state: 'active',
      updatedAt: this.clock.now().toISOString(),
    }
    const seq = await this.nextSeq()
    await this.commit([
      { store: 'preferences', key: id, value: view },
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, `preference:${id}`, `preference:${id}`, deps, fills) },
    ], seq)
    void this.flush()
    return view
  }

  /** Forget a preference: clears active use and cached suggestions while leaving every completed challenge day intact. */
  async forgetPreference(id: string, reason: string | null = 'owner_forgot'): Promise<void> {
    const existing = await this.db.get<PreferenceView>('preferences', id)
    if (!existing || existing.state === 'forgotten') return
    const outbox = await this.outbox()
    const unsent = outbox.filter(i => i.entityKey === `preference:${id}` && i.attempts === 0)
    if (unsent.length > 0 && existing.revision <= 1 && outbox.every(i => i.entityKey !== `preference:${id}` || i.attempts === 0)) {
      await this.commit([
        { store: 'preferences', key: id },
        { store: 'meta', key: 'cachedSuggestion' },
        ...unsent.map(i => ({ store: 'outbox' as const, key: i.operationId })),
      ])
      return
    }
    const deps = outbox.filter(i => i.entityKey === `preference:${id}`).map(i => i.operationId)
    const fills: Fill[] = deps.length > 0 ? [{ field: 'expectedRevision', fromOp: deps[deps.length - 1], path: 'revision' }] : []
    const env = this.envelope('preference.forget', id, existing.revision, { reason })
    const seq = await this.nextSeq()
    await this.commit([
      { store: 'preferences', key: id, value: { ...existing, value: null, state: 'forgotten' as const, updatedAt: this.clock.now().toISOString() } },
      { store: 'meta', key: 'cachedSuggestion' },
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, `preference:${id}`, `preference:${id}`, deps, fills) },
    ], seq)
    void this.flush()
  }

  // ------------------------------------------------------------ book checkpoints (M17) & short craft drills (M18)

  /**
   * Save or finish a book exercise checkpoint (M17). Shares exact book, unit, stage, field and
   * remainingSeconds across devices, and awards the unit + eligible warm-up once when completed.
   */
  async saveBookCheckpoint(input: {
    bookId: string
    unitId: string
    stageId: string
    fieldId: string
    remainingSeconds: number
    text?: string
    awardMinutesOnComplete?: number
  }): Promise<LocalBookState> {
    const all = await this.db.all<LocalBookState>('books')
    const existing = all.find(b => b.bookId === input.bookId && b.unit === input.unitId && b.stage === input.stageId)
    const id = existing?.id ?? this.newId()
    const expected = existing?.revision ?? 0
    const env = this.envelope('book.checkpoint', id, expected, {
      bookId: input.bookId,
      unit: input.unitId,
      stage: input.stageId,
      field: input.fieldId,
      remainingSeconds: Math.max(0, Math.round(input.remainingSeconds)),
      source: 'phone',
      targetRevision: null,
    })
    const outbox = await this.outbox()
    const deps = outbox.filter(i => i.entityKey === `book:${id}`).map(i => i.operationId)
    const fills: Fill[] = deps.length > 0 ? [{ field: 'expectedRevision', fromOp: deps[deps.length - 1], path: 'revision' }] : []

    const awardKey = `bookAward:${input.bookId}:${input.unitId}`
    const alreadyAwarded = (await this.db.get<boolean>('meta', awardKey)) === true
    const shouldAward = input.remainingSeconds <= 0 && (input.awardMinutesOnComplete ?? 0) > 0 && !alreadyAwarded

    const nextState: LocalBookState = {
      id,
      revision: expected || 1,
      bookId: input.bookId,
      unit: input.unitId,
      stage: input.stageId,
      field: input.fieldId,
      remainingSeconds: Math.max(0, Math.round(input.remainingSeconds)),
      source: 'phone',
      updatedAt: this.clock.now().toISOString(),
      text: input.text ?? existing?.text,
      pendingOp: env.operationId,
      unitAwarded: alreadyAwarded || shouldAward,
    }

    let seq = await this.nextSeq()
    const ops: Op[] = [
      { store: 'books', key: id, value: nextState },
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, `book:${id}`, `book:${id}`, deps, fills) },
    ]
    if (shouldAward) {
      const sessionId = this.newId()
      const segId = this.newId()
      const secs = Math.round((input.awardMinutesOnComplete ?? 0) * 60)
      const sessEnv = this.envelope('session.save', sessionId, 0, {
        source: 'ghostie_book',
        primaryInstrument: 'writing',
        tags: ['writing'],
        segments: [{
          segmentId: segId, deviceId: this.deviceId, startUtc: null, endUtc: null,
          seconds: secs, estimated: false, localDate: this.clock.localDate(), timeZone: this.clock.timeZone(), sourceRef: null,
        }],
        editedTotalSeconds: null,
        estimated: false,
        originRefs: [`kind:book_stage`, `book:${input.bookId}.${input.unitId}`, `area:structure_arc`, `medium:in-app`, `title:Book · ${input.unitId}`],
        split: null,
      })
      seq++
      ops.push(
        { store: 'meta', key: awardKey, value: true },
        { store: 'outbox', key: sessEnv.operationId, value: this.item(sessEnv, seq, `bookSession:${sessionId}`, `session:${sessionId}`) },
      )
    }
    await this.commit(ops, seq)
    void this.flush()
    return nextState
  }

  /**
   * Complete a standalone short craft drill (M18). Saves its own record and writing session
   * WITHOUT completing or mutating any open challenge step!
   */
  async completeCraftDrill(
    drill: CraftDrillDef,
    responseText: string,
    minutes: number | null,
    copywork?: CopyworkCard | null,
  ): Promise<LocalDrillRecord> {
    const id = this.newId()
    const sessionId = this.newId()
    const segId = this.newId()
    const sessEnv = this.envelope('session.save', sessionId, 0, {
      source: 'ghostie_drill',
      primaryInstrument: 'writing',
      tags: ['writing'],
      segments: [{
        segmentId: segId, deviceId: this.deviceId, startUtc: null, endUtc: null,
        seconds: minutes === null ? null : minutes * 60, estimated: true,
        localDate: this.clock.localDate(), timeZone: this.clock.timeZone(), sourceRef: null,
      }],
      editedTotalSeconds: null,
      estimated: true,
      originRefs: [`kind:craft_drill`, `drill:${drill.id}`, `area:${drill.area}`, `medium:in-app`, `title:${drill.title}`],
      split: null,
    })
    const rec: LocalDrillRecord = {
      id,
      drillId: drill.id,
      title: drill.title,
      area: drill.area,
      minutes,
      responseText,
      sessionId,
      completedAt: this.clock.now().toISOString(),
      copywork: copywork ?? null,
    }
    const seq = await this.nextSeq()
    const ops: Op[] = [
      { store: 'drills', key: id, value: rec },
      { store: 'outbox', key: sessEnv.operationId, value: this.item(sessEnv, seq, `drill:${id}`, `session:${sessionId}`) },
    ]
    if (copywork) ops.push({ store: 'meta', key: `copywork:${copywork.id}`, value: copywork })
    await this.commit(ops, seq)
    void this.flush()
    return rec
  }

  async createCopyworkCard(sourceLabel: string, sourceText: string, hints: string, intervalMinutes: number): Promise<CopyworkCard> {
    const nowMs = this.clock.now().getTime()
    const card: CopyworkCard = {
      id: this.newId(),
      sourceLabel: sourceLabel.trim() || 'Study passage',
      sourceText: sourceText.trim(),
      hints: hints.trim(),
      intervalMinutes: Math.max(0, intervalMinutes),
      createdAtMs: nowMs,
      dueAtMs: nowMs + Math.max(0, intervalMinutes) * 60_000,
      reconstruction: null,
      completedAtMs: null,
    }
    await this.commit([{ store: 'meta', key: `copywork:${card.id}`, value: card }])
    return card
  }

  async submitCopyworkReconstruction(cardId: string, reconstruction: string, drill: CraftDrillDef, minutes: number | null): Promise<CopyworkCard> {
    const card = await this.db.get<CopyworkCard>('meta', `copywork:${cardId}`)
    if (!card) throw new Error('Copywork card not found.')
    const nowMs = this.clock.now().getTime()
    if (nowMs < card.dueAtMs) throw new Error('This Copywork card is still cooling. Reconstruct after the interval ends.')
    const done: CopyworkCard = { ...card, reconstruction: reconstruction.trim(), completedAtMs: nowMs }
    await this.completeCraftDrill(drill, reconstruction.trim(), minutes, done)
    return done
  }

  // ------------------------------------------------------------ time & overlap reconciliation (M09, M10)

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

  /** Correct any synced writing session's minutes directly from Writing history (M02, M10). */
  async correctSessionMinutes(sessionId: string, expectedRevision: number, minutes: number, reason: string | null = 'history_edit'): Promise<void> {
    const env = this.envelope('session.correct', sessionId, expectedRevision, {
      editedTotalSeconds: minutes * 60, segments: null, tags: null, split: null, reason, reconcile: null,
    })
    const seq = await this.nextSeq()
    await this.commit([
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, `session:${sessionId}`, `session:${sessionId}`) },
    ], seq)
    await this.flush()
  }

  /** Reconcile a potential Garmin watch overlap review as 'same' or 'different' (M10). */
  async reconcileWatchOverlap(sessionId: string, expectedRevision: number, workoutRef: string, decision: 'same' | 'different'): Promise<void> {
    const env = this.envelope('session.correct', sessionId, expectedRevision, {
      editedTotalSeconds: null, segments: null, tags: null, split: null, reason: `watch_${decision}`,
      reconcile: { workoutRef, decision },
    })
    const seq = await this.nextSeq()
    await this.commit([
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, `session:${sessionId}`, `session:${sessionId}`) },
    ], seq)
    await this.flush()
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

  // ------------------------------------------------------------ captures & Studio audition (M12, M13, M16)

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
  async sendToStudio(
    id: string,
    intendedEffect: string,
    target?: { songId: string | null; songRevision: number | null; section: string | null },
  ): Promise<Capture> {
    const c = await this.db.get<Capture>('captures', id)
    if (!c) throw new Error('That line is gone.')
    if (c.sent) { void this.flush(); return c }
    const candidateId = this.newId()
    const targetSongId = target?.songId ?? null
    const targetSongRevision = target?.songRevision ?? null
    const section = target?.section?.trim() || null
    const env = this.envelope('candidate.send', candidateId, 0, {
      ideaId: c.id, passage: c.text, intendedEffect: intendedEffect.trim(), sourceRunId: c.runId, sourceStepId: c.stepId,
      targetSongId, targetSongRevision, section,
    })
    const next: Capture = {
      ...c,
      favourite: true,
      candidateState: 'received',
      sent: {
        candidateId, operationId: env.operationId, intendedEffect: intendedEffect.trim(),
        targetSongId, targetSongRevision, section, sentAt: this.clock.now().toISOString(),
      },
    }
    const seq = await this.nextSeq()
    await this.commit([
      { store: 'captures', key: c.id, value: next },
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, `capture:${c.id}`, `candidate:${candidateId}`) },
    ], seq)
    void this.flush()
    return next
  }

  /** Record an audition decision (kept, adapted or passed) with an optional follow-up note (M16). */
  async decideCandidate(captureId: string, decision: 'kept' | 'adapted' | 'passed', note: string | null = null): Promise<void> {
    const c = await this.db.get<Capture>('captures', captureId)
    if (!c?.sent) throw new Error('Candidate was not sent yet.')
    const outbox = await this.outbox()
    const deps = outbox.filter(i => i.entityKey === `candidate:${c.sent!.candidateId}`).map(i => i.operationId)
    const fills: Fill[] = deps.length > 0 ? [{ field: 'expectedRevision', fromOp: deps[deps.length - 1], path: 'revision' }] : []
    const env = this.envelope('candidate.decide', c.sent.candidateId, c.candidateRevision ?? 1, {
      decision, note: note?.trim() || null,
    })
    const seq = await this.nextSeq()
    await this.commit([
      { store: 'captures', key: c.id, value: { ...c, candidateState: decision, decisionNote: note?.trim() || null } },
      { store: 'outbox', key: env.operationId, value: this.item(env, seq, `capture:${c.id}`, `candidate:${c.sent.candidateId}`, deps, fills) },
    ], seq)
    void this.flush()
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
    try { reply = await this.transport.command(env) } catch (err) {
      this.setOnline(false)
      // Offline / pre-dispatch network errors never reached the server: keep attempts
      // so blank time and local undo still treat the completion as unsent.
      const keptAttempts = neverDispatched(err) ? it.attempts : attempt.attempts
      await this.db.write([{
        store: 'outbox',
        key: it.operationId,
        value: { ...attempt, attempts: keptAttempts, nextAt: this.clock.now().getTime() + backoffMs(Math.max(keptAttempts, 1), null) },
      }]).catch(() => {})
      this.emit()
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

  /** Record what the receipt taught us (ids, revisions and credit breakdown) on the local record. */
  private async afterReceipt(it: OutboxItem, r: CommandReceipt): Promise<Op[]> {
    if (it.localKey.startsWith('capture:')) {
      const c = await this.db.get<Capture>('captures', it.localKey.slice(8))
      if (!c) return []
      const nextState = it.envelope.kind === 'candidate.send'
        ? (c.candidateState && c.candidateState !== 'received' ? c.candidateState : 'awaiting_audition')
        : c.candidateState
      return [{ store: 'captures', key: c.id, value: { ...c, candidateState: nextState, candidateRevision: r.revision ?? c.candidateRevision ?? 1 } }]
    }
    if (it.localKey.startsWith('response:')) {
      const resp = await this.db.get<SavedResponse>('responses', it.localKey.slice(9))
      return resp ? [{ store: 'responses', key: resp.id, value: { ...resp, revision: r.revision ?? resp.revision + 1, pendingOp: undefined } }] : []
    }
    if (it.localKey.startsWith('preference:')) {
      const pref = await this.db.get<PreferenceView>('preferences', it.localKey.slice(11))
      return pref ? [{ store: 'preferences', key: pref.id, value: { ...pref, revision: r.revision ?? pref.revision } }] : []
    }
    if (it.localKey.startsWith('book:')) {
      const b = await this.db.get<LocalBookState>('books', it.localKey.slice(5))
      return b ? [{ store: 'books', key: b.id, value: { ...b, revision: r.revision ?? b.revision, pendingOp: undefined } }] : []
    }
    const local = await this.db.get<LocalCompletion>('local', it.localKey)
    if (!local) return []
    const next = { ...local }
    if (it.envelope.kind === 'step.complete' && r.completion) { next.completionId = r.completion.completionId; next.completionRevision = r.revision ?? 1 }
    if (r.session) next.sessionRevision = r.session.revision
    if (it.envelope.kind === 'session.correct' && r.revision) next.sessionRevision = r.revision
    if (it.envelope.kind === 'step.undo' && r.revision) next.completionRevision = r.revision
    if (r.credit) next.credit = r.credit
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
    for (const scope of PULL_SCOPES) {
      if (this.grantedScopes && !this.grantedScopes.includes(scope)) continue
      const ok = await this.pull(scope)
      if (!ok && !this.status.online) return
    }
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
      if (r.status === 403) return false // scope not granted on this pairing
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
      const cacheOps: Op[] = []
      const dbOps: Op[] = []
      for (const item of body.items) {
        if (item.entityKind === 'run' && scope === 'prompts') {
          cacheOps.push({ store: 'runs', key: item.entityId, value: item.op === 'remove' ? undefined : item.data })
          if (this.db !== this.cache && await this.db.get('runs', item.entityId)) dbOps.push({ store: 'runs', key: item.entityId })
        } else if (item.entityKind === 'run' && scope === 'writing_progress') {
          // Only use progress run view when prompts scope has not already stored the full promptText version.
          const hasFull = await this.cache.get<RunView>('runs', item.entityId)
          if (!hasFull || item.op === 'remove') cacheOps.push({ store: 'runs', key: item.entityId, value: item.op === 'remove' ? undefined : item.data })
        }
        if (item.entityKind === 'candidate') {
          dbOps.push(...await this.candidateUpdate(item.entityId, item.op === 'remove' ? null : (item.data as CandidateView)))
        }
        if (item.entityKind === 'preference') {
          dbOps.push({ store: 'preferences', key: item.entityId, value: item.op === 'remove' ? undefined : item.data })
        }
        if (item.entityKind === 'book_checkpoint') {
          const prev = await this.db.get<LocalBookState>('books', item.entityId)
          const incoming = item.data as BookCheckpointView | null
          dbOps.push({
            store: 'books',
            key: item.entityId,
            value: item.op === 'remove' || !incoming ? undefined : { ...prev, ...incoming, pendingOp: undefined },
          })
        }
      }
      await this.cache.write([...cacheOps, { store: 'cursors', key: scope, value: body.nextCursor }])
      if (dbOps.length) await this.db.write(dbOps)
      cursor = body.nextCursor
      if (!body.hasMore) break
    }
    this.emit()
    return true
  }

  private async candidateUpdate(candidateId: string, view: CandidateView | null): Promise<Op[]> {
    const c = (await this.db.all<Capture>('captures')).find(x => x.sent?.candidateId === candidateId || (view?.ideaId && x.id === view.ideaId))
    if (!c) return []
    return [{
      store: 'captures',
      key: c.id,
      value: {
        ...c,
        candidateState: view ? view.state : 'removed',
        candidateRevision: view?.revision ?? c.candidateRevision,
        decisionNote: view?.decisionNote ?? c.decisionNote ?? null,
      },
    }]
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
