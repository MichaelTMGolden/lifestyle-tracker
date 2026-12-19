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
export type CreditReceipt = { sessionId: string; sessionRevision: number; recordedSeconds: number | null; recordedUnknown: boolean; creditedMinutes: number; reasons: string[] }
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

export type CandidateView = { id: string; revision: number; state: string; [k: string]: unknown }

/** The phone's writing modes on U6 (the server also accepts typed and listening). */
export type WorkMode = 'paper' | 'obsidian'
