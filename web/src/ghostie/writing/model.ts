// Ghostie Writing: the pure rules behind the phone screens. No DOM, no storage,
// no network, so the node tests exercise them directly.
import type { CommandReceipt, ProtocolError, RunStep, RunView, WorkMode } from './types.ts'

// ---------------------------------------------------------------- catalogue

export type CatalogueStep = {
  position: number; day: number; promptRef: string; focus: string; title: string; promptText: string
  minutes: number; area: string; stoppingRule: string; reviewGate: string | null; equipment: string[]
}
export type CatalogueProgramme = { programmeId: string; title: string; runKind: 'programme' | 'one_off'; days: number; focus: string[]; steps: CatalogueStep[] }
export type Catalogue = { catalogueVersion: string; programmes: CatalogueProgramme[] }

export function findPrompt(catalogue: Catalogue, promptRef: string): CatalogueStep | null {
  for (const p of catalogue.programmes) for (const s of p.steps) if (s.promptRef === promptRef) return s
  return null
}

// ---------------------------------------------------------------- next exercise (M05)

/** The live (non-superseded) revision of each step, in programme order. */
export function liveSteps(run: RunView): RunStep[] {
  const byId = new Map<string, RunStep>()
  for (const s of run.steps) {
    if (s.state === 'superseded') continue
    const prev = byId.get(s.stepId)
    if (!prev || s.revision > prev.revision) byId.set(s.stepId, s)
  }
  return [...byId.values()].sort((a, b) => a.position - b.position)
}

/** A local completion the service has not acknowledged yet, or a local undo of one. */
export type LocalStepState = { runId: string; stepId: string; state: 'done' | 'undone' }

/**
 * The first unfinished step. Derived only from the step states (and this phone's own
 * unsent completions or undos): never from a calendar date, timer expiry, mood, score
 * or a habit tap, which is why none of those are parameters.
 */
export function currentStep(run: RunView, local: LocalStepState[] = []): RunStep | null {
  if (run.state !== 'active') return null
  const mine = new Map(local.filter(l => l.runId === run.id).map(l => [l.stepId, l.state]))
  return liveSteps(run).find(s => {
    const l = mine.get(s.stepId)
    if (l === 'done') return false
    if (l === 'undone') return true
    return s.state === 'open'
  }) ?? null
}

/** Which run Writing opens: the primary programme, else a lone one-off. */
export function activeRun(runs: RunView[]): RunView | null {
  const active = runs.filter(r => r.state === 'active')
  return active.find(r => r.runKind === 'programme') ?? (active.length === 1 ? active[0] : null)
}

export function dayOf(run: RunView, step: RunStep) {
  const steps = liveSteps(run)
  return { day: steps.findIndex(s => s.stepId === step.stepId) + 1, total: steps.length }
}

// ---------------------------------------------------------------- prompt screen

export const MODE_LABEL: Record<WorkMode, string> = { paper: 'Paper', obsidian: 'Obsidian' }

/** The single completion action changes its words with the chosen mode. */
export function completionLabel(mode: WorkMode): string {
  return mode === 'paper' ? 'Done on paper' : 'Done in Obsidian'
}

/** Copy transfers the exercise only: title, instruction and duration. Nothing private. */
export function copyText(title: string, prompt: string, minutes: number): string {
  return `${title}\n\n${prompt}\n\n${minutes} min`
}

/**
 * The Obsidian link opens only a reference the writer chose and typed in: an
 * obsidian:// URI or a vault-relative note path. Nothing is searched or created.
 */
export function obsidianHref(ref: string | null | undefined): string | null {
  const r = ref?.trim()
  if (!r) return null
  if (/^obsidian:\/\//i.test(r)) return r
  if (/^[a-z][a-z0-9+.-]*:/i.test(r)) return null // another scheme: not opened
  return `obsidian://open?file=${encodeURIComponent(r)}`
}

// ---------------------------------------------------------------- time

/** Blank stays unknown (null), never zero. Whole minutes, 0–1440. */
export function parseMinutes(text: string): { ok: true; minutes: number | null } | { ok: false; message: string } {
  const t = text.trim()
  if (t === '') return { ok: true, minutes: null }
  if (!/^\d{1,4}$/.test(t)) return { ok: false, message: 'Enter whole minutes, or leave it blank.' }
  const n = Number(t)
  if (n > 1440) return { ok: false, message: 'Enter 1,440 minutes or fewer.' }
  return { ok: true, minutes: n }
}

export const timeLabel = (minutes: number | null) => minutes === null ? 'Not timed' : `${minutes} min`

// ---------------------------------------------------------------- receipt (U6 right)

/** Whether the completion is on this phone's disk yet. Only 'saved' is durable. */
export type LocalSave = 'saving' | 'saved' | 'failed'
/** Where the service is with it: kept apart from the local save. */
export type RemoteState = 'pending' | 'synced' | 'conflict' | 'rejected' | 'paused'

export type ReceiptView = {
  /** Quill and check: only after a durable local save. A failed save never gets them. */
  success: boolean
  localLine: string
  remoteLine: string | null
  tone: 'ok' | 'pending' | 'warn' | 'error'
}

export function receiptView(save: LocalSave, remote: RemoteState): ReceiptView {
  if (save === 'failed') return { success: false, localLine: 'Save failed', remoteLine: 'Not saved on this phone. Copy it before leaving.', tone: 'error' }
  if (save === 'saving') return { success: false, localLine: 'Saving on this phone…', remoteLine: null, tone: 'pending' }
  switch (remote) {
    case 'synced': return { success: true, localLine: 'Saved on this phone', remoteLine: 'Synced', tone: 'ok' }
    case 'conflict': return { success: true, localLine: 'Saved on this phone', remoteLine: 'Needs review', tone: 'warn' }
    case 'rejected': return { success: true, localLine: 'Saved on this phone', remoteLine: 'Needs a fix before it can sync', tone: 'warn' }
    case 'paused': return { success: true, localLine: 'Saved on this phone', remoteLine: 'Sync paused · sign in again', tone: 'warn' }
    default: return { success: true, localLine: 'Saved on this phone', remoteLine: 'Sync pending', tone: 'pending' }
  }
}

// ---------------------------------------------------------------- preview (M04)

/**
 * A preview is bound to the exact draft it showed, the revision it was based on and
 * a one-use id. Any newer edit to the draft, or a change of the base revision, makes
 * it stale; confirming consumes it.
 */
export type Preview = { previewId: string; digest: string; baseRevision: number; catalogueVersion: string; used: boolean }

export function digestOf(value: unknown): string {
  // Stable stringify (sorted keys) then FNV-1a: enough to notice any edit to a draft.
  const stable = (v: unknown): string => Array.isArray(v) ? `[${v.map(stable).join(',')}]`
    : v && typeof v === 'object' ? `{${Object.keys(v as object).sort().map(k => `${JSON.stringify(k)}:${stable((v as Record<string, unknown>)[k])}`).join(',')}}`
      : JSON.stringify(v ?? null)
  let h = 0x811c9dc5
  for (const ch of stable(value)) { h ^= ch.charCodeAt(0); h = Math.imul(h, 0x01000193) >>> 0 }
  return h.toString(16).padStart(8, '0')
}

export function makePreview(draft: unknown, baseRevision: number, catalogueVersion: string, newId: () => string): Preview {
  return { previewId: newId(), digest: digestOf(draft), baseRevision, catalogueVersion, used: false }
}

export function previewValid(p: Preview | null, draft: unknown, baseRevision: number, catalogueVersion: string | null): boolean {
  return !!p && !p.used && p.digest === digestOf(draft) && p.baseRevision === baseRevision
    && (catalogueVersion === null || p.catalogueVersion === catalogueVersion)
}

// ---------------------------------------------------------------- outbox results (§2)

export type Disposition =
  | { kind: 'settled'; receipt: CommandReceipt }
  | { kind: 'conflict'; receipt: CommandReceipt }
  | { kind: 'repair'; receipt: CommandReceipt }
  | { kind: 'pause'; reason: 'auth' | 'revoked' | 'version' | 'grant'; message: string }
  | { kind: 'retry'; afterMs: number | null }

/** What one HTTP answer to a command means for the outbox. */
export function classify(status: number, body: unknown, retryAfter: string | null = null): Disposition {
  const receipt = body && typeof body === 'object' && 'status' in body && 'operationId' in body ? body as CommandReceipt : null
  const err = body && typeof body === 'object' && 'error' in body ? body as ProtocolError : null
  if (status === 200 && receipt && (receipt.status === 'applied' || receipt.status === 'duplicate')) return { kind: 'settled', receipt }
  if (status === 409 && receipt) return { kind: 'conflict', receipt }
  if (status === 422 && receipt) return { kind: 'repair', receipt }
  if (status === 401) return { kind: 'pause', reason: 'auth', message: 'Sign in again to send. Your work stays on this phone.' }
  if (status === 403) return { kind: 'pause', reason: 'revoked', message: err?.message ?? 'This connection can no longer send that.' }
  if (status === 426) return { kind: 'pause', reason: 'version', message: err?.message ?? 'Update the app to keep syncing.' }
  if (status === 409 && err?.error === 'grant_changed') return { kind: 'pause', reason: 'grant', message: err.message }
  const secs = retryAfter && /^\d+$/.test(retryAfter) ? Number(retryAfter) * 1000 : null
  return { kind: 'retry', afterMs: secs }
}

/** Bounded backoff while the page is open: 2 s doubling to 5 min, honouring Retry-After. */
export function backoffMs(attempts: number, serverAfter: number | null): number {
  const own = Math.min(300_000, 2000 * 2 ** Math.max(0, attempts - 1))
  return Math.max(own, serverAfter ?? 0)
}
