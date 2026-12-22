// Ghostie Writing on the phone (U6, M02–M19). Two consecutive screens for one
// exercise: the prompt, and the receipt shown only after the completion is on
// this phone's disk. Around them: Writing home with time/context ranking,
// catalogue/one-off/continuation start, remaining-day pivot, short craft drills &
// delayed Copywork, book checkpoints, unified Writing history, Studio candidate
// audition status, editable coaching memory and purpose-grouped Review.
import { Fragment, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { Ico, type IconName } from '../../contrast/icons'
import { useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import catalogueJson from '../../ghostie/writing/writing-catalogue.v1.json'
import {
  activeRun,
  BOOK_CURRICULA,
  buildContinuationDraft,
  buildOneOffDraft,
  buildPivotDraft,
  CANDIDATE_STATUS_LABEL,
  completionLabel,
  conflictCompareLines,
  copyText,
  copyworkPromptView,
  CRAFT_DRILLS,
  dayOf,
  explainPreferenceInfluence,
  filterHistoryEntries,
  findPrompt,
  FIVE_ANGLES_FIELDS,
  formatHonestSummary,
  inferWritingArea,
  isCritiqueHidden,
  isFiveAnglesStep,
  isListeningStep,
  liveSteps,
  makePreview,
  MODE_LABEL,
  obsidianHref,
  parseMinutes,
  PREF_KEYS,
  previewValid,
  rankNextExercise,
  readBriefing,
  receiptView,
  savedExerciseTitle,
  timeLabel,
  WRITING_AREA_LABELS,
  type AngleFieldId,
  type AvailableTime,
  type Catalogue,
  type CatalogueProgramme,
  type EquipmentChoice,
  type LocalSave,
  type Preview,
  type RemoteState,
} from '../../ghostie/writing/model.ts'
import {
  draftKey,
  nextStepFor,
  type Capture,
  type LocalCompletion,
  type OutboxItem,
  type WritingSync,
} from '../../ghostie/writing/sync.ts'
import type {
  RunStep,
  RunView,
  WorkMode,
  WritingPurposeReview,
  WritingTimelineEntry,
} from '../../ghostie/writing/types.ts'
import { newUuid, useWriting, type Snapshot } from '../../ghostie/writing/useWriting.ts'
import './ghostie-writing.css'

const catalogue = catalogueJson as unknown as Catalogue
const ART = '/art/ghostie'
const ART_URLS = [
  'phone-nocturne-780.webp', 'phone-nocturne-1170.webp', 'paper-quill-94.webp', 'paper-quill-188.webp', 'paper-quill-282.webp',
  'ghostie-compact-36.webp', 'ghostie-compact-72.webp', 'ghostie-compact-108.webp', 'ghostie-sigil-128.webp', 'ghostie-sigil-256.webp', 'ghostie-sigil-384.webp',
].map(f => `${ART}/${f}`)

type NamedView = 'home' | 'new' | 'pivot' | 'captures' | 'history' | 'preferences' | 'craft' | 'books' | 'review'
export type View =
  | { name: 'card'; runId?: string }
  | { name: 'receipt'; key: string }
  | { name: NamedView; drillId?: string }

const NAMED_VIEWS: readonly NamedView[] = ['home', 'new', 'pivot', 'captures', 'history', 'preferences', 'craft', 'books', 'review']
const VIEW_KEY = 'pd:ghostie-writing:view'
const readView = (): View | null => { try { return JSON.parse(sessionStorage.getItem(VIEW_KEY) ?? 'null') } catch { return null } }
const saveView = (v: View) => { try { sessionStorage.setItem(VIEW_KEY, JSON.stringify(v)) } catch { /* private mode */ } }

type RunLike = RunView & { pendingOp?: string }

function remoteOf(snap: Snapshot, localKey: string): RemoteState {
  const items = snap.outbox.filter(i => i.localKey === localKey)
  if (items.length === 0) return 'synced'
  if (items.some(i => i.state === 'conflict')) return 'conflict'
  if (items.some(i => i.state === 'repair')) return 'rejected'
  if (snap.status.paused) return 'paused'
  return 'pending'
}

function titleOf(step: RunStep, run: RunView) {
  if (step.promptRef.startsWith('manual.')) return `Day ${step.position + 1} checkpoint`
  return findPrompt(catalogue, step.promptRef)?.title ?? run.purpose
}

/** Large text or an open keyboard: the scene gives way to the task. */
function useCompact() {
  const [compact, setCompact] = useState(false)
  useEffect(() => {
    const check = () => {
      const rootPx = parseFloat(getComputedStyle(document.documentElement).fontSize) || 16
      const vv = window.visualViewport
      const keyboard = !!vv && vv.height < window.innerHeight * 0.75
      setCompact(rootPx >= 22 || keyboard || (vv?.height ?? window.innerHeight) < 460)
    }
    check()
    window.visualViewport?.addEventListener('resize', check)
    window.addEventListener('resize', check)
    return () => { window.visualViewport?.removeEventListener('resize', check); window.removeEventListener('resize', check) }
  }, [])
  return compact
}

/** Pure wall-clock tick for cooling intervals (refreshes every 15s without calling Date.now() during render). */
function useNowMs(): number {
  const [nowMs, setNowMs] = useState(() => Date.now())
  useEffect(() => {
    const id = window.setInterval(() => setNowMs(Date.now()), 15_000)
    return () => clearInterval(id)
  }, [])
  return nowMs
}

function viewFromParams(params: URLSearchParams): View | null {
  if (params.get('open') === 'card') return { name: 'card', runId: params.get('run') || undefined }
  const completion = params.get('completion')
  if (params.get('open') === 'receipt' && completion) return { name: 'receipt', key: completion }
  const v = params.get('view')
  if (v && (NAMED_VIEWS as readonly string[]).includes(v)) return { name: v as NamedView, drillId: params.get('drill') || undefined }
  return null
}

export default function GhostieWritingPage() {
  const w = useWriting()
  const navigate = useNavigate()
  const { state } = useLocation()
  const [params, setParams] = useSearchParams()
  const fromDashboard = state?.writingDashboard === true && params.get('from') === '/writing'
  const [view, setViewState] = useState<View | null>(() => viewFromParams(params) ?? readView())
  const [menuOpen, setMenuOpen] = useState(false)
  const paramFlag = useMemo(() => viewFromParams(params), [params])

  // Consume one-tap entry flags so a reload (or background discard) restores the saved screen.
  useEffect(() => {
    if (!paramFlag) return
    saveView(paramFlag)
    const next = new URLSearchParams(params)
    next.delete('open')
    next.delete('view')
    if (paramFlag.name === 'card') next.delete('run')
    if (paramFlag.name === 'receipt') next.delete('completion')
    if (paramFlag.name === 'craft') next.delete('drill')
    setParams(next, { replace: true, state })
  }, [paramFlag, params, setParams, state])

  const setView = (v: View) => { saveView(v); setViewState(v); setMenuOpen(false); window.scrollTo(0, 0) }

  // Ask the service worker to keep the artwork for offline opening.
  useEffect(() => {
    if (!('serviceWorker' in navigator)) return
    void navigator.serviceWorker.ready.then(reg => reg.active?.postMessage({ type: 'cache-art', urls: ART_URLS })).catch(() => {})
  }, [])

  const leave = () => {
    try { sessionStorage.removeItem(VIEW_KEY) } catch { /* private mode */ }
    if (fromDashboard && window.history.state?.idx > 0) { navigate(-1); return }
    const from = params.get('from')
    navigate(from && from.startsWith('/') && !from.startsWith('//') ? from : '/')
  }
  const backToHome = () => fromDashboard ? leave() : setView({ name: 'home' })

  if (w.phase === 'loading') return <Shell onBack={leave}><p className="gw-note" role="status">Opening Ghostie Writing…</p></Shell>
  if (w.phase === 'no-owner') return <Shell onBack={leave}><section className="gw-body"><h1 className="gw-title">Ghostie Writing</h1><p className="gw-copy">Open this page once while connected. After that it works on this phone without a connection.</p></section></Shell>

  const { sync, snap } = w
  const currentView = paramFlag ?? view
  const run = currentView?.name === 'card' && currentView.runId ? snap.runs.find(r => r.id === currentView.runId) ?? null : activeRun(snap.runs)
  const receiptLocal = currentView?.name === 'receipt' ? snap.locals.find(l => l.key === currentView.key) ?? null : null
  const effective: View = currentView?.name === 'receipt' && !receiptLocal ? { name: 'card' }
    : currentView ?? (run ? { name: 'card' } : { name: 'home' })

  const menu = <Menu open={menuOpen} onToggle={() => setMenuOpen(o => !o)} onPick={setView} w={w} hasActiveProgramme={!!run} />
  const banner = <SyncBanner snap={snap} durable={w.durable} onRetry={async () => { await sync.resume(); await w.syncNow() }} />

  if (effective.name === 'receipt' && receiptLocal) {
    const r = snap.runs.find(x => x.id === receiptLocal.runId) ?? null
    return <Shell onBack={leave} menu={menu}>{banner}<Receipt key={receiptLocal.key} local={receiptLocal} run={r} snap={snap} sync={sync}
      onFinish={leave} onUndone={() => setView({ name: 'card', runId: receiptLocal.runId })} onNext={() => setView({ name: 'card', runId: receiptLocal.runId })} /></Shell>
  }
  if (effective.name === 'new') {
    return <Shell onBack={backToHome} menu={menu}>{banner}<NewProgramme snap={snap} sync={sync} onStarted={id => setView({ name: 'card', runId: id })} /></Shell>
  }
  if (effective.name === 'pivot') {
    const targetRun = snap.runs.find(r => r.state === 'active' && r.runKind === 'programme') ?? run
    return <Shell onBack={backToHome} menu={menu}>{banner}
      <PivotView run={targetRun} snap={snap} sync={sync} onDone={id => setView({ name: 'card', runId: id })} onCancel={() => setView({ name: 'home' })} />
    </Shell>
  }
  if (effective.name === 'captures') {
    return <Shell onBack={backToHome} menu={menu}>{banner}<Captures snap={snap} sync={sync} run={run} /></Shell>
  }
  if (effective.name === 'history') {
    return <Shell onBack={backToHome} menu={menu}>{banner}<HistoryView snap={snap} sync={sync} onRefresh={() => w.syncNow()} /></Shell>
  }
  if (effective.name === 'preferences') {
    return <Shell onBack={backToHome} menu={menu}>{banner}<PreferencesView snap={snap} sync={sync} /></Shell>
  }
  if (effective.name === 'craft') {
    return <Shell onBack={backToHome} menu={menu}>{banner}<CraftDrillsView snap={snap} sync={sync} initialDrillId={effective.drillId} /></Shell>
  }
  if (effective.name === 'books') {
    return <Shell onBack={backToHome} menu={menu}>{banner}<BooksView snap={snap} sync={sync} /></Shell>
  }
  if (effective.name === 'review') {
    return <Shell onBack={backToHome} menu={menu}>{banner}<ReviewView snap={snap} sync={sync} onStartNext={() => setView({ name: 'new' })} /></Shell>
  }
  if (effective.name === 'card' && run) {
    const step = nextStepFor(run, snap.locals)
    if (step) return <Shell onBack={leave} menu={menu}>{banner}<PromptCard key={`${run.id}:${step.stepId}:${step.revision}`} run={run} step={step} snap={snap} sync={sync}
      onSaved={key => setView({ name: 'receipt', key })} /></Shell>
  }
  return <Shell onBack={leave} menu={menu}>{banner}<Home snap={snap} sync={sync}
    onOpen={id => setView({ name: 'card', runId: id })}
    onNavigate={setView}
    onFinish={leave} /></Shell>
}

// ------------------------------------------------------------------ frame

function Shell({ children, onBack, menu }: { children: ReactNode; onBack: () => void; menu?: ReactNode }) {
  return <div className="gw">
    <header className="gw-header">
      <button type="button" className="gw-icon-btn" onClick={onBack} aria-label="Back">
        <svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true"><path d="M15 5l-7 7 7 7" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" /></svg>
      </button>
      <div className="gw-brand">
        <img className="gw-mark" src={`${ART}/ghostie-compact-36.webp`} srcSet={`${ART}/ghostie-compact-36.webp 1x, ${ART}/ghostie-compact-72.webp 2x, ${ART}/ghostie-compact-108.webp 3x`} width="36" height="36" alt="" />
        <span className="gw-brand-text"><span className="gw-brand-name">Ghostie</span><span className="gw-brand-sub">Writing</span></span>
      </div>
      {menu ?? <span className="gw-icon-spacer" />}
    </header>
    <main className="gw-main">{children}</main>
  </div>
}

function Menu({ open, onToggle, onPick, w, hasActiveProgramme }: {
  open: boolean
  onToggle: () => void
  onPick: (v: View) => void
  w: Extract<ReturnType<typeof useWriting>, { phase: 'ready' }>
  hasActiveProgramme: boolean
}) {
  return <div className="gw-menu-wrap">
    <button type="button" className="gw-icon-btn" aria-label="More" aria-expanded={open} aria-controls="gw-menu" onClick={onToggle}>
      <svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true"><circle cx="5" cy="12" r="1.8" fill="currentColor" /><circle cx="12" cy="12" r="1.8" fill="currentColor" /><circle cx="19" cy="12" r="1.8" fill="currentColor" /></svg>
    </button>
    {open && <div className="gw-menu" id="gw-menu">
      <button type="button" onClick={() => onPick({ name: 'card' })}>Current exercise</button>
      <button type="button" onClick={() => onPick({ name: 'home' })}>Writing home</button>
      <button type="button" onClick={() => onPick({ name: 'new' })}>Start or continue challenge</button>
      {hasActiveProgramme && <button type="button" onClick={() => onPick({ name: 'pivot' })}>Change remaining days</button>}
      <button type="button" onClick={() => onPick({ name: 'craft' })}>Craft drills &amp; Copywork</button>
      <button type="button" onClick={() => onPick({ name: 'books' })}>Books</button>
      <button type="button" onClick={() => onPick({ name: 'history' })}>Writing history</button>
      <button type="button" onClick={() => onPick({ name: 'captures' })}>Songs &amp; captures</button>
      <button type="button" onClick={() => onPick({ name: 'review' })}>Review</button>
      <button type="button" onClick={() => onPick({ name: 'preferences' })}>What Ghostie remembers</button>
      <label className="gw-check">
        <input type="checkbox" checked={w.offlineCopy} disabled={!w.durable} onChange={e => void w.setOfflineCopy(e.target.checked)} />
        <span>Keep exercises on this phone for offline use</span>
      </label>
    </div>}
  </div>
}

export function SyncBanner({ snap, durable, onRetry }: { snap: Snapshot; durable: boolean; onRetry: () => void }) {
  if (!durable) return <p className="gw-banner gw-banner--error" role="alert">This browser is not letting the page save on this phone. Nothing can be saved until storage is allowed.</p>
  if (snap.status.paused) return <div className="gw-banner gw-banner--warn" role="status"><span>{snap.status.paused.message}</span>
    {snap.status.paused.reason !== 'owner' && <button type="button" className="gw-link-btn" onClick={onRetry}>Try again</button>}</div>
  if (!snap.status.online) return <p className="gw-banner" role="status">Offline. Work is saved on this phone and sent later.</p>
  return null
}

// ------------------------------------------------------------------ prompt (U6 left)

function PromptCard({ run, step, snap, sync, onSaved }: {
  run: RunLike; step: RunStep; snap: Snapshot; sync: WritingSync; onSaved: (key: string) => void
}) {
  const compact = useCompact()
  const briefing = readBriefing(snap.preferences)
  const defaultMode: WorkMode = isListeningStep(step) ? 'listening' : (briefing.medium ?? 'paper')
  const dKey = draftKey(run.id, step.stepId, step.revision)
  const [mode, setMode] = useState<WorkMode>(defaultMode)
  const [showOtherModes, setShowOtherModes] = useState(() => defaultMode === 'typed' || defaultMode === 'listening' || isListeningStep(step))
  const [noteRef, setNoteRef] = useState('')
  const [typedText, setTypedText] = useState('')
  const [angles, setAngles] = useState<Partial<Record<AngleFieldId, string>>>({})
  const [favouriteAngle, setFavouriteAngle] = useState<AngleFieldId | null>(null)
  const [studioSentNotice, setStudioSentNotice] = useState<string | null>(null)
  const [save, setSave] = useState<LocalSave | null>(null)
  const [copied, setCopied] = useState<'ok' | 'failed' | null>(null)
  const loaded = useRef(false)
  const { day, total } = dayOf(run, step)
  const title = titleOf(step, run)
  const prompt = step.promptText ?? findPrompt(catalogue, step.promptRef)?.promptText ?? ''
  const exercise = copyText(title, prompt, step.minutes)
  const fiveAngles = isFiveAnglesStep(step)
  const hideCritique = isCritiqueHidden(
    run,
    step,
    snap.locals.map(l => ({ runId: l.runId, stepId: l.stepId, state: l.state })),
    briefing.reviewTiming,
  )

  // Fetch the receipt's quill now, so it is in hand if the connection drops before Done.
  useEffect(() => {
    const img = new Image()
    img.srcset = `${ART}/paper-quill-94.webp 1x, ${ART}/paper-quill-188.webp 2x, ${ART}/paper-quill-282.webp 3x`
    img.src = `${ART}/paper-quill-94.webp`
  }, [])

  // Restore the working choice and any partial text/angles for this exact run, day and revision.
  useEffect(() => {
    let live = true
    void sync.draft(dKey).then(d => {
      if (live && d) {
        setMode(d.mode)
        if (d.mode === 'typed' || d.mode === 'listening') setShowOtherModes(true)
        setNoteRef(d.place)
        if (d.text !== undefined) setTypedText(d.text)
        if (d.angles) setAngles(d.angles)
        if (d.favouriteAngle !== undefined) setFavouriteAngle(d.favouriteAngle)
      }
      loaded.current = true
    })
    return () => { live = false }
  }, [sync, dKey])

  useEffect(() => {
    if (!loaded.current) return
    const t = setTimeout(() => {
      void sync.saveDraft(dKey, mode, noteRef, { text: typedText, angles, favouriteAngle }).catch(() => {})
    }, 300)
    return () => clearTimeout(t)
  }, [sync, dKey, mode, noteRef, typedText, angles, favouriteAngle])

  useEffect(() => {
    const onHide = () => {
      if (document.visibilityState === 'hidden' && loaded.current) {
        void sync.saveDraft(dKey, mode, noteRef, { text: typedText, angles, favouriteAngle }).catch(() => {})
      }
    }
    document.addEventListener('visibilitychange', onHide)
    return () => document.removeEventListener('visibilitychange', onHide)
  }, [sync, dKey, mode, noteRef, typedText, angles, favouriteAngle])

  const copy = async () => {
    try { await navigator.clipboard.writeText(exercise); setCopied('ok') } catch { setCopied('failed') }
  }

  const sendFavouriteAngleToStudio = async () => {
    if (!favouriteAngle) return
    const line = (angles[favouriteAngle] ?? '').trim()
    if (!line) return
    const cap = await sync.capture('line', line, run.id, step.stepId)
    await sync.sendToStudio(cap.id, `Five Angles (${favouriteAngle}) candidate central line`)
    setStudioSentNotice('Starred angle queued for Studio audition.')
  }

  const done = async () => {
    setSave('saving')
    try {
      let responseId: string | null = null
      if (mode === 'typed') {
        if (fiveAngles) {
          for (const f of FIVE_ANGLES_FIELDS) {
            const val = (angles[f.id] ?? '').trim()
            if (val) {
              const r = await sync.saveFieldResponse(run, step, f.id, 'typed', val, favouriteAngle === f.id)
              if (favouriteAngle === f.id || !responseId) responseId = r.id
            }
          }
        } else if (typedText.trim()) {
          const r = await sync.saveFieldResponse(run, step, 'body', 'typed', typedText.trim(), false)
          responseId = r.id
        }
      }
      const local = await sync.complete(run, step, mode, mode === 'obsidian' ? noteRef : null, null, responseId)
      onSaved(local.key)
    } catch {
      setSave('failed')
    }
  }
  const href = obsidianHref(noteRef)

  return <article className="gw-card" aria-labelledby="gw-prompt-title">
    {!compact && <img className="gw-scene" alt="" src={`${ART}/phone-nocturne-780.webp`} srcSet={`${ART}/phone-nocturne-780.webp 780w, ${ART}/phone-nocturne-1170.webp 1170w`} sizes="100vw" width="780" height="390" />}
    <div className="gw-body">
      <p className="gw-eyebrow"><span>Day {day} of {total}</span><span className="gw-eyebrow-sep" aria-hidden="true">/</span><span>{step.minutes} min</span></p>
      <h1 className="gw-title" id="gw-prompt-title">{title}</h1>
      <p className="gw-prompt">{prompt}</p>
      {copied && <p className="gw-live" role="status">{copied === 'ok' ? 'Prompt copied.' : 'Copy did not work here. Select the prompt and copy it.'}</p>}
      <div className="gw-row-actions gw-prompt-tools">
        <button type="button" className="gw-text-btn" onClick={() => void copy()}>
          <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true"><rect x="8" y="8" width="12" height="12" rx="2" fill="none" stroke="currentColor" strokeWidth="1.8" /><path d="M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2" fill="none" stroke="currentColor" strokeWidth="1.8" /></svg>
          Copy prompt
        </button>
        {!showOtherModes && (
          <button type="button" className="gw-link-btn gw-small" onClick={() => setShowOtherModes(true)}>
            Write here or listening
          </button>
        )}
      </div>
      <hr className="gw-rule" />
      <div className="gw-modes" role="radiogroup" aria-label="Where you are writing">
        {(['paper', 'obsidian', ...(showOtherModes ? (['typed', 'listening'] as const) : [])] as const).map(m => (
          <button key={m} type="button" role="radio" aria-checked={mode === m} className={`gw-mode${mode === m ? ' is-on' : ''}`} onClick={() => setMode(m)}>
            {mode === m && <svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true"><path d="M5 12.5l4.5 4.5L19 7.5" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" /></svg>}
            {MODE_LABEL[m]}
          </button>
        ))}
      </div>

      {mode === 'obsidian' && <div className="gw-field">
        <label htmlFor="gw-note">Note to open <span className="gw-optional">optional</span></label>
        <input id="gw-note" type="text" inputMode="url" autoComplete="off" spellCheck={false} value={noteRef} onChange={e => setNoteRef(e.target.value)} placeholder="Folder/Note.md or obsidian:// link" maxLength={400} />
        {href ? <a className="gw-text-btn" href={href}>Open in Obsidian</a> : noteRef.trim() && <p className="gw-hint">Only a note path or an obsidian:// link opens.</p>}
      </div>}

      {mode === 'typed' && (fiveAngles ? (
        <div className="gw-angles" aria-label="Five Angles fields">
          {FIVE_ANGLES_FIELDS.map(f => (
            <div key={f.id} className="gw-field">
              <div className="gw-angle-head">
                <label htmlFor={`gw-angle-${f.id}`}>{f.label}</label>
                <button
                  type="button"
                  className="gw-link-btn gw-small"
                  aria-pressed={favouriteAngle === f.id}
                  onClick={() => setFavouriteAngle(cur => cur === f.id ? null : f.id)}
                >
                  {favouriteAngle === f.id ? '★ Strongest' : '☆ Star'}
                </button>
              </div>
              <input
                id={`gw-angle-${f.id}`}
                type="text"
                maxLength={600}
                value={angles[f.id] ?? ''}
                placeholder={f.placeholder}
                onChange={e => setAngles(prev => ({ ...prev, [f.id]: e.target.value }))}
              />
            </div>
          ))}
          {favouriteAngle && (angles[favouriteAngle] ?? '').trim() && (
            <button type="button" className="gw-secondary" onClick={() => void sendFavouriteAngleToStudio()}>
              Send starred angle to Studio
            </button>
          )}
          {studioSentNotice && <p className="gw-hint gw-gold" role="status">{studioSentNotice}</p>}
        </div>
      ) : (
        <div className="gw-field">
          <label htmlFor="gw-typed">Draft response <span className="gw-optional">saved locally{hideCritique ? ' · no critique during generation' : ''}</span></label>
          <textarea id="gw-typed" rows={4} maxLength={12000} value={typedText} onChange={e => setTypedText(e.target.value)} placeholder="Write freely without editing…" />
        </div>
      ))}

      {mode === 'listening' && (
        <p className="gw-hint">Listening / silent day: complete without submitting any written text.</p>
      )}

      {save === 'failed'
        ? <SaveFailed exercise={exercise} mode={mode} place={mode === 'obsidian' ? noteRef : ''} draftText={mode === 'typed' ? (fiveAngles ? JSON.stringify(angles) : typedText) : ''} onRetry={() => void done()} />
        : <button type="button" className="gw-primary" onClick={() => void done()} disabled={save === 'saving'}>{save === 'saving' ? 'Saving…' : completionLabel(mode)}</button>}
      <p className="gw-privacy">
        <svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true"><rect x="5" y="11" width="14" height="9" rx="2" fill="none" stroke="currentColor" strokeWidth="1.8" /><path d="M8 11V8a4 4 0 0 1 8 0v3" fill="none" stroke="currentColor" strokeWidth="1.8" /></svg>
        {hideCritique && step.reviewGate ? `${step.reviewGate.replace(/\.$/, '')} · Your words stay with you.` : 'Your words stay with you.'}
      </p>
    </div>
  </article>
}

/** A failed save never shows success: the input stays, with Copy and a download. */
function SaveFailed({ exercise, mode, place, draftText, onRetry }: { exercise: string; mode: WorkMode; place: string; draftText?: string; onRetry: () => void }) {
  const view = receiptView('failed', 'pending')
  const text = `${exercise}\n\nWritten on: ${MODE_LABEL[mode]}${place.trim() ? `\nWorking place: ${place.trim()}` : ''}${draftText?.trim() ? `\nDraft:\n${draftText.trim()}` : ''}\nNot saved: ${new Date().toISOString()}\n`
  const download = () => {
    const url = URL.createObjectURL(new Blob([text], { type: 'text/plain' }))
    const a = document.createElement('a'); a.href = url; a.download = 'ghostie-writing-unsaved.txt'; a.click()
    setTimeout(() => URL.revokeObjectURL(url), 1000)
  }
  return <div className="gw-failed" role="alert">
    <p className="gw-failed-title">{view.localLine}</p>
    <p>{view.remoteLine}</p>
    <div className="gw-row-actions">
      <button type="button" className="gw-secondary" onClick={() => void navigator.clipboard?.writeText(text).catch(() => {})}>Copy</button>
      <button type="button" className="gw-secondary" onClick={download}>Download</button>
      <button type="button" className="gw-secondary" onClick={onRetry}>Try again</button>
    </div>
  </div>
}

// ------------------------------------------------------------------ receipt (U6 right)

const CONFLICT_TEXT: Record<string, string> = {
  prompt_replaced: 'The exercise changed after this phone saved it.',
  stale_generation: 'The exercise was reopened after this phone saved it.',
  completion_undone: 'This completion was undone elsewhere.',
  run_archived: 'This programme was closed elsewhere.',
  stale_revision: 'It changed elsewhere after this phone saved it.',
}

const CREDIT_REASON_TEXT: Record<string, string> = {
  duration_unknown: 'Not timed · 0 min added to habit',
  covered_by_workout: 'Already covered by Garmin watch workout',
  possible_watch_overlap: 'Potential Garmin watch overlap · awaiting your confirmation',
  outside_backfill_window: 'Saved in history · outside habit backfill window',
  habit_archived: 'Saved in history · mapped writing habit is archived',
  'habit_unmapped:writing': 'Saved in history · map a Writing habit in Connect → Practise Hub to credit minutes',
}

function formatCreditReason(reasons: string[]): string | null {
  for (const r of reasons) {
    if (CREDIT_REASON_TEXT[r]) return CREDIT_REASON_TEXT[r]
    if (r.startsWith('habit_unmapped')) return CREDIT_REASON_TEXT['habit_unmapped:writing']
  }
  return null
}

function Receipt({ local, run, snap, sync, onFinish, onUndone, onNext }: {
  local: LocalCompletion; run: RunLike | null; snap: Snapshot; sync: WritingSync; onFinish: () => void; onUndone: () => void; onNext: () => void
}) {
  const remote = remoteOf(snap, local.key)
  const view = receiptView('saved', remote)
  const [time, setTime] = useState(local.minutes === null ? '' : String(local.minutes))
  const [timeError, setTimeError] = useState<string | null>(null)
  const [editingTime, setEditingTime] = useState(false)
  const [place, setPlace] = useState(local.place ?? '')
  const [busy, setBusy] = useState(false)
  const title = savedExerciseTitle(catalogue, local, run?.purpose ?? 'Exercise')
  const next = run ? nextStepFor(run, snap.locals) : null
  const nextDay = next && run ? dayOf(run, next).day : null
  const items = snap.outbox.filter(i => i.localKey === local.key)
  const conflict = items.find(i => i.state === 'conflict')
  const repair = items.find(i => i.state === 'repair')
  const sentOnce = items.every(i => i.envelope.kind !== 'step.complete' || i.attempts > 0) && remote !== 'rejected'

  // Server credit breakdown when acknowledged (M10: recorded vs credited + reasons + overlap review).
  const histEntry = snap.history?.entries.find(e => e.sessionId && e.sessionId === local.sessionId)
  const credit = local.credit
  const recordedMins = credit?.recordedSeconds != null ? Math.round(credit.recordedSeconds / 60)
    : histEntry?.recordedSeconds != null ? Math.round(histEntry.recordedSeconds / 60) : null
  const creditedMins = histEntry ? histEntry.creditedMinutes : (credit?.allocations?.reduce((sum, a) => sum + a.creditedMinutes, 0) ?? credit?.creditedMinutes ?? null)
  const creditReasons = histEntry?.reasons ?? credit?.reasons ?? []
  const reasonLine = formatCreditReason(creditReasons)

  const saveTime = async () => {
    const p = parseMinutes(time)
    if (!p.ok) { setTimeError(p.message); return }
    if (repair) { await sync.repairMinutes(local.key, p.minutes); setEditingTime(false); return }
    if (p.minutes === local.minutes) { setEditingTime(false); return }
    if (p.minutes === null && sentOnce) { setTimeError('Once sent, the time can be changed but not cleared.'); return }
    try { await sync.setMinutes(local.key, p.minutes); setTimeError(null); setEditingTime(false) } catch (e) { setTimeError((e as Error).message) }
  }
  const savePlace = async () => { if ((local.place ?? '') !== place.trim()) await sync.setPlace(local.key, place).catch(() => {}) }
  const undo = async () => { setBusy(true); try { await sync.undo(local.key); onUndone() } finally { setBusy(false) } }

  return <article className="gw-card gw-receipt" aria-labelledby="gw-receipt-title">
    {view.success && <div className="gw-quill" aria-hidden="true">
      <img src={`${ART}/paper-quill-94.webp`} srcSet={`${ART}/paper-quill-94.webp 1x, ${ART}/paper-quill-188.webp 2x, ${ART}/paper-quill-282.webp 3x`} width="94" height="94" alt=""
        onError={e => { e.currentTarget.style.visibility = 'hidden' }} />
      <svg className="gw-quill-check" viewBox="0 0 24 24" width="24" height="24"><circle cx="12" cy="12" r="12" fill="#C597F7" /><path d="M6.5 12.5l3.5 3.5 7.5-8" fill="none" stroke="#14091C" strokeWidth="2.4" strokeLinecap="round" strokeLinejoin="round" /></svg>
    </div>}
    <div className="gw-body">
      <p className="gw-eyebrow"><span>Day {local.day} of {local.total}</span></p>
      <h1 className="gw-title" id="gw-receipt-title">{title} saved</h1>
      <div className={`gw-status gw-status--${view.tone}`} role="status">
        <svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true"><path d="M7 18h10a4 4 0 0 0 .6-7.95A6 6 0 0 0 6.2 9.1 4.5 4.5 0 0 0 7 18z" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinejoin="round" /></svg>
        <span><span className="gw-status-local">{view.localLine}</span>{view.remoteLine && <span className="gw-status-remote">{view.remoteLine}</span>}</span>
      </div>

      {conflict && <ConflictPanel item={conflict} local={local} run={run} onKeepService={() => void sync.discard(local.key).then(onUndone)}
        onRetry={run ? () => void sync.retryAgainstCurrent(local.key, run) : null} />}
      {repair && <div className="gw-panel" role="alert">
        <p className="gw-panel-title">Needs a fix before it can sync</p>
        <ul>{(repair.errors ?? []).map(e => <li key={e.field}>{e.message}</li>)}</ul>
        <p className="gw-hint">Correct the time below and save it.</p>
      </div>}

      <dl className="gw-rows">
        <div className="gw-row"><dt>Written on</dt><dd>{MODE_LABEL[local.mode]}</dd></div>
        <div className="gw-row">
          <dt><label htmlFor="gw-place">Working place</label></dt>
          <dd><input id="gw-place" className="gw-inline-input" type="text" value={place} maxLength={400} placeholder={local.mode === 'paper' ? 'Notebook, page' : 'Note'}
            onChange={e => setPlace(e.target.value)} onBlur={() => void savePlace()} />
            {local.mode === 'obsidian' && obsidianHref(place) && <a className="gw-text-btn gw-small" href={obsidianHref(place)!}>Open</a>}</dd>
        </div>
        <div className="gw-row">
          <dt>{editingTime ? <label htmlFor="gw-time">Estimated time</label> : 'Estimated time'}</dt>
          <dd>{editingTime || repair
            ? <span className="gw-time-edit">
              <input id="gw-time" className="gw-inline-input gw-time" type="text" inputMode="numeric" value={time} placeholder="Not timed" aria-describedby="gw-time-hint"
                onChange={e => { setTime(e.target.value); setTimeError(null) }} onKeyDown={e => { if (e.key === 'Enter') void saveTime() }} />
              <span className="gw-unit">min</span>
              <button type="button" className="gw-link-btn" onClick={() => void saveTime()}>Save</button>
            </span>
            : <button type="button" className="gw-edit" onClick={() => setEditingTime(true)} aria-label={`Estimated time ${timeLabel(local.minutes)}. Edit`}>
              {timeLabel(local.minutes)}
              <svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true"><path d="M4 20h4L19 9l-4-4L4 16v4z" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinejoin="round" /></svg>
            </button>}
            <span id="gw-time-hint" className="gw-hint">{timeError ?? (editingTime ? 'Leave blank if you did not time it.' : '')}</span>
          </dd>
        </div>
        {remote === 'synced' && creditedMins !== null && (
          <div className="gw-row">
            <dt>Habit credit</dt>
            <dd>
              <span>{recordedMins !== null ? `${recordedMins} min recorded` : 'Not timed'} · {creditedMins} min credited</span>
              {reasonLine && <span className="gw-hint">{reasonLine}</span>}
            </dd>
          </div>
        )}
      </dl>

      {histEntry?.overlapReview && histEntry.sessionId && (
        <div className="gw-panel gw-panel--warn" role="alert">
          <p className="gw-panel-title">Garmin watch overlap check</p>
          <p>A Garmin Writing workout overlapped this session ({histEntry.overlapReview.workoutRef}). Were they the same writing session or two separate ones?</p>
          <div className="gw-row-actions">
            <button type="button" className="gw-secondary" onClick={() => void sync.reconcileWatchOverlap(histEntry.sessionId!, histEntry.sessionRevision ?? local.sessionRevision ?? 1, histEntry.overlapReview!.workoutRef, 'same')}>
              Same session (count once)
            </button>
            <button type="button" className="gw-secondary" onClick={() => void sync.reconcileWatchOverlap(histEntry.sessionId!, histEntry.sessionRevision ?? local.sessionRevision ?? 1, histEntry.overlapReview!.workoutRef, 'different')}>
              Separate sessions (count both)
            </button>
          </div>
        </div>
      )}

      {next && nextDay && run && <section className="gw-next" aria-label="Up next">
        <p className="gw-eyebrow">Up next</p>
        <button type="button" className="gw-next-btn" onClick={onNext}>Day {nextDay} · {titleOf(next, run)}</button>
        {(next.reviewGate || /restart|ignition/i.test(run.purpose)) && (
          <p className="gw-hint">{next.reviewGate ?? `Feedback after Day ${local.total}.`}</p>
        )}
      </section>}

      <button type="button" className="gw-primary" onClick={onFinish}>Finish here</button>
      <button type="button" className="gw-text-btn gw-center" onClick={() => void undo()} disabled={busy}>Undo completion</button>
    </div>
  </article>
}

function ConflictPanel({ item, local, run, onKeepService, onRetry }: { item: OutboxItem; local: LocalCompletion; run: RunLike | null; onKeepService: () => void; onRetry: (() => void) | null }) {
  const reason = item.conflict?.reason ?? 'conflict'
  const serviceStep = run ? liveSteps(run).find(s => s.stepId === local.stepId) : null
  const compare = conflictCompareLines({
    catalogue,
    local,
    current: item.conflict?.current,
    currentRevision: item.conflict?.currentRevision,
    servicePromptRef: serviceStep?.promptRef ?? null,
  })
  return <div className="gw-panel gw-panel--warn" role="alert">
    <p className="gw-panel-title">Needs review</p>
    <p>{CONFLICT_TEXT[reason] ?? 'It changed elsewhere after this phone saved it.'}</p>
    <dl className="gw-compare">
      <div><dt>On this phone</dt><dd>{compare.localLine}</dd></div>
      <div><dt>On the service</dt><dd>{compare.serviceLine}</dd></div>
    </dl>
    <div className="gw-row-actions">
      {onRetry && reason !== 'completion_undone' && reason !== 'run_archived' && <button type="button" className="gw-secondary" onClick={onRetry}>Log it on the current exercise</button>}
      <button type="button" className="gw-secondary" onClick={onKeepService}>Keep the service version</button>
    </div>
  </div>
}

// ------------------------------------------------------------------ home & M05 ranker (M05, M06, M07)

const TIME_OPTIONS: { value: AvailableTime; label: string }[] = [
  { value: 'under_2m', label: '<2 min' },
  { value: '5m', label: '5 min' },
  { value: '8_12m', label: '8–12 min' },
  { value: 'longer', label: 'Longer' },
  { value: 'silent', label: 'Silent' },
]

const writingViews: readonly [NamedView, string, IconName][] = [
  ['new', 'Start or continue', 'flag'],
  ['pivot', 'Change remaining days', 'cal'],
  ['craft', 'Craft drills & Copywork', 'music'],
  ['books', 'Books', 'book'],
  ['history', 'Writing history', 'clock'],
  ['captures', 'Songs & captures', 'pen'],
  ['review', 'Review with Ghostie', 'chat'],
  ['preferences', 'What Ghostie remembers', 'settings'],
]

export function Home({ snap, sync, onOpen, onNavigate, onFinish, contrast = false }: {
  snap: Snapshot
  sync: WritingSync
  contrast?: boolean
  onOpen: (runId: string) => void
  onNavigate: (v: View) => void
  onFinish: () => void
}) {
  const [availTime, setAvailTime] = useState<AvailableTime>('8_12m')
  const [equipment, setEquipment] = useState<EquipmentChoice>('notebook')
  const [restState, setRestState] = useState(false)
  const [songGoal, setSongGoal] = useState('')
  const [deferredNote, setDeferredNote] = useState<string | null>(null)
  const [altIndex, setAltIndex] = useState(0)

  const runs = snap.runs.filter(r => r.state === 'active').sort((a, b) => (a.runKind === b.runKind ? 0 : a.runKind === 'programme' ? -1 : 1))
  const primary = activeRun(snap.runs)
  const step = primary ? nextStepFor(primary, snap.locals) : null
  const curDraft = primary && step ? snap.drafts.find(d => d.key === draftKey(primary.id, step.stepId, step.revision)) : undefined
  const partialAnglesCount = curDraft?.angles ? Object.values(curDraft.angles).filter(v => (v ?? '').trim().length > 0).length : 0
  const hasConflict = snap.outbox.some(i => i.state === 'conflict')
  const nowMs = useNowMs()
  const dueCopywork = snap.copywork.find(c => c.completedAtMs === null && c.dueAtMs <= nowMs)

  const recommendation = rankNextExercise({
    run: primary,
    locals: snap.locals.map(l => ({ runId: l.runId, stepId: l.stepId, state: l.state })),
    hasConflict,
    partialAnglesCount,
    time: availTime,
    equipment,
    restState,
    songGoal: songGoal.trim() || null,
    prefs: snap.preferences,
    bookCheckpoint: snap.books[0] ?? null,
    dueCopyworkId: dueCopywork?.id ?? null,
    catalogue,
  })

  const openRecommended = () => {
    setDeferredNote(null)
    if (contrast && recommendation.kind === 'conflict_review') {
      const conflict = snap.outbox.find(i => i.state === 'conflict' && snap.locals.some(l => l.key === i.localKey))
      if (conflict) { onNavigate({ name: 'receipt', key: conflict.localKey }); return }
      onNavigate({ name: 'history' })
      return
    }
    if (recommendation.kind === 'quick_capture') { onNavigate({ name: 'captures' }); return }
    if (recommendation.kind === 'short_drill' || recommendation.kind === 'silent_prep' || recommendation.kind === 'due_copywork') {
      onNavigate({ name: 'craft', drillId: recommendation.targetId })
      return
    }
    if (recommendation.kind === 'book_stage') { onNavigate({ name: 'books' }); return }
    if (recommendation.kind === 'start_programme') { onNavigate({ name: 'new' }); return }
    if (primary) onOpen(primary.id)
  }

  const cycleAlternative = () => {
    const order: AvailableTime[] = ['5m', 'under_2m', 'silent', 'longer', '8_12m']
    const nextIdx = (altIndex + 1) % order.length
    setAltIndex(nextIdx)
    setAvailTime(order[nextIdx])
    setDeferredNote(null)
  }

  const summary = snap.history?.summary
  const saved = snap.locals.filter(l => l.state === 'done')
  const completed = summary?.completedSteps ?? saved.length
  const minutes = summary?.reportedMinutes ?? saved.reduce((n, l) => n + (l.minutes ?? 0), 0)
  const untimed = summary?.untimedSessions ?? saved.filter(l => l.minutes == null).length
  const summaryLine = summary?.headline ?? formatHonestSummary(completed, minutes, untimed)

  if (contrast) {
    const openCurrent = () => primary && step ? onOpen(primary.id) : onNavigate({ name: 'new' })
    return <>
      <div className="heading"><h1>Ghostie Writing</h1>
        <button className="outline" type="button" onClick={openCurrent}>{primary && step ? 'Current exercise' : 'Start or continue'}</button>
      </div>
      <div className="meta" title={summaryLine}>{`${completed} ${completed === 1 ? 'exercise' : 'exercises'} · ${minutes} min` + (untimed > 0 ? ' reported · ' + untimed + ' untimed' : '')}</div>
      <div className="cols sep writing-grid">
        <section className="stack" data-zone="goals" aria-label="Writing practice">
          <div className="entry stack">
            <div className="label">Available time &amp; setup</div>
            <div className="pick" role="group" aria-label="Available time">
              {TIME_OPTIONS.map(opt => <button key={opt.value} type="button" aria-pressed={opt.value === availTime}
                onClick={() => { setAvailTime(opt.value); setDeferredNote(null) }}>{opt.label}</button>)}
            </div>
            <label>Equipment<select value={equipment} onChange={e => setEquipment(e.target.value as EquipmentChoice)}>
              <option value="notebook">Phone + notebook</option>
              <option value="phone_only">Phone only (travel)</option>
              <option value="studio">At Studio desk</option>
            </select></label>
            <label className="line"><input type="checkbox" checked={restState} onChange={e => setRestState(e.target.checked)} />Vocal rest today</label>
            <label>Pinned song goal (optional)<input type="text" value={songGoal} onChange={e => setSongGoal(e.target.value)} placeholder="Chorus hook" /></label>
            <div className="label">Recommended next</div>
            <b title={[recommendation.explanation, recommendation.preferenceReason].filter(Boolean).join(' ')}>
              {recommendation.kind === 'challenge_step' && primary && step ? titleOf(step, primary) : recommendation.title}
            </b>
            {deferredNote && <div className="meta" role="status">{deferredNote}</div>}
            <button type="button" onClick={openRecommended} className="primary">Open recommended task</button>
            <div className="wrap">
              <button type="button" className="outline" onClick={cycleAlternative}>Something else</button>
              <button type="button" className="quiet" onClick={() => setDeferredNote('Kept your current assignment saved for later without changing progress.')}>Later</button>
            </div>
          </div>
          <div>
            <div className="heading section"><h2><button className="writing-manage" type="button" onClick={() => onNavigate({ name: 'home' })} title="Manage challenges and offline access">Active challenges</button></h2></div>
            {!runs.length && <div className="meta">No active challenges.</div>}
            {runs.map(r => {
              const next = nextStepFor(r, snap.locals)
              const steps = liveSteps(r)
              const done = steps.length - (next ? steps.filter(s => s.position >= next.position).length : 0)
              return <Fragment key={r.id}>
                <button type="button" className="dest" onClick={() => next ? onOpen(r.id) : onNavigate({ name: 'review' })}>
                  <Ico name="pen" size={19} /><span className="grow">{r.purpose}
                    <small>{`${done} of ${steps.length} days · ${next ? titleOf(next, r) : 'Completed'}` + (r.pendingOp ? ' · Waiting to sync' : '')}</small>
                  </span><Ico name="right" />
                </button>
                <div className="rail" role="progressbar" aria-label="Challenge days" aria-valuenow={done} aria-valuemax={steps.length}>
                  <i style={{ width: `${steps.length ? done / steps.length * 100 : 0}%` }} />
                </div>
              </Fragment>
            })}
          </div>
        </section>
        <section data-zone="plan" aria-label="Views">
          <div className="heading"><h2>Views</h2></div>
          {writingViews.map(([name, label, icon]) => <button key={name} type="button" className="dest" onClick={() => onNavigate({ name })}
            disabled={name === 'pivot' && !runs.some(r => r.runKind === 'programme')}>
            <Ico name={icon} size={19} /><span className="grow">{label}</span><Ico name="right" />
          </button>)}
        </section>
      </div>
    </>
  }
  return <section className="gw-body">
    {runs.length === 0 && (
      <div className="gw-empty-hero">
        <img className="gw-sigil" src={`${ART}/ghostie-sigil-128.webp`} srcSet={`${ART}/ghostie-sigil-128.webp 1x, ${ART}/ghostie-sigil-256.webp 2x, ${ART}/ghostie-sigil-384.webp 3x`} width="128" height="128" alt="" />
        <h1 className="gw-title">Ghostie Writing</h1>
        <p className="gw-hint">{summaryLine}</p>
      </div>
    )}
    {runs.length > 0 && (
      <>
        <h1 className="gw-title">Writing</h1>
        <p className="gw-hint">{summaryLine}</p>
      </>
    )}

    <section className="gw-panel" aria-label="Choose next exercise">
      <p className="gw-eyebrow">Available time &amp; setup</p>
      <div className="gw-chips" role="radiogroup" aria-label="Available time">
        {TIME_OPTIONS.map(opt => (
          <button
            key={opt.value}
            type="button"
            role="radio"
            aria-checked={availTime === opt.value}
            className={`gw-chip${availTime === opt.value ? ' is-on' : ''}`}
            onClick={() => { setAvailTime(opt.value); setDeferredNote(null) }}
          >
            {opt.label}
          </button>
        ))}
      </div>
      <div className="gw-row-actions">
        <label className="gw-check gw-check--compact">
          <input type="checkbox" checked={restState} onChange={e => setRestState(e.target.checked)} />
          <span>Vocal rest today</span>
        </label>
        <select className="gw-select" aria-label="Equipment" value={equipment} onChange={e => setEquipment(e.target.value as EquipmentChoice)}>
          <option value="notebook">Phone + notebook</option>
          <option value="phone_only">Phone only (travel)</option>
          <option value="studio">At Studio desk</option>
        </select>
      </div>
      <input
        className="gw-inline-input gw-full-input"
        type="text"
        value={songGoal}
        onChange={e => setSongGoal(e.target.value)}
        placeholder="Optional pinned song goal (e.g. Chorus hook)…"
        aria-label="Pinned song goal"
      />

      <div className="gw-rec-box">
        <p className="gw-eyebrow">Recommended next{recommendation.minutes ? ` · ${recommendation.minutes} min` : ''}</p>
        <p className="gw-rec-title">{recommendation.title}</p>
        <p className="gw-hint">{recommendation.explanation}</p>
        {recommendation.preferenceReason && <p className="gw-hint gw-lilac">{recommendation.preferenceReason}</p>}
        {deferredNote && <p className="gw-hint gw-gold" role="status">{deferredNote}</p>}
        <button type="button" className="gw-primary" onClick={openRecommended}>Open recommended task</button>
        <div className="gw-row-actions">
          <button type="button" className="gw-secondary" onClick={cycleAlternative}>Something else</button>
          <button type="button" className="gw-secondary" onClick={() => setDeferredNote('Kept your current assignment saved for later without changing progress.')}>Later</button>
          <button type="button" className="gw-link-btn" onClick={onFinish}>Finish here</button>
        </div>
      </div>
    </section>

    {runs.length > 0 && (
      <>
        <h2 className="gw-h2">Active challenges</h2>
        <ul className="gw-list">
          {runs.map(r => {
            const nextStep = nextStepFor(r, snap.locals)
            const steps = liveSteps(r)
            const done = steps.length - (nextStep ? steps.filter(s => s.position >= nextStep.position).length : 0)
            return <li key={r.id} className="gw-run-card">
              <button type="button" className="gw-run" onClick={() => onOpen(r.id)} disabled={!nextStep}>
                <span className="gw-run-title">{r.purpose}</span>
                <span className="gw-run-meta">{nextStep ? `Day ${dayOf(r, nextStep).day} of ${steps.length} · ${titleOf(nextStep, r)} · ${nextStep.minutes} min` : `All ${steps.length} days done`}</span>
                {r.pendingOp && <span className="gw-run-meta gw-gold">Waiting to sync</span>}
                <span className="gw-progress" aria-hidden="true"><span style={{ width: `${steps.length ? (done / steps.length) * 100 : 0}%` }} /></span>
              </button>
              <div className="gw-row-actions">
                {r.runKind === 'programme' && nextStep && (
                  <button type="button" className="gw-link-btn gw-small" onClick={() => onNavigate({ name: 'pivot' })}>
                    Change remaining days
                  </button>
                )}
                <button type="button" className="gw-link-btn gw-small" onClick={() => void sync.archiveRun(r, 'owner_archived')}>
                  Archive
                </button>
              </div>
            </li>
          })}
        </ul>
      </>
    )}

    <h2 className="gw-h2">Views</h2>
    <div className="gw-nav-grid">
      <button type="button" className="gw-secondary" onClick={() => onNavigate({ name: 'new' })}>Programmes &amp; one-off</button>
      <button type="button" className="gw-secondary" onClick={() => onNavigate({ name: 'craft' })}>Craft &amp; Copywork</button>
      <button type="button" className="gw-secondary" onClick={() => onNavigate({ name: 'books' })}>Books</button>
      <button type="button" className="gw-secondary" onClick={() => onNavigate({ name: 'history' })}>Writing history</button>
      <button type="button" className="gw-secondary" onClick={() => onNavigate({ name: 'captures' })}>Songs &amp; ideas</button>
      <button type="button" className="gw-secondary" onClick={() => onNavigate({ name: 'review' })}>Review</button>
      <button type="button" className="gw-secondary" onClick={() => onNavigate({ name: 'preferences' })}>What Ghostie remembers</button>
    </div>
  </section>
}

// ------------------------------------------------------------------ start / one-off / continue (M04)

function NewProgramme({ snap, sync, onStarted }: { snap: Snapshot; sync: WritingSync; onStarted: (runId: string) => void }) {
  const briefing = readBriefing(snap.preferences)
  const [tab, setTab] = useState<'catalogue' | 'one_off' | 'continue'>('catalogue')
  const [pick, setPick] = useState<CatalogueProgramme | null>(null)
  const [oneOffMode, setOneOffMode] = useState<'catalogue' | 'custom'>('catalogue')
  const [oneOffPromptRef, setOneOffPromptRef] = useState('hooks.0')
  const [customTitle, setCustomTitle] = useState('Observation sprint')
  const [customPrompt, setCustomPrompt] = useState('Pick one ordinary object you saw today and write freely for ten minutes without crossing out a word.')
  const [customMinutes, setCustomMinutes] = useState(String(briefing.preferredMinutes ?? 10))
  const [customArea, setCustomArea] = useState('observation_ideas')

  // Continue existing challenge state (Creative Ignition acceptance preset by default!).
  const [contTitle, setContTitle] = useState('Creative Ignition')
  const [contDone, setContDone] = useState(2)
  const [contTotal, setContTotal] = useState(7)
  const [contFocus, setContFocus] = useState<'hooks' | 'low-friction' | 'prosody' | 'consumption'>('hooks')
  const [contPriorRange, setContPriorRange] = useState('10–15 min')
  const [contReviewRule, setContReviewRule] = useState('Day 7 review · no critique during generation')

  const [preview, setPreview] = useState<Preview | null>(null)
  const [replace, setReplace] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const primary = snap.runs.find(r => r.state === 'active' && r.runKind === 'programme') ?? null
  const baseRevision = primary?.revision ?? 0
  const serverVersion = sync.catalogueVersion
  const stale = serverVersion !== null && serverVersion !== catalogue.catalogueVersion
  const refreshRequired = snap.outbox.some(i => i.envelope.kind === 'run.start' && i.conflict?.reason === 'catalogue_refresh_required')

  const allCatalogueSteps = useMemo(
    () => catalogue.programmes.flatMap(p => p.steps.map(s => ({ ...s, programmeTitle: p.title }))),
    [],
  )

  const primaryId = primary?.id ?? null
  const activeDraft = (() => {
    if (tab === 'catalogue') {
      if (!pick) return null
      return {
        kind: 'catalogue' as const,
        programmeId: pick.programmeId,
        title: pick.title,
        runKind: pick.runKind,
        completedDays: 0,
        steps: pick.steps.map(s => ({
          promptRef: s.promptRef, title: s.title, promptText: s.promptText, minutes: s.minutes,
          area: s.area, stoppingRule: s.stoppingRule, reviewGate: briefing.reviewTiming === 'end_of_run' ? `Feedback after Day ${pick.days}.` : s.reviewGate, equipment: s.equipment,
        })),
        replace: replace ? primaryId : null,
      }
    }
    if (tab === 'one_off') {
      const catStep = findPrompt(catalogue, oneOffPromptRef) ?? catalogue.programmes[0].steps[0]
      const built = oneOffMode === 'catalogue'
        ? buildOneOffDraft({ kind: 'catalogue', step: catStep })
        : buildOneOffDraft({
          kind: 'custom',
          title: customTitle,
          promptText: customPrompt,
          minutes: Number(customMinutes) || 10,
          area: customArea,
          reviewTiming: briefing.reviewTiming,
        })
      return { kind: 'one_off' as const, ...built, completedDays: 0, replace: null }
    }
    const cont = buildContinuationDraft({
      title: contTitle,
      completedDays: contDone,
      totalDays: contTotal,
      focus: contFocus,
      priorRangeLabel: contPriorRange,
      reviewRule: contReviewRule,
      catalogue,
    })
    return { kind: 'continue' as const, ...cont, replace: replace ? primaryId : null }
  })()

  if (stale || refreshRequired) return <section className="gw-body"><h1 className="gw-title">Update needed</h1>
    <p className="gw-copy">The exercise list on this phone is older than the service’s. Reload the app before starting a programme.</p>
    <button type="button" className="gw-primary" onClick={() => location.reload()}>Reload</button></section>

  const confirm = async () => {
    if (!activeDraft) return
    if (!previewValid(preview, activeDraft, baseRevision, serverVersion)) {
      setError('This preview is out of date because a field changed. Check it again before starting.')
      setPreview(null)
      return
    }
    if (activeDraft.runKind === 'programme' && primary && !replace) {
      setError(`“${primary.purpose}” is running. Choose to replace it, or start a one-off instead.`)
      return
    }
    setPreview({ ...preview!, used: true })
    try {
      const repl = activeDraft.runKind === 'programme' && replace && primary ? { runId: primary.id, revision: primary.revision } : null
      const run = activeDraft.kind === 'continue'
        ? await sync.startContinuationRun(activeDraft, preview!.previewId, catalogue.catalogueVersion, repl)
        : await sync.startRun(activeDraft, preview!.previewId, catalogue.catalogueVersion, repl)
      onStarted(run.id)
    } catch {
      setError('Save failed. Nothing was started.')
      setPreview(null)
    }
  }

  return <section className="gw-body">
    <h1 className="gw-title">Start or continue</h1>
    <div className="gw-chips" role="tablist" aria-label="Creation mode">
      <button type="button" role="tab" aria-selected={tab === 'catalogue'} className={`gw-chip${tab === 'catalogue' ? ' is-on' : ''}`}
        onClick={() => { setTab('catalogue'); setPick(null); setPreview(null); setError(null) }}>7 &amp; 21-day</button>
      <button type="button" role="tab" aria-selected={tab === 'one_off'} className={`gw-chip${tab === 'one_off' ? ' is-on' : ''}`}
        onClick={() => { setTab('one_off'); setPreview(null); setError(null) }}>One-off prompt</button>
      <button type="button" role="tab" aria-selected={tab === 'continue'} className={`gw-chip${tab === 'continue' ? ' is-on' : ''}`}
        onClick={() => { setTab('continue'); setPreview(null); setError(null) }}>Continue existing</button>
    </div>

    {!briefing.suggestLyrics && <p className="gw-hint">Ghostie supplies prompts and constraints only — your lyrics stay yours.</p>}

    {tab === 'catalogue' && !pick && (
      <ul className="gw-list">{catalogue.programmes.map(p => <li key={p.programmeId}>
        <button type="button" className="gw-run" onClick={() => { setPick(p); setPreview(null); setReplace(false); setError(null) }}>
          <span className="gw-run-title">{p.title}</span>
          <span className="gw-run-meta">{p.days} days · {Math.min(...p.steps.map(s => s.minutes))}–{Math.max(...p.steps.map(s => s.minutes))} min</span>
        </button>
      </li>)}</ul>
    )}

    {tab === 'one_off' && (
      <div className="gw-panel">
        <div className="gw-chips" role="radiogroup" aria-label="One-off source">
          <button type="button" role="radio" aria-checked={oneOffMode === 'catalogue'} className={`gw-chip${oneOffMode === 'catalogue' ? ' is-on' : ''}`}
            onClick={() => { setOneOffMode('catalogue'); setPreview(null) }}>From catalogue</button>
          <button type="button" role="radio" aria-checked={oneOffMode === 'custom'} className={`gw-chip${oneOffMode === 'custom' ? ' is-on' : ''}`}
            onClick={() => { setOneOffMode('custom'); setPreview(null) }}>Custom brief</button>
        </div>
        {oneOffMode === 'catalogue' ? (
          <div className="gw-field">
            <label htmlFor="gw-oneoff-pick">Exercise</label>
            <select id="gw-oneoff-pick" className="gw-select gw-full-input" value={oneOffPromptRef} onChange={e => { setOneOffPromptRef(e.target.value); setPreview(null) }}>
              {allCatalogueSteps.slice(0, 28).map((s, idx) => (
                <option key={`${s.promptRef}-${idx}`} value={s.promptRef}>{s.title} · {s.minutes} min ({s.programmeTitle})</option>
              ))}
            </select>
          </div>
        ) : (
          <>
            <div className="gw-field">
              <label htmlFor="gw-custom-title">Prompt title</label>
              <input id="gw-custom-title" type="text" maxLength={100} value={customTitle} onChange={e => { setCustomTitle(e.target.value); setPreview(null) }} />
            </div>
            <div className="gw-field">
              <label htmlFor="gw-custom-prompt">Constraint / instruction</label>
              <textarea id="gw-custom-prompt" rows={3} maxLength={1200} value={customPrompt} onChange={e => { setCustomPrompt(e.target.value); setPreview(null) }} />
            </div>
            <div className="gw-row-actions">
              <div className="gw-field" style={{ flex: 1 }}>
                <label htmlFor="gw-custom-min">Minutes</label>
                <input id="gw-custom-min" type="number" min={1} max={120} value={customMinutes} onChange={e => { setCustomMinutes(e.target.value); setPreview(null) }} />
              </div>
              <div className="gw-field" style={{ flex: 2 }}>
                <label htmlFor="gw-custom-area">Skill area</label>
                <select id="gw-custom-area" className="gw-select gw-full-input" value={customArea} onChange={e => { setCustomArea(e.target.value); setPreview(null) }}>
                  {Object.entries(WRITING_AREA_LABELS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
                </select>
              </div>
            </div>
          </>
        )}
      </div>
    )}

    {tab === 'continue' && (
      <div className="gw-panel">
        <p className="gw-hint">Bring an in-progress programme into Ghostie. Prior days are marked as manual untimed checkpoints — past prompts are never fabricated.</p>
        <div className="gw-field">
          <label htmlFor="gw-cont-title">Challenge title</label>
          <input id="gw-cont-title" type="text" maxLength={100} value={contTitle} onChange={e => { setContTitle(e.target.value); setPreview(null) }} />
        </div>
        <div className="gw-row-actions">
          <div className="gw-field" style={{ flex: 1 }}>
            <label htmlFor="gw-cont-done">Days completed</label>
            <input id="gw-cont-done" type="number" min={1} max={20} value={contDone} onChange={e => { setContDone(Number(e.target.value) || 1); setPreview(null) }} />
          </div>
          <div className="gw-field" style={{ flex: 1 }}>
            <label htmlFor="gw-cont-total">Total days</label>
            <select id="gw-cont-total" className="gw-select gw-full-input" value={contTotal} onChange={e => { setContTotal(Number(e.target.value)); setPreview(null) }}>
              <option value={7}>7 days</option>
              <option value={21}>21 days</option>
            </select>
          </div>
        </div>
        <div className="gw-field">
          <label htmlFor="gw-cont-focus">Focus for remaining {Math.max(1, contTotal - contDone)} days</label>
          <select id="gw-cont-focus" className="gw-select gw-full-input" value={contFocus} onChange={e => { setContFocus(e.target.value as typeof contFocus); setPreview(null) }}>
            <option value="hooks">Lyric writing &amp; central hooks</option>
            <option value="low-friction">Low-friction restart</option>
            <option value="prosody">Prosody &amp; rhythm</option>
            <option value="consumption">Deliberate listening</option>
          </select>
        </div>
        <div className="gw-row-actions">
          <div className="gw-field" style={{ flex: 1 }}>
            <label htmlFor="gw-cont-range">Prior time range</label>
            <input id="gw-cont-range" type="text" maxLength={40} value={contPriorRange} onChange={e => { setContPriorRange(e.target.value); setPreview(null) }} />
          </div>
          <div className="gw-field" style={{ flex: 2 }}>
            <label htmlFor="gw-cont-review">Review rule</label>
            <input id="gw-cont-review" type="text" maxLength={100} value={contReviewRule} onChange={e => { setContReviewRule(e.target.value); setPreview(null) }} />
          </div>
        </div>
      </div>
    )}

    {activeDraft && (
      <section className="gw-panel" aria-label="Preview">
        <p className="gw-eyebrow"><span>Preview · Single-use confirmation</span></p>
        <h2 className="gw-run-title">{activeDraft.title}</h2>
        {activeDraft.kind === 'continue' && (
          <p className="gw-hint">Prior time range: {contPriorRange} · {contReviewRule} · Days 1–{activeDraft.completedDays} retained as untimed manual history.</p>
        )}
        <ol className="gw-steps">
          {activeDraft.steps.map((s, idx) => (
            <li key={`${s.promptRef}-${idx}`}>
              <span className="gw-step-day">{activeDraft.runKind === 'one_off' ? 'One-off' : `Day ${idx + 1}`}</span>
              <span>{s.title}</span>
              <span className="gw-step-min">{s.promptRef.startsWith('manual.') ? 'Done (untimed)' : `${s.minutes} min`}</span>
            </li>
          ))}
        </ol>
        {activeDraft.runKind === 'programme' && primary && (
          <label className="gw-check">
            <input type="checkbox" checked={replace} onChange={e => { setReplace(e.target.checked); setPreview(null) }} />
            <span>Replace active programme “{primary.purpose}” (archives earlier progress safely)</span>
          </label>
        )}
        {error && <p className="gw-error" role="alert">{error}</p>}
        {preview && previewValid(preview, activeDraft, baseRevision, serverVersion)
          ? <button type="button" className="gw-primary" onClick={() => void confirm()}>
              {activeDraft.runKind === 'one_off' ? 'Start one-off exercise' : activeDraft.kind === 'continue' ? 'Activate checkpoint & continue' : 'Start this programme'}
            </button>
          : <button type="button" className="gw-primary" onClick={() => { setPreview(makePreview(activeDraft, baseRevision, catalogue.catalogueVersion, newUuid)); setError(null) }}>
              I’ve checked {activeDraft.runKind === 'one_off' ? 'this prompt' : 'these days'}
            </button>}
        {tab === 'catalogue' && pick && (
          <button type="button" className="gw-text-btn gw-center" onClick={() => { setPick(null); setPreview(null) }}>Back to programme list</button>
        )}
      </section>
    )}
  </section>
}

// ------------------------------------------------------------------ pivot remaining days (M11)

function PivotView({ run, snap, sync, onDone, onCancel }: {
  run: RunLike | null; snap: Snapshot; sync: WritingSync; onDone: (runId: string) => void; onCancel: () => void
}) {
  const [focus, setFocus] = useState<'hooks' | 'prosody' | 'subtext' | 'consumption' | 'low-friction'>('hooks')
  const [reason, setReason] = useState('Make remaining days more lyric-focused')
  const [preview, setPreview] = useState<Preview | null>(null)
  const [error, setError] = useState<string | null>(null)

  if (!run) {
    return <section className="gw-body">
      <h1 className="gw-title">Change remaining days</h1>
      <p className="gw-copy">No active programme is running right now.</p>
      <button type="button" className="gw-secondary" onClick={onCancel}>Back</button>
    </section>
  }

  const localStates = snap.locals.map(l => ({ runId: l.runId, stepId: l.stepId, state: l.state }))
  const built = buildPivotDraft(run, localStates, focus, catalogue)
  const curStep = nextStepFor(run, snap.locals)
  const hasSavedCurrentDraft = curStep ? snap.drafts.some(d => d.key === draftKey(run.id, curStep.stepId, curStep.revision)) : false
  const serverVersion = sync.catalogueVersion
  const draftSignature = {
    runId: run.id,
    focus,
    reason: reason.trim(),
    steps: built.replacementSteps.map(s => [s.stepId, s.revision, s.promptRef, s.minutes]),
  }

  const applyPivot = async () => {
    if (built.replacementSteps.length === 0) {
      setError('All days in this programme are already complete.')
      return
    }
    if (!previewValid(preview, draftSignature, run.revision, serverVersion)) {
      setError('This preview is out of date. Check the updated steps again before applying.')
      setPreview(null)
      return
    }
    setPreview({ ...preview!, used: true })
    try {
      await sync.pivotRun(run, preview!.previewId, built.replacementSteps, reason, catalogue.catalogueVersion)
      onDone(run.id)
    } catch {
      setError('Save failed. Your current plan is unchanged.')
      setPreview(null)
    }
  }

  return <section className="gw-body">
    <p className="gw-eyebrow">Adapt without wiping progress</p>
    <h1 className="gw-title">Change remaining days</h1>
    <p className="gw-copy">
      {built.keptSteps.length > 0
        ? `Days 1–${built.keptSteps.length} stay complete.`
        : 'No days completed yet; all open days will update.'}
      {hasSavedCurrentDraft ? ' Your unfinished draft on the current step stays recoverable.' : ''}
    </p>

    <div className="gw-field">
      <label htmlFor="gw-pivot-focus">New focus for remaining {built.replacementSteps.length} {built.replacementSteps.length === 1 ? 'day' : 'days'}</label>
      <select id="gw-pivot-focus" className="gw-select gw-full-input" value={focus} onChange={e => { setFocus(e.target.value as typeof focus); setPreview(null) }}>
        <option value="hooks">Lyric hooks &amp; central lines</option>
        <option value="prosody">Prosody &amp; rhythmic placement</option>
        <option value="subtext">Subtext, metaphor &amp; concrete imagery</option>
        <option value="consumption">Deliberate listening &amp; study</option>
        <option value="low-friction">Low-friction restart prompts</option>
      </select>
    </div>

    <div className="gw-field">
      <label htmlFor="gw-pivot-reason">Why you’re redirecting</label>
      <input id="gw-pivot-reason" type="text" maxLength={200} value={reason} onChange={e => { setReason(e.target.value); setPreview(null) }} />
    </div>

    <div className="gw-panel">
      <p className="gw-eyebrow">Preview · {built.focusLabel}</p>
      {built.keptSteps.length > 0 && (
        <p className="gw-hint">Kept intact: {built.keptSteps.map(s => `Day ${s.position + 1}`).join(', ')} (completed)</p>
      )}
      <ol className="gw-steps">
        {built.replacementSteps.map(s => (
          <li key={s.stepId}>
            <span className="gw-step-day">Day {s.day} (v{s.revision})</span>
            <span>{s.title}</span>
            <span className="gw-step-min">{s.minutes} min</span>
          </li>
        ))}
      </ol>
      {error && <p className="gw-error" role="alert">{error}</p>}
      {preview && previewValid(preview, draftSignature, run.revision, serverVersion)
        ? <button type="button" className="gw-primary" onClick={() => void applyPivot()}>
            Apply to Days {(built.replacementSteps[0]?.day ?? 1)}–{(built.replacementSteps.at(-1)?.day ?? 1)}
          </button>
        : <button type="button" className="gw-primary" disabled={built.replacementSteps.length === 0}
            onClick={() => { setPreview(makePreview(draftSignature, run.revision, catalogue.catalogueVersion, newUuid)); setError(null) }}>
            I’ve checked these replacement days
          </button>}
      <button type="button" className="gw-text-btn gw-center" onClick={onCancel}>Keep current plan</button>
    </div>
  </section>
}

// ------------------------------------------------------------------ unified Writing history (M02, M10)

function HistoryView({ snap, sync, onRefresh }: { snap: Snapshot; sync: WritingSync; onRefresh: () => Promise<void> }) {
  const [dateFrom, setDateFrom] = useState('')
  const [dateTo, setDateTo] = useState('')
  const [programmeId, setProgrammeId] = useState('')
  const [area, setArea] = useState('')
  const [songId, setSongId] = useState('')
  const [medium, setMedium] = useState('')
  const [editingSessionId, setEditingSessionId] = useState<string | null>(null)
  const [editMins, setEditMins] = useState('')
  const [notice, setNotice] = useState<string | null>(null)

  // Merge pending local completions/drills with acknowledged server history so offline work shows immediately without double-counting!
  const mergedEntries: WritingTimelineEntry[] = useMemo(() => {
    const serverEntries = snap.history?.entries ?? []
    const serverSessionIds = new Set(serverEntries.map(e => e.sessionId).filter(Boolean))
    const serverCompletionIds = new Set(serverEntries.filter(e => e.id.startsWith('completion:')).map(e => e.id.slice(11)))

    const localPending: WritingTimelineEntry[] = snap.locals
      .filter(l => !serverCompletionIds.has(l.completionId) && (!l.sessionId || !serverSessionIds.has(l.sessionId)))
      .map(l => {
        const r = snap.runs.find(x => x.id === l.runId)
        const prompt = findPrompt(catalogue, l.promptRef)
        const med = l.mode === 'typed' ? 'in-app' : l.mode
        return {
          id: `local:${l.key}`,
          kind: 'challenge_step',
          date: l.savedAt.slice(0, 10),
          occurredAt: l.savedAt,
          title: prompt?.title ?? r?.purpose ?? 'Challenge step',
          programmeId: r?.programmeId ?? null,
          runId: l.runId,
          purpose: r?.purpose ?? null,
          purposeGroup: 'Sharpen',
          day: l.day,
          totalDays: l.total,
          area: inferWritingArea(prompt?.area, l.promptRef),
          medium: med,
          sessionId: l.sessionId || null,
          sessionRevision: l.sessionRevision ?? null,
          recordedSeconds: l.minutes === null ? null : l.minutes * 60,
          creditedMinutes: 0,
          untimed: l.minutes === null,
          estimated: true,
          state: l.state === 'done' ? 'active' : 'undone',
          source: 'this_phone_pending',
          songId: null,
          songTitle: null,
          reasons: ['sync_pending'],
          legacyGap: null,
          overlapReview: null,
          candidateState: null,
          decisionNote: null,
        }
      })

    const localDrills: WritingTimelineEntry[] = snap.drills
      .filter(d => !serverSessionIds.has(d.sessionId))
      .map(d => ({
        id: `drill:${d.id}`,
        kind: 'craft_drill',
        date: d.completedAt.slice(0, 10),
        occurredAt: d.completedAt,
        title: d.title,
        programmeId: null,
        runId: null,
        purpose: 'Craft drill',
        purposeGroup: 'Sharpen',
        day: null,
        totalDays: null,
        area: d.area,
        medium: 'in-app',
        sessionId: d.sessionId,
        sessionRevision: null,
        recordedSeconds: d.minutes === null ? null : d.minutes * 60,
        creditedMinutes: 0,
        untimed: d.minutes === null,
        estimated: true,
        state: 'active',
        source: 'this_phone_pending',
        songId: null,
        songTitle: null,
        reasons: ['sync_pending'],
        legacyGap: null,
        overlapReview: null,
        candidateState: null,
        decisionNote: null,
      }))

    return [...localPending, ...localDrills, ...serverEntries]
  }, [snap.history, snap.locals, snap.drills, snap.runs])

  const filtered = useMemo(
    () => filterHistoryEntries(mergedEntries, {
      dateFrom: dateFrom || undefined,
      dateTo: dateTo || undefined,
      programmeId: programmeId || undefined,
      area: area || undefined,
      songId: songId || undefined,
      medium: medium || undefined,
    }),
    [mergedEntries, dateFrom, dateTo, programmeId, area, songId, medium],
  )

  const activeFiltered = filtered.filter(e => e.state === 'active' && e.kind !== 'candidate_trial')
  const headline = formatHonestSummary(
    activeFiltered.filter(e => e.kind === 'challenge_step').length,
    Math.round(activeFiltered.reduce((sum, e) => sum + (e.recordedSeconds ?? 0), 0) / 60),
    activeFiltered.filter(e => e.untimed).length,
  )

  const programmes = [...new Set(mergedEntries.map(e => e.programmeId).filter((x): x is string => !!x))]
  const songs = snap.history?.songs ?? []
  const habitBinding = snap.history?.writingHabit

  const saveCorrection = async (entry: WritingTimelineEntry) => {
    const p = parseMinutes(editMins)
    if (!p.ok || p.minutes === null || !entry.sessionId) return
    const localMatch = snap.locals.find(l => l.sessionId === entry.sessionId)
    if (localMatch) {
      await sync.setMinutes(localMatch.key, p.minutes)
    } else if (entry.sessionRevision != null) {
      await sync.correctSessionMinutes(entry.sessionId, entry.sessionRevision, p.minutes)
    }
    setEditingSessionId(null)
    setNotice(`Updated session estimate to ${p.minutes} min.`)
    await onRefresh()
  }

  return <section className="gw-body">
    <h1 className="gw-title">Writing history</h1>
    <div className="gw-panel">
      <p className="gw-rec-title">{headline}</p>
      {habitBinding?.habitId != null ? (
        <p className="gw-hint">
          Habit credit target: <b>{habitBinding.name ?? `Habit #${habitBinding.habitId}`}</b> (ID #{habitBinding.habitId}{habitBinding.mappedExplicitly ? ' · durable ID mapping' : ' · matched by name'}) · {snap.history?.summary.creditedMinutes ?? 0} min credited
        </p>
      ) : (
        <p className="gw-hint gw-gold">No Writing habit mapped yet — sessions stay safely recorded here until mapped in Connect → Practise Hub.</p>
      )}
    </div>

    <div className="gw-panel" aria-label="History filters">
      <p className="gw-eyebrow">Filter timeline</p>
      <div className="gw-row-actions">
        <input type="date" className="gw-inline-input" aria-label="From date" value={dateFrom} onChange={e => setDateFrom(e.target.value)} />
        <input type="date" className="gw-inline-input" aria-label="To date" value={dateTo} onChange={e => setDateTo(e.target.value)} />
      </div>
      <div className="gw-row-actions">
        <select className="gw-select" aria-label="Filter by medium" value={medium} onChange={e => setMedium(e.target.value)}>
          <option value="">All media</option>
          <option value="paper">Paper</option>
          <option value="obsidian">Obsidian</option>
          <option value="in-app">In-app</option>
          <option value="listening">Listening</option>
        </select>
        <select className="gw-select" aria-label="Filter by skill area" value={area} onChange={e => setArea(e.target.value)}>
          <option value="">All skill areas</option>
          {Object.entries(WRITING_AREA_LABELS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
        </select>
      </div>
      <div className="gw-row-actions">
        <select className="gw-select" aria-label="Filter by programme" value={programmeId} onChange={e => setProgrammeId(e.target.value)}>
          <option value="">All programmes</option>
          {programmes.map(p => <option key={p} value={p}>{p}</option>)}
        </select>
        {songs.length > 0 && (
          <select className="gw-select" aria-label="Filter by song" value={songId} onChange={e => setSongId(e.target.value)}>
            <option value="">All songs</option>
            {songs.map(s => <option key={s.uid} value={s.uid}>{s.title}</option>)}
          </select>
        )}
        {(dateFrom || dateTo || programmeId || area || songId || medium) && (
          <button type="button" className="gw-link-btn gw-small" onClick={() => { setDateFrom(''); setDateTo(''); setProgrammeId(''); setArea(''); setSongId(''); setMedium('') }}>
            Clear filters
          </button>
        )}
      </div>
    </div>

    {notice && <p className="gw-hint gw-lilac" role="status">{notice}</p>}

    {filtered.length === 0 ? (
      <p className="gw-copy">No writing records match these filters.</p>
    ) : (
      <ul className="gw-list">
        {filtered.map(e => {
          const repMin = e.recordedSeconds != null ? Math.round(e.recordedSeconds / 60) : null
          return <li key={e.id} className="gw-capture">
            <p className="gw-capture-kind">
              {e.date} · {e.kind.replace(/_/g, ' ')} · {e.medium} · {WRITING_AREA_LABELS[e.area] ?? e.area}
              {e.state === 'undone' ? ' · UNDONE' : ''}
            </p>
            <p className="gw-capture-text">
              <b>{e.day ? `Day ${e.day}${e.totalDays ? `/${e.totalDays}` : ''} · ` : ''}{e.title}</b>
              {e.purpose ? ` (${e.purpose})` : ''}
            </p>
            <p className="gw-hint">
              {e.kind === 'candidate_trial'
                ? `${CANDIDATE_STATUS_LABEL[e.candidateState ?? ''] ?? e.candidateState}${e.decisionNote ? ` · “${e.decisionNote}”` : ''}`
                : `${e.untimed ? 'Untimed' : `${repMin ?? 0} min reported`} · ${e.creditedMinutes} min credited · source: ${e.source}`}
            </p>
            {e.reasons.length > 0 && formatCreditReason(e.reasons) && (
              <p className="gw-hint gw-gold">{formatCreditReason(e.reasons)}</p>
            )}
            {e.legacyGap && <p className="gw-hint gw-gold">{e.legacyGap}</p>}
            {e.overlapReview && e.sessionId && (
              <div className="gw-row-actions">
                <button type="button" className="gw-secondary" onClick={() => void sync.reconcileWatchOverlap(e.sessionId!, e.sessionRevision ?? 1, e.overlapReview!.workoutRef, 'same').then(onRefresh)}>
                  Confirm same as Garmin
                </button>
                <button type="button" className="gw-secondary" onClick={() => void sync.reconcileWatchOverlap(e.sessionId!, e.sessionRevision ?? 1, e.overlapReview!.workoutRef, 'different').then(onRefresh)}>
                  Count as separate
                </button>
              </div>
            )}
            {e.sessionId && e.state === 'active' && (
              editingSessionId === e.sessionId ? (
                <div className="gw-row-actions">
                  <input
                    className="gw-inline-input gw-time"
                    type="number"
                    min={0}
                    max={1440}
                    value={editMins}
                    onChange={ev => setEditMins(ev.target.value)}
                    aria-label="Revised minutes"
                  />
                  <button type="button" className="gw-secondary" onClick={() => void saveCorrection(e)}>Save min</button>
                  <button type="button" className="gw-link-btn gw-small" onClick={() => setEditingSessionId(null)}>Cancel</button>
                </div>
              ) : (
                <button
                  type="button"
                  className="gw-link-btn gw-small"
                  onClick={() => { setEditingSessionId(e.sessionId); setEditMins(repMin != null ? String(repMin) : '') }}
                >
                  Correct time
                </button>
              )
            )}
          </li>
        })}
      </ul>
    )}
  </section>
}

// ------------------------------------------------------------------ what Ghostie remembers (M03)

function PreferencesView({ snap, sync }: { snap: Snapshot; sync: WritingSync }) {
  const briefing = readBriefing(snap.preferences)
  const influences = explainPreferenceInfluence(snap.preferences)
  const [savedMsg, setSavedMsg] = useState<string | null>(null)

  const setPref = async (key: string, value: string) => {
    await sync.setPreference(key, value, 'preference')
    setSavedMsg('Saved preference.')
  }

  const prefRowFor = (key: string) => snap.preferences.find(p => p.key === key && p.kind === 'preference')

  return <section className="gw-body">
    <p className="gw-eyebrow">Consent &amp; coaching memory</p>
    <h1 className="gw-title">What Ghostie remembers</h1>
    <p className="gw-hint">Progress, private responses and coaching preferences stay separate. Forgetting a preference never deletes completed challenge days.</p>

    <div className="gw-panel">
      <div className="gw-field">
        <label htmlFor="gw-pref-mins">Preferred session length</label>
        <div className="gw-row-actions">
          <select id="gw-pref-mins" className="gw-select" value={briefing.preferredMinutes ?? ''} onChange={e => e.target.value && void setPref(PREF_KEYS.sessionLength, e.target.value)}>
            <option value="">Not set</option>
            <option value="5">5 minutes</option>
            <option value="10">10 minutes</option>
            <option value="12">12 minutes</option>
            <option value="15">15 minutes</option>
            <option value="25">25 minutes</option>
          </select>
          {prefRowFor(PREF_KEYS.sessionLength) && (
            <button type="button" className="gw-link-btn gw-small" onClick={() => void sync.forgetPreference(prefRowFor(PREF_KEYS.sessionLength)!.id)}>Forget</button>
          )}
        </div>
      </div>

      <div className="gw-field">
        <label htmlFor="gw-pref-focus">Current writing focus</label>
        <div className="gw-row-actions">
          <select id="gw-pref-focus" className="gw-select" value={briefing.focus ?? ''} onChange={e => e.target.value && void setPref(PREF_KEYS.focus, e.target.value)}>
            <option value="">Not set</option>
            <option value="restart">Low-friction restart</option>
            <option value="hooks">Hooks &amp; central lines</option>
            <option value="imagery">Sensory imagery &amp; wordcraft</option>
            <option value="prosody">Prosody &amp; stress placement</option>
            <option value="listening">Deliberate listening</option>
          </select>
          {prefRowFor(PREF_KEYS.focus) && (
            <button type="button" className="gw-link-btn gw-small" onClick={() => void sync.forgetPreference(prefRowFor(PREF_KEYS.focus)!.id)}>Forget</button>
          )}
        </div>
      </div>

      <div className="gw-field">
        <label htmlFor="gw-pref-medium">Default writing medium</label>
        <div className="gw-row-actions">
          <select id="gw-pref-medium" className="gw-select" value={briefing.medium ?? ''} onChange={e => e.target.value && void setPref(PREF_KEYS.medium, e.target.value)}>
            <option value="">Paper (default)</option>
            <option value="paper">Paper notebook</option>
            <option value="obsidian">Obsidian</option>
            <option value="typed">Write here in app</option>
            <option value="listening">Listening / silent</option>
          </select>
          {prefRowFor(PREF_KEYS.medium) && (
            <button type="button" className="gw-link-btn gw-small" onClick={() => void sync.forgetPreference(prefRowFor(PREF_KEYS.medium)!.id)}>Forget</button>
          )}
        </div>
      </div>

      <div className="gw-field">
        <label htmlFor="gw-pref-review">Review &amp; feedback timing</label>
        <div className="gw-row-actions">
          <select id="gw-pref-review" className="gw-select" value={briefing.reviewTiming} onChange={e => void setPref(PREF_KEYS.reviewTiming, e.target.value)}>
            <option value="end_of_run">Delayed · only at end of challenge (generate first)</option>
            <option value="weekly">Weekly review</option>
            <option value="after_each_step">After each completed exercise</option>
          </select>
          {prefRowFor(PREF_KEYS.reviewTiming) && (
            <button type="button" className="gw-link-btn gw-small" onClick={() => void sync.forgetPreference(prefRowFor(PREF_KEYS.reviewTiming)!.id)}>Forget</button>
          )}
        </div>
      </div>

      <label className="gw-check">
        <input
          type="checkbox"
          checked={briefing.suggestLyrics}
          onChange={e => void setPref(PREF_KEYS.suggestLyrics, e.target.checked ? 'true' : 'false')}
        />
        <span>Allow Ghostie to suggest lyric lines (off by default — prompts &amp; constraints only)</span>
      </label>
      {savedMsg && <p className="gw-hint gw-lilac" role="status">{savedMsg}</p>}
    </div>

    <div className="gw-panel">
      <p className="gw-eyebrow">How saved preferences shape suggestions</p>
      <ul className="gw-list gw-recent">
        {influences.map((line, i) => <li key={i}>{line}</li>)}
      </ul>
    </div>
  </section>
}

// ------------------------------------------------------------------ short craft drills & delayed Copywork (M18)

function CraftDrillsView({ snap, sync, initialDrillId }: { snap: Snapshot; sync: WritingSync; initialDrillId?: string }) {
  const [selectedId, setSelectedId] = useState<string>(initialDrillId && CRAFT_DRILLS.some(d => d.id === initialDrillId) ? initialDrillId : CRAFT_DRILLS[0].id)
  const [responseText, setResponseText] = useState('')
  const [drillMinutes, setDrillMinutes] = useState('5')
  const [doneMsg, setDoneMsg] = useState<string | null>(null)

  // Delayed Copywork card creation & reconstruction state.
  const [sourceLabel, setSourceLabel] = useState('')
  const [sourceText, setSourceText] = useState('')
  const [hints, setHints] = useState('')
  const [intervalMins, setIntervalMins] = useState('60')
  const [reconstructMap, setReconstructMap] = useState<Record<string, string>>({})
  const [error, setError] = useState<string | null>(null)

  const drill = CRAFT_DRILLS.find(d => d.id === selectedId) ?? CRAFT_DRILLS[0]
  const nowMs = useNowMs()
  const activeChallenge = activeRun(snap.runs)
  const openStep = activeChallenge ? nextStepFor(activeChallenge, snap.locals) : null

  const saveStandardDrill = async () => {
    const p = parseMinutes(drillMinutes)
    if (!p.ok) { setError(p.message); return }
    try {
      await sync.completeCraftDrill(drill, responseText, p.minutes)
      setResponseText('')
      setError(null)
      setDoneMsg(
        openStep && activeChallenge
          ? `Saved ${drill.title}. Day ${dayOf(activeChallenge, openStep).day} of ${activeChallenge.purpose} remains open.`
          : `Saved ${drill.title} to your Writing history.`,
      )
    } catch {
      setError('Save failed. Your drill text is still here.')
    }
  }

  const createCard = async () => {
    if (!sourceText.trim() || !hints.trim()) {
      setError('Enter both the study passage and the hints you will reconstruct from later.')
      return
    }
    try {
      await sync.createCopyworkCard(sourceLabel, sourceText, hints, Number(intervalMins) || 0)
      setSourceLabel('')
      setSourceText('')
      setHints('')
      setError(null)
      setDoneMsg('Saved Copywork card. The source passage stays hidden until you reconstruct it after the interval.')
    } catch {
      setError('Save failed.')
    }
  }

  const submitReconstruction = async (cardId: string) => {
    const attempt = (reconstructMap[cardId] ?? '').trim()
    if (!attempt) { setError('Write your reconstruction from the hints before revealing the source.'); return }
    try {
      await sync.submitCopyworkReconstruction(cardId, attempt, drill, 6)
      setError(null)
      setDoneMsg('Copywork reconstruction saved. Source revealed below for comparison; open challenge steps remain untouched.')
    } catch (e) {
      setError((e as Error).message)
    }
  }

  return <section className="gw-body">
    <p className="gw-eyebrow">Standalone practice · Leaves challenge days open</p>
    <h1 className="gw-title">Craft drills &amp; Copywork</h1>
    <div className="gw-chips" role="tablist" aria-label="Craft drills">
      {CRAFT_DRILLS.map(d => (
        <button
          key={d.id}
          type="button"
          role="tab"
          aria-selected={drill.id === d.id}
          className={`gw-chip${drill.id === d.id ? ' is-on' : ''}`}
          onClick={() => { setSelectedId(d.id); setDrillMinutes(String(d.minutes)); setDoneMsg(null); setError(null) }}
        >
          {d.title.split(' · ')[0]}
        </button>
      ))}
    </div>

    <div className="gw-panel">
      <p className="gw-eyebrow">{WRITING_AREA_LABELS[drill.area]} · {drill.minutes} min</p>
      <h2 className="gw-run-title">{drill.title}</h2>
      <p className="gw-prompt">{drill.instruction}</p>

      {drill.id !== 'delayed-copywork' ? (
        <>
          <div className="gw-field">
            <label htmlFor="gw-drill-text">Your lines / markings <span className="gw-optional">optional if done on paper</span></label>
            <textarea id="gw-drill-text" rows={4} maxLength={4000} value={responseText} onChange={e => setResponseText(e.target.value)} />
          </div>
          <div className="gw-field">
            <label htmlFor="gw-drill-min">Minutes (leave blank if untimed)</label>
            <input id="gw-drill-min" className="gw-inline-input gw-time" type="text" inputMode="numeric" value={drillMinutes} onChange={e => setDrillMinutes(e.target.value)} />
          </div>
          <button type="button" className="gw-primary" onClick={() => void saveStandardDrill()}>Save short drill</button>
        </>
      ) : (
        <>
          <div className="gw-field">
            <label htmlFor="gw-cw-label">Source reference (song / writer)</label>
            <input id="gw-cw-label" type="text" maxLength={120} value={sourceLabel} onChange={e => setSourceLabel(e.target.value)} placeholder="e.g. Verse 1 study card" />
          </div>
          <div className="gw-field">
            <label htmlFor="gw-cw-src">Studied passage (locked &amp; hidden until after reconstruction)</label>
            <textarea id="gw-cw-src" rows={3} maxLength={2000} value={sourceText} onChange={e => setSourceText(e.target.value)} />
          </div>
          <div className="gw-field">
            <label htmlFor="gw-cw-hints">Hints only (rhyme scheme, syllable counts, turn words)</label>
            <textarea id="gw-cw-hints" rows={2} maxLength={1000} value={hints} onChange={e => setHints(e.target.value)} placeholder="e.g. 4 lines, ABAB, concrete harbour noun on line 1, verb turn on line 4" />
          </div>
          <div className="gw-field">
            <label htmlFor="gw-cw-int">Cooling interval before reconstruction</label>
            <select id="gw-cw-int" className="gw-select" value={intervalMins} onChange={e => setIntervalMins(e.target.value)}>
              <option value="15">15 minutes</option>
              <option value="60">1 hour</option>
              <option value="1440">Tomorrow (24 hours)</option>
              <option value="0">Ready immediately (0 min)</option>
            </select>
          </div>
          <button type="button" className="gw-primary" onClick={() => void createCard()}>Save Copywork card</button>
        </>
      )}
      {error && <p className="gw-error" role="alert">{error}</p>}
      {doneMsg && <p className="gw-hint gw-lilac" role="status">{doneMsg}</p>}
    </div>

    {snap.copywork.length > 0 && (
      <div className="gw-panel">
        <p className="gw-eyebrow">Copywork cards</p>
        <ul className="gw-list">
          {snap.copywork.map(card => {
            const safe = copyworkPromptView(card, nowMs)
            return <li key={card.id} className="gw-capture">
              <p className="gw-capture-kind">{safe.sourceLabel} · {safe.status === 'cooling' ? `Cooling (${safe.remainingMinutes} min left)` : safe.status === 'due' ? 'Due for reconstruction' : 'Completed'}</p>
              <p className="gw-capture-text"><b>Hints:</b> {safe.hints}</p>
              {safe.status === 'cooling' && (
                <p className="gw-hint">Source answer is locked until the cooling interval finishes and you submit your reconstruction.</p>
              )}
              {safe.status === 'due' && (
                <div className="gw-field">
                  <label htmlFor={`gw-cw-rec-${card.id}`}>Reconstruct from hints</label>
                  <textarea
                    id={`gw-cw-rec-${card.id}`}
                    rows={3}
                    value={reconstructMap[card.id] ?? ''}
                    onChange={e => setReconstructMap(m => ({ ...m, [card.id]: e.target.value }))}
                  />
                  <button type="button" className="gw-secondary" onClick={() => void submitReconstruction(card.id)}>
                    Submit &amp; compare with source
                  </button>
                </div>
              )}
              {safe.status === 'completed' && (
                <dl className="gw-compare">
                  <div><dt>Your reconstruction</dt><dd>{safe.reconstruction}</dd></div>
                  <div><dt>Original source</dt><dd>{safe.revealedSource}</dd></div>
                </dl>
              )}
            </li>
          })}
        </ul>
      </div>
    )}
  </section>
}

// ------------------------------------------------------------------ exact book exercises (M17)

function BooksView({ snap, sync }: { snap: Snapshot; sync: WritingSync }) {
  const [unitIdx, setUnitIdx] = useState(0)
  const unit = BOOK_CURRICULA[unitIdx] ?? BOOK_CURRICULA[0]
  const [stageId, setStageId] = useState(unit.stages[0].stageId)
  const stage = unit.stages.find(s => s.stageId === stageId) ?? unit.stages[0]
  const savedCheckpoint = snap.books.find(b => b.bookId === unit.bookId && b.unit === unit.unitId && b.stage === stage.stageId)

  return <section className="gw-body">
    <p className="gw-eyebrow">Cross-device curriculum checkpoints</p>
    <h1 className="gw-title">Books</h1>
    <div className="gw-field">
      <label htmlFor="gw-book-unit">Curriculum unit</label>
      <select id="gw-book-unit" className="gw-select gw-full-input" value={unitIdx} onChange={e => {
        const idx = Number(e.target.value)
        setUnitIdx(idx)
        setStageId(BOOK_CURRICULA[idx].stages[0].stageId)
      }}>
        {BOOK_CURRICULA.map((u, i) => <option key={u.unitId} value={i}>{u.bookTitle} — {u.unitTitle}</option>)}
      </select>
    </div>

    <div className="gw-chips" role="tablist" aria-label="Book stages">
      {unit.stages.map(s => (
        <button key={s.stageId} type="button" role="tab" aria-selected={s.stageId === stage.stageId}
          className={`gw-chip${s.stageId === stage.stageId ? ' is-on' : ''}`}
          onClick={() => setStageId(s.stageId)}>
          {s.title.split(' · ')[0]}{s.audioRequired ? ' (Desktop)' : ''}
        </button>
      ))}
    </div>

    <BookStageCard
      key={`${unit.bookId}:${unit.unitId}:${stage.stageId}:${savedCheckpoint?.revision ?? 0}`}
      unit={unit}
      stage={stage}
      savedCheckpoint={savedCheckpoint}
      sync={sync}
    />
  </section>
}

function BookStageCard({ unit, stage, savedCheckpoint, sync }: {
  unit: typeof BOOK_CURRICULA[number]
  stage: typeof BOOK_CURRICULA[number]['stages'][number]
  savedCheckpoint: Snapshot['books'][number] | undefined
  sync: WritingSync
}) {
  const [remaining, setRemaining] = useState<number>(() => savedCheckpoint?.remainingSeconds ?? stage.minutes * 60)
  const [text, setText] = useState<string>(() => savedCheckpoint?.text ?? '')
  const [running, setRunning] = useState(false)
  const [notice, setNotice] = useState<string | null>(null)

  useEffect(() => {
    if (!running || stage.audioRequired) return
    const t = window.setInterval(() => {
      setRemaining(r => (r > 1 ? r - 1 : 0))
    }, 1000)
    return () => clearInterval(t)
  }, [running, stage.audioRequired])

  const saveCheckpoint = async (nextSeconds: number, completeStage = false) => {
    setRunning(false)
    const isLastTextStage = unit.stages.filter(s => !s.audioRequired).at(-1)?.stageId === stage.stageId
    const awardMinutes = completeStage && isLastTextStage
      ? unit.stages.filter(s => !s.audioRequired).reduce((sum, s) => sum + s.minutes, 0) + unit.warmupMinutes
      : 0
    await sync.saveBookCheckpoint({
      bookId: unit.bookId,
      unitId: unit.unitId,
      stageId: stage.stageId,
      fieldId: stage.fieldId,
      remainingSeconds: nextSeconds,
      text,
      awardMinutesOnComplete: awardMinutes,
    })
    setRemaining(nextSeconds)
    setNotice(nextSeconds === 0
      ? `Stage completed (${awardMinutes > 0 ? `unit + ${unit.warmupMinutes}m warm-up awarded once` : 'checkpoint synced'}).`
      : `Checkpoint saved at ${Math.floor(nextSeconds / 60)}m ${nextSeconds % 60}s remaining — resume on phone or desktop.`)
  }

  return <div className="gw-panel">
    <p className="gw-eyebrow">{stage.minutes} min · Field: {stage.fieldId}</p>
    <h2 className="gw-run-title">{stage.title}</h2>
    <p className="gw-prompt">{stage.prompt}</p>

    {stage.audioRequired ? (
      <div className="gw-panel gw-panel--warn" role="status">
        <p className="gw-panel-title">Reserved for Practise Hub on desktop</p>
        <p>This stage requires live audio routing and backing playback. Text stages remain available here on your phone.</p>
      </div>
    ) : (
      <>
        <p className="gw-rec-title">
          Remaining: {Math.floor(remaining / 60)}:{String(remaining % 60).padStart(2, '0')}
          {savedCheckpoint ? ` · Source: ${savedCheckpoint.source}` : ''}
        </p>
        <div className="gw-field">
          <label htmlFor="gw-book-field">Working text ({stage.fieldId})</label>
          <textarea id="gw-book-field" rows={4} value={text} onChange={e => setText(e.target.value)} />
        </div>
        <div className="gw-row-actions">
          <button type="button" className="gw-secondary" onClick={() => setRunning(r => !r)}>
            {running ? 'Pause timer' : 'Start / resume timer'}
          </button>
          <button type="button" className="gw-secondary" onClick={() => void saveCheckpoint(remaining)}>
            Save checkpoint ({remaining}s)
          </button>
        </div>
        <button type="button" className="gw-primary" onClick={() => void saveCheckpoint(0, true)}>
          Complete stage
        </button>
      </>
    )}
    {notice && <p className="gw-hint gw-lilac" role="status">{notice}</p>}
  </div>
}

// ------------------------------------------------------------------ captures & Studio audition (M12, M13, M16)

function Captures({ snap, sync, run }: { snap: Snapshot; sync: WritingSync; run: RunLike | null }) {
  const [kind, setKind] = useState<Capture['kind']>('line')
  const [text, setText] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [sending, setSending] = useState<string | null>(null)
  const [effect, setEffect] = useState('')
  const [targetSongId, setTargetSongId] = useState('')
  const [section, setSection] = useState('')
  const [decidingId, setDecidingId] = useState<string | null>(null)
  const [decisionNote, setDecisionNote] = useState('')
  const step = run ? nextStepFor(run, snap.locals) : null
  const songs = (snap.history?.songs ?? []).filter(s => !s.archived)

  const add = async () => {
    if (!text.trim()) return
    try { await sync.capture(kind, text, run?.id ?? null, step?.stepId ?? null); setText(''); setError(null) } catch { setError('Save failed. Your text is still here.') }
  }
  const send = async (id: string) => {
    if (!effect.trim()) { setError('Say what the line should do in the song.'); return }
    const song = songs.find(s => s.uid === targetSongId)
    try {
      await sync.sendToStudio(id, effect, {
        songId: song?.uid ?? null,
        songRevision: song?.revision ?? null,
        section: section.trim() || null,
      })
      setSending(null); setEffect(''); setTargetSongId(''); setSection(''); setError(null)
    } catch { setError('Save failed. Nothing was sent.') }
  }
  const label: Record<Capture['kind'], string> = { page: 'Page', note: 'Note link', line: 'Line' }

  // Also show any server candidates sent from another device without exposing unshared song lyrics!
  const localCandidateIds = new Set(snap.captures.map(c => c.sent?.candidateId).filter(Boolean))
  const remoteOnlyCandidates = (snap.history?.candidates ?? []).filter(c => !localCandidateIds.has(c.id))

  return <section className="gw-body">
    <h1 className="gw-title">Songs &amp; captures</h1>
    <p className="gw-hint">Kept on this phone. A capture logs no time and completes nothing. Only a starred line you explicitly send travels to Studio.</p>
    <div className="gw-modes" role="radiogroup" aria-label="Capture type">
      {(['line', 'page', 'note'] as const).map(k => <button key={k} type="button" role="radio" aria-checked={kind === k} className={`gw-mode${kind === k ? ' is-on' : ''}`} onClick={() => setKind(k)}>{label[k]}</button>)}
    </div>
    <div className="gw-field">
      <label htmlFor="gw-capture">{kind === 'page' ? 'Notebook and page' : kind === 'note' ? 'Note path or obsidian:// link' : 'Line'}</label>
      {kind === 'line' ? <textarea id="gw-capture" rows={3} maxLength={2000} value={text} onChange={e => setText(e.target.value)} />
        : <input id="gw-capture" type="text" maxLength={400} value={text} onChange={e => setText(e.target.value)} />}
    </div>
    <button type="button" className="gw-primary" onClick={() => void add()} disabled={!text.trim()}>Save capture</button>
    {error && <p className="gw-error" role="alert">{error}</p>}

    <ul className="gw-list gw-captures">{snap.captures.map(c => {
      const pending = c.sent && snap.outbox.some(i => i.operationId === c.sent!.operationId)
      const serverCand = c.sent ? snap.history?.candidates.find(sc => sc.id === c.sent!.candidateId) : undefined
      const state = serverCand?.state ?? c.candidateState ?? (c.sent ? 'received' : '')
      const note = serverCand?.decisionNote ?? c.decisionNote
      const targetTitle = serverCand?.targetSongTitle ?? (c.sent?.targetSongId ? songs.find(s => s.uid === c.sent!.targetSongId)?.title : null)

      return <li key={c.id} className="gw-capture">
        <p className="gw-capture-kind">{label[c.kind]}{targetTitle ? ` · ${targetTitle}` : ''}{c.sent?.section ? ` (${c.sent.section})` : ''}</p>
        {c.kind === 'note' && obsidianHref(c.text) ? <a href={obsidianHref(c.text)!} className="gw-capture-text">{c.text}</a> : <p className="gw-capture-text">{c.text}</p>}
        <div className="gw-row-actions">
          {c.kind === 'line' && !c.sent && <button type="button" className="gw-link-btn" aria-pressed={c.favourite} onClick={() => void sync.setFavourite(c.id, !c.favourite)}>{c.favourite ? '★ Favourite' : '☆ Favourite'}</button>}
          {c.kind === 'line' && c.favourite && !c.sent && sending !== c.id && <button type="button" className="gw-link-btn" onClick={() => { setSending(c.id); setEffect('') }}>Send to Studio</button>}
          {!c.sent && <button type="button" className="gw-link-btn" onClick={() => void sync.removeCapture(c.id).catch(() => {})}>Remove</button>}
        </div>
        {sending === c.id && <div className="gw-field">
          <label htmlFor={`gw-effect-${c.id}`}>What should this line do?</label>
          <input id={`gw-effect-${c.id}`} type="text" maxLength={400} value={effect} onChange={e => setEffect(e.target.value)} placeholder="e.g. Sharper chorus turn" />
          {songs.length > 0 && (
            <select className="gw-select" aria-label="Target destination" value={targetSongId} onChange={e => setTargetSongId(e.target.value)}>
              <option value="">Studio Motif Bank (no song chosen)</option>
              {songs.map(s => <option key={s.uid} value={s.uid}>{s.title}</option>)}
            </select>
          )}
          <input type="text" maxLength={80} value={section} onChange={e => setSection(e.target.value)} placeholder="Optional section (e.g. Chorus, Verse 2)" aria-label="Target section" />
          <div className="gw-row-actions">
            <button type="button" className="gw-secondary" onClick={() => void send(c.id)}>Send</button>
            <button type="button" className="gw-link-btn" onClick={() => setSending(null)}>Cancel</button>
          </div>
        </div>}
        {c.sent && (
          <div className="gw-audition-box">
            <p className={`gw-hint${pending ? ' gw-gold' : ' gw-lilac'}`}>
              {pending ? 'Received on phone · Waiting to sync to Studio' : CANDIDATE_STATUS_LABEL[state] ?? 'Sent to Studio'}
            </p>
            {note && <p className="gw-hint">Studio follow-up: “{note}”</p>}
            {!pending && (state === 'awaiting_audition' || state === 'needs_review' || state === 'received') && (
              decidingId === c.id ? (
                <div className="gw-field">
                  <input
                    type="text"
                    maxLength={300}
                    value={decisionNote}
                    onChange={e => setDecisionNote(e.target.value)}
                    placeholder="Optional audition or listener note…"
                    aria-label="Audition follow-up note"
                  />
                  <div className="gw-row-actions">
                    <button type="button" className="gw-secondary" onClick={() => void sync.decideCandidate(c.id, 'kept', decisionNote).then(() => { setDecidingId(null); setDecisionNote('') })}>Kept</button>
                    <button type="button" className="gw-secondary" onClick={() => void sync.decideCandidate(c.id, 'adapted', decisionNote).then(() => { setDecidingId(null); setDecisionNote('') })}>Adapted</button>
                    <button type="button" className="gw-secondary" onClick={() => void sync.decideCandidate(c.id, 'passed', decisionNote).then(() => { setDecidingId(null); setDecisionNote('') })}>Passed</button>
                    <button type="button" className="gw-link-btn gw-small" onClick={() => setDecidingId(null)}>Cancel</button>
                  </div>
                </div>
              ) : (
                <button type="button" className="gw-link-btn gw-small" onClick={() => { setDecidingId(c.id); setDecisionNote('') }}>
                  Record audition decision
                </button>
              )
            )}
          </div>
        )}
      </li>
    })}</ul>

    {remoteOnlyCandidates.length > 0 && (
      <>
        <h2 className="gw-h2">Studio audition decisions</h2>
        <ul className="gw-list">
          {remoteOnlyCandidates.map(rc => (
            <li key={rc.id} className="gw-capture">
              <p className="gw-capture-kind">{rc.targetSongTitle ?? 'Studio Motif Bank'}{rc.section ? ` (${rc.section})` : ''}</p>
              <p className="gw-capture-text">Intended effect: {rc.intendedEffect}</p>
              <p className="gw-hint gw-lilac">{CANDIDATE_STATUS_LABEL[rc.state] ?? rc.state}</p>
              {rc.decisionNote && <p className="gw-hint">Follow-up: “{rc.decisionNote}”</p>}
            </li>
          ))}
        </ul>
      </>
    )}
  </section>
}

// ------------------------------------------------------------------ review writing with Ghostie (M19)

function ReviewView({ snap, sync, onStartNext }: { snap: Snapshot; sync: WritingSync; onStartNext: () => void }) {
  const [purposePick, setPurposePick] = useState<'Restart' | 'Sharpen' | 'Explore'>('Sharpen')
  const [noteKind, setNoteKind] = useState<'listener' | 'correction'>('listener')
  const [noteText, setNoteText] = useState('')
  const [savedNotice, setSavedNotice] = useState<string | null>(null)

  const fallbackGroups: WritingPurposeReview[] = useMemo(() => {
    const doneLocals = snap.locals.filter(l => l.state === 'done')
    return (['Restart', 'Sharpen', 'Explore'] as const).map(p => ({
      purpose: p,
      completedAttempts: p === 'Restart' ? doneLocals.length : p === 'Sharpen' ? snap.drills.length : 0,
      reportedMinutes: p === 'Restart'
        ? doneLocals.reduce((s, l) => s + (l.minutes ?? 0), 0)
        : p === 'Sharpen' ? snap.drills.reduce((s, d) => s + (d.minutes ?? 0), 0) : 0,
      untimedSessions: p === 'Restart' ? doneLocals.filter(l => l.minutes === null).length : 0,
      candidatesTried: p === 'Sharpen' ? snap.captures.filter(c => !!c.sent).length : 0,
      candidatesKeptOrAdapted: p === 'Sharpen' ? snap.captures.filter(c => c.candidateState === 'kept' || c.candidateState === 'adapted').length : 0,
      listenerNotes: snap.preferences.filter(x => x.key.startsWith(`writing.listener.${p.toLowerCase()}`) && x.value).map(x => `${x.value} [pref:${x.id}]`),
      corrections: snap.preferences.filter(x => x.key.startsWith(`writing.correction.${p.toLowerCase()}`) && x.value).map(x => `${x.value} [pref:${x.id}]`),
      evidenceIds: p === 'Restart' ? doneLocals.map(l => `completion:${l.completionId}`) : snap.drills.map(d => `session:${d.sessionId}`),
      observation: p === 'Restart'
        ? 'Consistency and self-reported sessions only — returning to the page counts even with zero shared lyrics.'
        : p === 'Sharpen'
          ? 'Focused constraints and Studio candidate trials.'
          : 'Deliberate listening and exploration sessions.',
    }))
  }, [snap.locals, snap.drills, snap.captures, snap.preferences])

  const groups = snap.history?.review.byPurpose ?? fallbackGroups
  const basis = snap.history?.review.evidenceBasis
    ?? 'Consistency and self-reported sessions only — no lyrics were shared, so Ghostie never infers lyric quality from minutes.'
  const nextTest = snap.history?.review.nextTest ?? {
    title: '7-Day Low-Friction Restart (10 min/day)',
    programmeId: 'restart-7',
    reason: 'Optional short restart with no critique until Day 7.',
    evidenceIds: [],
  }

  const saveReviewNote = async () => {
    if (!noteText.trim()) return
    const key = `writing.${noteKind}.${purposePick.toLowerCase()}.${Date.now()}`
    await sync.setPreference(key, noteText.trim(), noteKind === 'listener' ? 'observation' : 'statement')
    setNoteText('')
    setSavedNotice(noteKind === 'listener' ? 'Saved listener response.' : 'Saved your correction to this review.')
  }

  return <section className="gw-body">
    <p className="gw-eyebrow">Evidence-backed debrief</p>
    <h1 className="gw-title">Review with Ghostie</h1>
    <p className="gw-hint">{basis}</p>

    {groups.map(g => (
      <div key={g.purpose} className="gw-panel">
        <p className="gw-eyebrow">{g.purpose}</p>
        <p className="gw-rec-title">
          {g.completedAttempts} {g.completedAttempts === 1 ? 'attempt' : 'attempts'} · {g.reportedMinutes} min reported · {g.untimedSessions} untimed
        </p>
        <p className="gw-copy">{g.observation}</p>
        {g.candidatesTried > 0 && (
          <p className="gw-hint gw-lilac">{g.candidatesTried} candidate song {g.candidatesTried === 1 ? 'trial' : 'trials'} · {g.candidatesKeptOrAdapted} kept or adapted</p>
        )}
        {g.listenerNotes.length > 0 && (
          <div>
            <p className="gw-capture-kind">Saved listener responses</p>
            <ul className="gw-list gw-recent">{g.listenerNotes.map((n, i) => <li key={i}>{n}</li>)}</ul>
          </div>
        )}
        {g.corrections.length > 0 && (
          <div>
            <p className="gw-capture-kind">Owner corrections</p>
            <ul className="gw-list gw-recent">{g.corrections.map((n, i) => <li key={i}>{n}</li>)}</ul>
          </div>
        )}
        {g.evidenceIds.length > 0 && (
          <p className="gw-hint">Sources: {g.evidenceIds.slice(0, 4).join(', ')}</p>
        )}
      </div>
    ))}

    <div className="gw-panel">
      <p className="gw-eyebrow">Add listener outcome or correction</p>
      <div className="gw-row-actions">
        <select className="gw-select" aria-label="Purpose bucket" value={purposePick} onChange={e => setPurposePick(e.target.value as typeof purposePick)}>
          <option value="Restart">Restart</option>
          <option value="Sharpen">Sharpen</option>
          <option value="Explore">Explore</option>
        </select>
        <select className="gw-select" aria-label="Note type" value={noteKind} onChange={e => setNoteKind(e.target.value as typeof noteKind)}>
          <option value="listener">Listener remembered words</option>
          <option value="correction">Correct Ghostie’s summary</option>
        </select>
      </div>
      <textarea
        rows={2}
        maxLength={380}
        value={noteText}
        onChange={e => setNoteText(e.target.value)}
        placeholder={noteKind === 'listener' ? 'What line or phrase did the listener remember?' : 'What actually happened in that session?'}
        aria-label="Review note"
      />
      <button type="button" className="gw-secondary" disabled={!noteText.trim()} onClick={() => void saveReviewNote()}>
        Save to review record
      </button>
      {savedNotice && <p className="gw-hint gw-lilac" role="status">{savedNotice}</p>}
    </div>

    <div className="gw-panel">
      <p className="gw-eyebrow">Optional next experiment</p>
      <p className="gw-rec-title">{nextTest.title}</p>
      <p className="gw-hint">{nextTest.reason}</p>
      {nextTest.evidenceIds.length > 0 && <p className="gw-hint">Cited: {nextTest.evidenceIds.join(', ')}</p>}
      <button type="button" className="gw-primary" onClick={onStartNext}>Preview optional next challenge</button>
    </div>
  </section>
}
