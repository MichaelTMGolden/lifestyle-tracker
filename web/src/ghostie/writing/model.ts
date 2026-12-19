// Ghostie Writing: the pure rules behind the phone screens. No DOM, no storage,
// no network, so the node tests exercise them directly.
import type {
  BookCheckpointView,
  CommandReceipt,
  PreferenceView,
  ProtocolError,
  RunStep,
  RunView,
  WorkMode,
  WritingTimelineEntry,
} from './types.ts'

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

export const WRITING_AREA_LABELS: Record<string, string> = {
  observation_ideas: 'Observation & ideas',
  imagery_wordcraft: 'Imagery & wordcraft',
  hooks_central_line: 'Hooks & central line',
  rhythm_prosody: 'Rhythm & prosody',
  structure_arc: 'Structure & arc',
  revision_finishing: 'Revision & finishing',
  unknown: 'General writing',
}

export function inferWritingArea(rawArea: string | null | undefined, promptRef?: string | null): string {
  if (rawArea && rawArea !== 'unknown' && rawArea in WRITING_AREA_LABELS) return rawArea
  const prefix = (promptRef ?? '').split('.')[0].toLowerCase()
  switch (prefix) {
    case 'low-friction':
    case 'observation': return 'observation_ideas'
    case 'imagery':
    case 'metaphor':
    case 'prose-clarity':
    case 'word-ladder': return 'imagery_wordcraft'
    case 'hooks': return 'hooks_central_line'
    case 'prosody':
    case 'keys-roman':
    case 'stress': return 'rhythm_prosody'
    case 'one-sitting':
    case 'connecting':
    case 'consumption': return 'structure_arc'
    case 'subtext':
    case 'subtext-scenes':
    case 'franklin-copywork':
    case 'copywork': return 'revision_finishing'
    default: return 'unknown'
  }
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

// ---------------------------------------------------------------- prompt screen & modes (U6, M07)

export const MODE_LABEL: Record<WorkMode, string> = {
  paper: 'Paper',
  obsidian: 'Obsidian',
  typed: 'Write here',
  listening: 'Listening',
}

/** The single completion action changes its words with the chosen mode. */
export function completionLabel(mode: WorkMode): string {
  switch (mode) {
    case 'paper': return 'Done on paper'
    case 'obsidian': return 'Done in Obsidian'
    case 'typed': return 'Done writing'
    case 'listening': return 'Done listening'
  }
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

export const FIVE_ANGLES_FIELDS = [
  { id: 'direct', label: '1. Direct truth', placeholder: 'Say the emotional truth plainly' },
  { id: 'image', label: '2. Concrete image', placeholder: 'Show it through one physical object or moment' },
  { id: 'symbol', label: '3. Symbol', placeholder: 'Carry it through a recurring emblem' },
  { id: 'crowd', label: '4. Crowd line', placeholder: 'Write the line a room could shout back' },
  { id: 'natural', label: '5. Natural speech', placeholder: 'How you would actually say it aloud' },
] as const
export type AngleFieldId = typeof FIVE_ANGLES_FIELDS[number]['id']

export function isFiveAnglesStep(step: Pick<RunStep, 'promptRef'> | null | undefined): boolean {
  return step?.promptRef === 'hooks.0'
}

export function isListeningStep(step: Pick<RunStep, 'promptRef' | 'promptText'> | null | undefined): boolean {
  if (!step) return false
  return step.promptRef.startsWith('consumption.') || /\blisten|\bconsumption\b|\breference track\b/i.test(step.promptText ?? '')
}

/** Generate-first / delayed-review challenges hide scores and critique until the agreed review gate. */
export function isCritiqueHidden(run: RunView | null, step: RunStep | null, locals: LocalStepState[] = [], reviewTimingPref = 'end_of_run'): boolean {
  if (!run) return true
  const remaining = currentStep(run, locals) !== null
  if (!remaining) return false
  if (step?.reviewGate) return true
  if (reviewTimingPref === 'end_of_run') return true
  if (/restart|ignition/i.test(run.purpose)) return true
  return false
}

// ---------------------------------------------------------------- coaching memory / preferences (M03)

export const PREF_KEYS = {
  sessionLength: 'writing.session_length',
  focus: 'writing.focus',
  medium: 'writing.medium',
  reviewTiming: 'writing.review_timing',
  suggestLyrics: 'writing.suggest_lyrics',
} as const

export type WritingBriefing = {
  preferredMinutes: number | null
  focus: string | null
  medium: WorkMode | null
  reviewTiming: 'end_of_run' | 'after_each_step' | 'weekly'
  /** Default OFF: supply prompts and constraints only; never suggest lyrics unless explicitly enabled. */
  suggestLyrics: boolean
}

export function readBriefing(prefs: Pick<PreferenceView, 'key' | 'value' | 'state'>[]): WritingBriefing {
  const active = new Map(prefs.filter(p => p.state === 'active' && p.value !== null).map(p => [p.key, p.value!]))
  const minsRaw = active.get(PREF_KEYS.sessionLength)
  const mins = minsRaw && /^\d+$/.test(minsRaw) ? Number(minsRaw) : null
  const med = active.get(PREF_KEYS.medium)
  const medium: WorkMode | null = med === 'paper' || med === 'obsidian' || med === 'typed' || med === 'listening' ? med : null
  const rt = active.get(PREF_KEYS.reviewTiming)
  const reviewTiming = rt === 'after_each_step' || rt === 'weekly' ? rt : 'end_of_run'
  return {
    preferredMinutes: mins,
    focus: active.get(PREF_KEYS.focus) ?? null,
    medium,
    reviewTiming,
    suggestLyrics: active.get(PREF_KEYS.suggestLyrics) === 'true',
  }
}

export function explainPreferenceInfluence(prefs: Pick<PreferenceView, 'key' | 'value' | 'state'>[]): string[] {
  const b = readBriefing(prefs)
  const notes: string[] = []
  if (b.preferredMinutes !== null) notes.push(`Preferred session length (${b.preferredMinutes} min) shapes time ranking.`)
  if (b.focus) notes.push(`Saved focus (${b.focus}) ranks matching craft drills and prompts first.`)
  if (b.medium) notes.push(`Default working place set to ${MODE_LABEL[b.medium]} from your saved preference.`)
  if (b.reviewTiming === 'end_of_run') notes.push('Feedback and critique stay hidden until the end of the challenge.')
  if (!b.suggestLyrics) notes.push('Prompts & constraints only (lyric suggestions off).')
  else notes.push('Co-writing lyric suggestions enabled per explicit request.')
  return notes
}

// ---------------------------------------------------------------- choose next exercise (M05)

export type AvailableTime = 'under_2m' | '5m' | '8_12m' | 'longer' | 'silent'
export type EquipmentChoice = 'phone_only' | 'notebook' | 'studio'

export type RankedRecommendation = {
  kind: 'conflict_review' | 'resume_partial' | 'challenge_step' | 'short_drill' | 'quick_capture' | 'book_stage' | 'due_copywork' | 'silent_prep' | 'start_programme'
  title: string
  minutes: number | null
  explanation: string
  preferenceReason: string | null
  /** Crucial invariant: a <2m capture or 5m drill never marks a 12-min challenge step done! */
  completesChallengeStep: boolean
  targetId?: string
}

export function rankNextExercise(input: {
  run: RunView | null
  locals: LocalStepState[]
  hasConflict?: boolean
  partialAnglesCount?: number
  time: AvailableTime
  equipment?: EquipmentChoice
  restState?: boolean
  songGoal?: string | null
  prefs?: Pick<PreferenceView, 'key' | 'value' | 'state'>[]
  bookCheckpoint?: BookCheckpointView | null
  dueCopyworkId?: string | null
  catalogue: Catalogue
}): RankedRecommendation {
  const briefing = readBriefing(input.prefs ?? [])
  const step = input.run ? currentStep(input.run, input.locals) : null
  const stepTitle = step && input.run ? (findPrompt(input.catalogue, step.promptRef)?.title ?? input.run.purpose) : null
  const stepDay = step && input.run ? dayOf(input.run, step).day : null
  const prefNote = briefing.focus
    ? `Influenced by your saved "${briefing.focus}" focus preference.`
    : briefing.preferredMinutes
      ? `Influenced by your saved ${briefing.preferredMinutes}-min session preference.`
      : null

  if (input.hasConflict) {
    return {
      kind: 'conflict_review',
      title: 'Review conflicting step edit',
      minutes: null,
      explanation: 'Two edits to the active step disagree. Keep both visible and choose one before moving on.',
      preferenceReason: null,
      completesChallengeStep: false,
    }
  }

  if (input.restState || input.time === 'silent') {
    if (step && isListeningStep(step)) {
      return {
        kind: 'challenge_step',
        title: `Day ${stepDay} · ${stepTitle} (listening / silent)`,
        minutes: step.minutes,
        explanation: 'Vocal rest or no place to sing — this listening step needs no singing or written lyric.',
        preferenceReason: prefNote,
        completesChallengeStep: true,
        targetId: step.stepId,
      }
    }
    return {
      kind: 'silent_prep',
      title: 'Stress Marking · Silent rhythm & prosody prep',
      minutes: 5,
      explanation: input.restState
        ? 'Vocal rest is active — silent stress marking keeps your voice rested and leaves your vocal check untouched.'
        : 'No place to sing — mark stresses and audience cues silently; the performance test stays open.',
      preferenceReason: prefNote,
      completesChallengeStep: false,
      targetId: 'stress-marking',
    }
  }

  if (input.time === 'under_2m') {
    return {
      kind: 'quick_capture',
      title: 'Capture a line, image or overheard rhythm',
      minutes: 1,
      explanation: 'Under 2 minutes available — save one raw fragment locally without rushing or closing an open challenge day.',
      preferenceReason: null,
      completesChallengeStep: false,
    }
  }

  if (input.time === '5m') {
    if (step && step.minutes <= 5) {
      return {
        kind: 'challenge_step',
        title: `Day ${stepDay} · ${stepTitle}`,
        minutes: step.minutes,
        explanation: `Fits your 5-minute window (${step.minutes} min).`,
        preferenceReason: prefNote,
        completesChallengeStep: true,
        targetId: step.stepId,
      }
    }
    if (input.dueCopyworkId) {
      return {
        kind: 'due_copywork',
        title: 'Delayed Copywork reconstruction',
        minutes: 5,
        explanation: step
          ? `A Copywork card is due and fits 5 minutes; Day ${stepDay} (${step.minutes} min) stays open.`
          : 'Your delayed Copywork card cooled off and is ready to reconstruct from hints.',
        preferenceReason: prefNote,
        completesChallengeStep: false,
        targetId: input.dueCopyworkId,
      }
    }
    return {
      kind: 'short_drill',
      title: 'Word Ladder · One verb–noun pairing',
      minutes: 5,
      explanation: step
        ? `5 minutes available with a ${step.minutes}-min step open — this short drill logs its own practice and leaves Day ${stepDay} open.`
        : '5-minute standalone verb–noun craft drill.',
      preferenceReason: prefNote,
      completesChallengeStep: false,
      targetId: 'word-ladder',
    }
  }

  if (step && (input.partialAnglesCount ?? 0) > 0) {
    return {
      kind: 'resume_partial',
      title: `Resume Day ${stepDay} · ${stepTitle}`,
      minutes: step.minutes,
      explanation: `You saved ${input.partialAnglesCount} of 5 angles earlier. Pick up right where you stopped.`,
      preferenceReason: prefNote,
      completesChallengeStep: true,
      targetId: step.stepId,
    }
  }

  if (step && (input.time === '8_12m' ? step.minutes <= 15 : true)) {
    const goalLine = input.songGoal ? ` Supports pinned goal "${input.songGoal}" via text prep.` : ''
    return {
      kind: 'challenge_step',
      title: `Day ${stepDay} · ${stepTitle}`,
      minutes: step.minutes,
      explanation: `First unfinished step in ${input.run!.purpose} (${step.minutes} min).${goalLine}`,
      preferenceReason: prefNote,
      completesChallengeStep: true,
      targetId: step.stepId,
    }
  }

  if (input.bookCheckpoint && input.bookCheckpoint.remainingSeconds > 0) {
    const remMin = Math.max(1, Math.ceil(input.bookCheckpoint.remainingSeconds / 60))
    return {
      kind: 'book_stage',
      title: `Resume book · ${input.bookCheckpoint.unit} (${input.bookCheckpoint.stage})`,
      minutes: remMin,
      explanation: `${input.bookCheckpoint.remainingSeconds}s remaining where you paused on ${input.bookCheckpoint.source}.`,
      preferenceReason: prefNote,
      completesChallengeStep: false,
      targetId: input.bookCheckpoint.id,
    }
  }

  if (input.dueCopyworkId) {
    return {
      kind: 'due_copywork',
      title: 'Delayed Copywork reconstruction',
      minutes: 6,
      explanation: 'Your delayed Copywork card is due for reconstruction from hints.',
      preferenceReason: prefNote,
      completesChallengeStep: false,
      targetId: input.dueCopyworkId,
    }
  }

  return {
    kind: 'start_programme',
    title: '7-Day Low-Friction Restart',
    minutes: 10,
    explanation: 'No active challenge step open — optional 10-minute restart with no feedback until Day 7.',
    preferenceReason: prefNote,
    completesChallengeStep: false,
    targetId: 'restart-7',
  }
}

// ---------------------------------------------------------------- create one-off, continue, pivot (M04, M11)

export type DraftStepInput = {
  promptRef: string
  title: string
  promptText: string | null
  minutes: number
  area: string
  stoppingRule: string
  reviewGate: string | null
  equipment: string[]
}

export function buildOneOffDraft(
  source: { kind: 'catalogue'; step: CatalogueStep } | { kind: 'custom'; title: string; promptText: string; minutes: number; area: string; reviewTiming: string },
): { programmeId: string; title: string; runKind: 'one_off'; steps: DraftStepInput[] } {
  if (source.kind === 'catalogue') {
    const s = source.step
    return {
      programmeId: 'one-off',
      title: s.title,
      runKind: 'one_off',
      steps: [{
        promptRef: s.promptRef,
        title: s.title,
        promptText: s.promptText,
        minutes: s.minutes,
        area: s.area,
        stoppingRule: s.stoppingRule,
        reviewGate: s.reviewGate,
        equipment: s.equipment,
      }],
    }
  }
  const mins = Math.max(1, Math.min(120, Math.round(source.minutes || 10)))
  return {
    programmeId: 'one-off',
    title: source.title.trim() || 'One-off writing prompt',
    runKind: 'one_off',
    steps: [{
      promptRef: 'custom.oneoff.prompt',
      title: source.title.trim() || 'One-off writing prompt',
      promptText: source.promptText.trim(),
      minutes: mins,
      area: source.area in WRITING_AREA_LABELS ? source.area : 'unknown',
      stoppingRule: `timebox:${mins}m`,
      reviewGate: source.reviewTiming === 'end_of_run' ? 'Generate first — review only after finishing' : null,
      equipment: [],
    }],
  }
}

/**
 * Continue an existing challenge (e.g. Creative Ignition: 2 days previously reported + 5 lyric days,
 * 10–15 min prior range, Day 7 review rule). Never fabricates missing past prompts or times!
 */
export function buildContinuationDraft(input: {
  title: string
  completedDays: number
  totalDays: number
  focus: 'hooks' | 'low-friction' | 'prosody' | 'consumption'
  priorRangeLabel: string
  reviewRule: string
  catalogue: Catalogue
}): {
  programmeId: string
  title: string
  runKind: 'programme'
  completedDays: number
  priorRangeLabel: string
  reviewRule: string
  steps: DraftStepInput[]
} {
  const total = Math.max(2, Math.min(21, input.totalDays))
  const done = Math.max(1, Math.min(total - 1, input.completedDays))
  const remainingCount = total - done
  const templateId = input.focus === 'hooks' ? 'hooks-7'
    : input.focus === 'prosody' ? 'prosody-7'
    : input.focus === 'consumption' ? 'consumption-7'
    : 'restart-7'
  const template = input.catalogue.programmes.find(p => p.programmeId === templateId) ?? input.catalogue.programmes[0]

  const manualSteps: DraftStepInput[] = Array.from({ length: done }, (_, i) => ({
    promptRef: `manual.checkpoint.${i + 1}`,
    title: `Day ${i + 1} (previously completed — prompt not fabricated)`,
    promptText: null, // Missing past prompt remains unknown unless supplied by the writer!
    minutes: 10,
    area: 'unknown',
    stoppingRule: `prior_range:${input.priorRangeLabel}`,
    reviewGate: input.reviewRule,
    equipment: [],
  }))

  const futureSteps: DraftStepInput[] = Array.from({ length: remainingCount }, (_, idx) => {
    const src = template.steps[idx % template.steps.length]
    return {
      promptRef: src.promptRef,
      title: src.title,
      promptText: src.promptText,
      minutes: src.minutes,
      area: src.area,
      stoppingRule: src.stoppingRule,
      reviewGate: input.reviewRule,
      equipment: src.equipment,
    }
  })

  return {
    programmeId: `continue-${input.focus}-${total}`,
    title: input.title.trim() || 'Creative Ignition',
    runKind: 'programme',
    completedDays: done,
    priorRangeLabel: input.priorRangeLabel,
    reviewRule: input.reviewRule,
    steps: [...manualSteps, ...futureSteps],
  }
}

export type PivotStepSnapshot = {
  stepId: string
  revision: number
  position: number
  day: number
  title: string
  area: string
  minutes: number
  stoppingRule: string
  reviewGate: string | null
  equipment: string[]
  promptRef: string
  promptText: string
}

/**
 * Pivot ONLY the unfinished steps of an active run (M11).
 * Completed days stay untouched; each open step gets revision = old.revision + 1.
 */
export function buildPivotDraft(
  run: RunView,
  locals: LocalStepState[],
  focus: 'hooks' | 'prosody' | 'consumption' | 'low-friction' | 'subtext',
  catalogue: Catalogue,
): { keptSteps: RunStep[]; replacementSteps: PivotStepSnapshot[]; focusLabel: string } {
  const mine = new Map(locals.filter(l => l.runId === run.id).map(l => [l.stepId, l.state]))
  const steps = liveSteps(run)
  const isDone = (s: RunStep) => {
    const l = mine.get(s.stepId)
    if (l === 'done') return true
    if (l === 'undone') return false
    return s.state === 'completed'
  }
  const keptSteps = steps.filter(isDone)
  const openSteps = steps.filter(s => !isDone(s))
  const progId = focus === 'hooks' ? 'hooks-7'
    : focus === 'prosody' ? 'prosody-7'
    : focus === 'consumption' ? 'consumption-7'
    : focus === 'subtext' ? 'subtext-21'
    : 'restart-7'
  const sourceProg = catalogue.programmes.find(p => p.programmeId === progId) ?? catalogue.programmes[0]

  const replacementSteps: PivotStepSnapshot[] = openSteps.map((old, idx) => {
    const src = sourceProg.steps[idx % sourceProg.steps.length]
    return {
      stepId: old.stepId,
      revision: old.revision + 1,
      position: old.position,
      day: old.position + 1,
      title: src.title,
      area: src.area,
      minutes: src.minutes,
      stoppingRule: src.stoppingRule,
      reviewGate: old.reviewGate ?? src.reviewGate,
      equipment: src.equipment,
      promptRef: src.promptRef,
      promptText: src.promptText,
    }
  })

  const focusLabels: Record<typeof focus, string> = {
    hooks: 'Lyric hooks & central lines',
    prosody: 'Prosody & rhythmic placement',
    consumption: 'Deliberate listening & study',
    'low-friction': 'Low-friction restart prompts',
    subtext: 'Subtext, metaphor & concrete imagery',
  }

  return { keptSteps, replacementSteps, focusLabel: focusLabels[focus] }
}

// ---------------------------------------------------------------- books (M17) & short craft drills (M18)

export type BookStageDef = {
  stageId: string
  title: string
  minutes: number
  fieldId: string
  prompt: string
  /** Audio-dependent stages stay reserved for desktop Practise Hub; text-capable stages load on phone. */
  audioRequired: boolean
}

export type BookUnitDef = {
  bookId: string
  bookTitle: string
  unitId: string
  unitTitle: string
  warmupMinutes: number
  stages: BookStageDef[]
}

export const BOOK_CURRICULA: BookUnitDef[] = [
  {
    bookId: 'pat-pattison-writing-better-lyrics',
    bookTitle: 'Object Writing & Lyric Structure',
    unitId: 'unit-1-sense-bound',
    unitTitle: 'Unit 1 · Sense-Bound Detail to Verse',
    warmupMinutes: 2,
    stages: [
      {
        stageId: 'stage-1-dive',
        title: 'Stage 1 · Five-Minute Sensory Dive',
        minutes: 5,
        fieldId: 'sensory_notes',
        prompt: 'Pick one real room at dawn. Write tactile, smell and sound details only for 5 minutes.',
        audioRequired: false,
      },
      {
        stageId: 'stage-2-boxes',
        title: 'Stage 2 · Three-Box Progression',
        minutes: 10,
        fieldId: 'three_boxes',
        prompt: 'Distil three progressive stakes for Verse 1, Verse 2 and Bridge in one sentence each.',
        audioRequired: false,
      },
      {
        stageId: 'stage-3-prosody-sing',
        title: 'Stage 3 · Live Groove & Pitch Phrasing Check',
        minutes: 8,
        fieldId: 'live_take',
        prompt: 'Sing Verse 1 against the live backing loop and compare downbeat placement.',
        audioRequired: true,
      },
    ],
  },
  {
    bookId: 'rhetoric-of-hooks',
    bookTitle: 'Figures of Rhetoric for Songwriters',
    unitId: 'unit-2-turns',
    unitTitle: 'Unit 2 · Contrast & Callback Turns',
    warmupMinutes: 2,
    stages: [
      {
        stageId: 'stage-1-contrast',
        title: 'Stage 1 · Claim vs Reality',
        minutes: 5,
        fieldId: 'contrast_pairs',
        prompt: 'Draft three two-line contrasts where line two quietly disproves line one.',
        audioRequired: false,
      },
      {
        stageId: 'stage-2-reframe',
        title: 'Stage 2 · Final Chorus Reframe',
        minutes: 10,
        fieldId: 'reframe_hook',
        prompt: 'Keep the exact chorus line unchanged; write a 3-line bridge that reverses what the chorus means.',
        audioRequired: false,
      },
    ],
  },
]

export type CraftDrillDef = {
  id: 'word-ladder' | 'sensory-imagery' | 'subtext-scene' | 'stress-marking' | 'delayed-copywork'
  title: string
  minutes: number
  area: string
  instruction: string
}

export const CRAFT_DRILLS: CraftDrillDef[] = [
  {
    id: 'word-ladder',
    title: 'Word Ladder · Verb–Noun Pairing',
    minutes: 5,
    area: 'imagery_wordcraft',
    instruction: 'List 5 concrete nouns from one room and 5 physical verbs from an unrelated trade. Cross-pair the sharpest two.',
  },
  {
    id: 'sensory-imagery',
    title: 'Sensory Imagery · Zero Abstractions',
    minutes: 5,
    area: 'imagery_wordcraft',
    instruction: 'Describe tension between two people using three physical details (sound, touch, light) without naming any emotion.',
  },
  {
    id: 'subtext-scene',
    title: 'Subtext · Talk About X, Fight About Y',
    minutes: 6,
    area: 'revision_finishing',
    instruction: 'Write 6 lines of dialogue about locking up a room where the real argument is about leaving for good.',
  },
  {
    id: 'stress-marking',
    title: 'Stress Marking · Silent Prosody Prep',
    minutes: 5,
    area: 'rhythm_prosody',
    instruction: 'Mark the natural spoken stresses (/) on four draft lines and circle any unstressed word sitting on beat 1.',
  },
  {
    id: 'delayed-copywork',
    title: 'Delayed Copywork · Reconstruct from Hints',
    minutes: 6,
    area: 'revision_finishing',
    instruction: 'Save structural hints from a studied stanza, let it cool for your chosen interval, then reconstruct from hints before checking the source.',
  },
]

export type CopyworkCard = {
  id: string
  sourceLabel: string
  /** Private study excerpt: strictly withheld during cooling and reconstruction! */
  sourceText: string
  hints: string
  intervalMinutes: number
  createdAtMs: number
  dueAtMs: number
  reconstruction: string | null
  completedAtMs: number | null
}

/**
 * View of a Copywork card safe to render in the UI (M18):
 * NEVER exposes `sourceText` until `completedAtMs !== null` (after reconstruction is submitted after `dueAtMs`)!
 */
export function copyworkPromptView(card: CopyworkCard, nowMs: number): {
  status: 'cooling' | 'due' | 'completed'
  remainingMinutes: number
  hints: string
  sourceLabel: string
  revealedSource: string | null
  reconstruction: string | null
} {
  if (card.completedAtMs !== null) {
    return {
      status: 'completed',
      remainingMinutes: 0,
      hints: card.hints,
      sourceLabel: card.sourceLabel,
      revealedSource: card.sourceText,
      reconstruction: card.reconstruction,
    }
  }
  if (nowMs < card.dueAtMs) {
    return {
      status: 'cooling',
      remainingMinutes: Math.max(1, Math.ceil((card.dueAtMs - nowMs) / 60_000)),
      hints: card.hints,
      sourceLabel: card.sourceLabel,
      revealedSource: null, // Strictly hidden!
      reconstruction: null,
    }
  }
  return {
    status: 'due',
    remainingMinutes: 0,
    hints: card.hints,
    sourceLabel: card.sourceLabel,
    revealedSource: null, // Still hidden until reconstruction is submitted!
    reconstruction: null,
  }
}

// ---------------------------------------------------------------- candidate statuses (M16)

export const CANDIDATE_STATUS_LABEL: Record<string, string> = {
  received: 'Received · Waiting for Studio',
  awaiting_audition: 'Awaiting audition in Studio',
  needs_review: 'Target song changed or archived · Held for review',
  kept: 'Kept in Studio',
  adapted: 'Adapted in Studio',
  passed: 'Passed after audition',
  removed: 'Removed in Studio',
}

// ---------------------------------------------------------------- history filtering & honest counts (M02)

export type HistoryFilter = {
  dateFrom?: string
  dateTo?: string
  programmeId?: string
  area?: string
  songId?: string
  medium?: string
}

export function filterHistoryEntries(entries: WritingTimelineEntry[], filter: HistoryFilter): WritingTimelineEntry[] {
  return entries.filter(e => {
    if (filter.dateFrom && e.date < filter.dateFrom) return false
    if (filter.dateTo && e.date > filter.dateTo) return false
    if (filter.programmeId && e.programmeId !== filter.programmeId) return false
    if (filter.area && e.area !== filter.area) return false
    if (filter.songId && e.songId !== filter.songId) return false
    if (filter.medium && e.medium !== filter.medium) return false
    return true
  })
}

export function formatHonestSummary(completedSteps: number, reportedMinutes: number, untimedSessions: number): string {
  const p = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`
  return `${p(completedSteps, 'day', 'days')} done · ${p(reportedMinutes, 'minute', 'minutes')} reported · ${p(untimedSessions, 'session', 'sessions')} untimed`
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

/** Title of the exercise this phone actually saved, from the local prompt snapshot. */
export function savedExerciseTitle(
  catalogue: Catalogue,
  saved: { promptRef: string; day: number },
  fallback = 'Exercise',
): string {
  if (saved.promptRef.startsWith('manual.')) return `Day ${saved.day} checkpoint`
  return findPrompt(catalogue, saved.promptRef)?.title ?? fallback
}

/** Catalogue title for a prompt ref. Never returns the raw machine id. */
export function humanPromptTitle(catalogue: Catalogue, promptRef: unknown): string | null {
  if (typeof promptRef !== 'string' || !promptRef) return null
  if (promptRef.startsWith('manual.')) return 'Manual checkpoint'
  return findPrompt(catalogue, promptRef)?.title ?? null
}

function promptRefOf(value: unknown): string | null {
  if (!value || typeof value !== 'object') return null
  const ref = (value as { promptRef?: unknown }).promptRef
  return typeof ref === 'string' && ref ? ref : null
}

/** Human-readable conflict comparison: local saved title vs service current title. */
export function conflictCompareLines(input: {
  catalogue: Catalogue
  local: { promptRef: string; day: number; mode: WorkMode; minutes: number | null }
  current: unknown
  currentRevision: number | null | undefined
  servicePromptRef?: string | null
}): { localTitle: string; serviceTitle: string; localLine: string; serviceLine: string } {
  const localTitle = savedExerciseTitle(input.catalogue, input.local)
  const serviceRef = promptRefOf(input.current) ?? input.servicePromptRef ?? null
  const serviceTitle = humanPromptTitle(input.catalogue, serviceRef) ?? 'Current exercise'
  const localLine = `${localTitle} · Day ${input.local.day} · ${MODE_LABEL[input.local.mode]} · ${timeLabel(input.local.minutes)}`
  const rev = input.currentRevision != null ? ` (Rev ${input.currentRevision})` : ''
  const serviceLine = serviceRef
    ? `${serviceTitle}${rev}`
    : input.currentRevision != null ? `Revision ${input.currentRevision}` : 'Changed'
  return { localTitle, serviceTitle, localLine, serviceLine }
}

/**
 * True when a transport error means the command never left this phone.
 * Timeouts and lost replies after dispatch stay possibly-sent.
 */
export function neverDispatched(err: unknown): boolean {
  const name = typeof err === 'object' && err && 'name' in err ? String((err as { name: unknown }).name) : ''
  if (name === 'AbortError' || name === 'TimeoutError') return false
  const message = err instanceof Error ? err.message : String(err ?? '')
  if (/timed?\s*out|timeout|aborted|lost reply/i.test(message) && !/offline/i.test(message)) return false
  if (/offline|ERR_INTERNET_DISCONNECTED|INTERNET_DISCONNECTED/i.test(message)) return true
  if (typeof navigator !== 'undefined' && navigator.onLine === false) return true
  if (/Failed to fetch|NetworkError|Load failed|network request failed|network is unreachable/i.test(message)) {
    // While the browser reports online, a failed fetch can be a lost reply.
    return typeof navigator === 'undefined' || navigator.onLine === false
  }
  return false
}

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

// ---------------------------------------------------------------- preview (M04, M11)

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
