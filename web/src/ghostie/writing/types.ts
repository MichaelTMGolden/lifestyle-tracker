// Practise Hub protocol v2 wire types used by Ghostie Writing on the phone.
// Mirrors api/PersonalDashboard.Api/Contracts/PractiseHubV2 (camelCase JSON); the
// node tests check these shapes against the checked-in fixtures. No imports: the
// node tests load this file directly.

export const PROTOCOL_VERSION = 2

export type Capabilities = {
  protocolVersion: number
  ownerId: string
  destinationId: string
  grantVersion: number
  serverTime: string
  catalogueVersion: string | null
  supportedCommands: string[]
  scopes: string[]
  choices: { backgroundAi: boolean; selectedText: boolean; deviceCaching: boolean; externalCritique: boolean }
  songIds: string[] | null
  changeCursor: string
}

export type RelatedRevision = { kind: string; entityId: string; revision: number }

export type CommandEnvelope = {
  operationId: string
  deviceId: string
  protocolVersion: number
  grantVersion: number
  kind: string
  entityId: string
  expectedRevision: number
  occurredAtUtc: string
  localDate: string
  timeZone: string
  payload: Record<string, unknown>
  related?: RelatedRevision[] | null
}

export type FieldError = { field: string; rule: string; message: string }
export type CompletionReceipt = { completionId: string; runId: string; stepId: string; stepRevision: number; generation: number; state: string; responseId: string | null }
export type SessionReceipt = { sessionId: string; revision: number; state: string; primaryInstrument: string; tags: string[]; localDate: string; recordedSeconds: number | null; estimated: boolean }
export type AllocationReceipt = { habitId: number; localDate: string; creditedMinutes: number; deltaMinutes: number; state: string; reason: string | null }
export type CreditReceipt = {
  sessionId: string
  sessionRevision: number
  recordedSeconds: number | null
  recordedUnknown: boolean
  creditedMinutes: number
  allocations?: AllocationReceipt[]
  reasons: string[]
  reviewId?: string | null
}
export type ConflictReceipt = { reason: string; currentRevision: number | null; current: unknown; submitted: unknown }

export type ReceiptStatus = 'applied' | 'duplicate' | 'conflict' | 'rejected'
export type CommandReceipt = {
  operationId: string
  entityId: string
  status: ReceiptStatus
  revision?: number | null
  changedIds: string[]
  serverTime: string
  completion?: CompletionReceipt | null
  session?: SessionReceipt | null
  credit?: CreditReceipt | null
  conflict?: ConflictReceipt | null
  errors?: FieldError[] | null
}

/** Auth, revocation, version or cursor problems: not command receipts. */
export type ProtocolError = { error: string; message: string }

export type ChangeItem = { phase: 'snapshot' | 'change'; entityKind: string; entityId: string; revision: number; op: 'upsert' | 'remove'; data: unknown }
export type ChangesPage = { scope: string; items: ChangeItem[]; nextCursor: string; hasMore: boolean }

/** A step as the run view publishes it (prompts scope carries promptText; progress does not). */
export type RunStep = {
  stepId: string
  revision: number
  position: number
  area: string
  minutes: number
  stoppingRule: string
  reviewGate: string | null
  promptRef: string
  state: 'open' | 'completed' | 'superseded'
  generation: number
  equipment: string[]
  promptText: string | null
}

export type RunView = {
  id: string
  revision: number
  programmeId: string
  programmeVersion: string
  purpose: string
  runKind: 'programme' | 'one_off'
  state: 'active' | 'archived'
  currentStepId: string | null
  steps: RunStep[]
}

export type CandidateView = {
  id: string
  revision: number
  ideaId?: string
  intendedEffect?: string
  sourceRunId?: string | null
  sourceStepId?: string | null
  targetSongId?: string | null
  targetSongRevision?: number | null
  section?: string | null
  state: string
  decisionNote?: string | null
  updatedAt?: string
}

export type PreferenceView = {
  id: string
  revision: number
  kind: 'preference' | 'statement' | 'teacher_instruction' | 'observation' | 'hypothesis'
  key: string
  value: string | null
  consented: boolean
  state: 'active' | 'forgotten'
  updatedAt: string
}

export type BookCheckpointView = {
  id: string
  revision: number
  bookId: string
  unit: string
  stage: string
  field: string
  remainingSeconds: number
  source: string
  updatedAt: string
}

/** The phone's writing modes on U6 (Paper and Obsidian primary, plus optional Write here and Listening). */
export type WorkMode = 'paper' | 'obsidian' | 'typed' | 'listening'

// ---- Unified Writing History & Review response (/api/practise-hub/v2/writing/history) ----

export type WritingTimelineEntry = {
  id: string
  kind: string
  date: string
  occurredAt: string
  title: string
  programmeId: string | null
  runId: string | null
  purpose: string | null
  purposeGroup: 'Restart' | 'Sharpen' | 'Explore' | string
  day: number | null
  totalDays: number | null
  area: string
  medium: 'paper' | 'obsidian' | 'in-app' | 'listening' | 'unknown' | string
  sessionId: string | null
  sessionRevision: number | null
  recordedSeconds: number | null
  creditedMinutes: number
  untimed: boolean
  estimated: boolean
  state: string
  source: string
  songId: string | null
  songTitle: string | null
  reasons: string[]
  legacyGap: string | null
  overlapReview: { reviewId: string; workoutRef: string } | null
  candidateState: string | null
  decisionNote: string | null
}

export type WritingPurposeReview = {
  purpose: 'Restart' | 'Sharpen' | 'Explore' | string
  completedAttempts: number
  reportedMinutes: number
  untimedSessions: number
  candidatesTried: number
  candidatesKeptOrAdapted: number
  listenerNotes: string[]
  corrections: string[]
  evidenceIds: string[]
  observation: string
}

export type WritingHistoryResponse = {
  writingHabit: { habitId: number | null; name: string | null; mappedExplicitly: boolean }
  summary: {
    completedSteps: number
    reportedMinutes: number
    creditedMinutes: number
    untimedSessions: number
    totalEntries: number
    legacyGaps: number
    headline: string
  }
  entries: WritingTimelineEntry[]
  preferences: { id: string; revision: number; kind: string; key: string; value: string | null; consented: boolean; updatedAt: string }[]
  bookCheckpoints: BookCheckpointView[]
  candidates: {
    id: string
    revision: number
    ideaId: string
    intendedEffect: string
    sourceRunId: string | null
    sourceStepId: string | null
    targetSongId: string | null
    targetSongTitle: string | null
    targetSongRevision: number | null
    section: string | null
    state: string
    decisionNote: string | null
    updatedAt: string
  }[]
  songs: { uid: string; id: number; title: string; stage: string; revision: number; archived: boolean }[]
  review: {
    evidenceBasis: string
    byPurpose: WritingPurposeReview[]
    nextTest: { title: string; programmeId: string; reason: string; evidenceIds: string[] }
  }
}
