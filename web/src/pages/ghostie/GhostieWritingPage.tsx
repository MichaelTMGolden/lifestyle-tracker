// Ghostie Writing on the phone (U6, M04–M08, M12, M13). Two consecutive screens
// for one exercise: the prompt, and the receipt shown only after the completion is
// on this phone's disk. Around them: the Writing home, starting a programme from
// the shipped catalogue, and captures sent to Studio.
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import catalogueJson from '../../ghostie/writing/writing-catalogue.v1.json'
import {
  activeRun, completionLabel, copyText, dayOf, findPrompt, liveSteps, makePreview, MODE_LABEL, obsidianHref, parseMinutes,
  previewValid, receiptView, timeLabel, type Catalogue, type CatalogueProgramme, type LocalSave, type Preview, type RemoteState,
} from '../../ghostie/writing/model.ts'
import { draftKey, nextStepFor, type Capture, type LocalCompletion, type OutboxItem, type WritingSync } from '../../ghostie/writing/sync.ts'
import type { RunStep, RunView, WorkMode } from '../../ghostie/writing/types.ts'
import { newUuid, useWriting, type Snapshot } from '../../ghostie/writing/useWriting.ts'
import './ghostie-writing.css'

const catalogue = catalogueJson as unknown as Catalogue
const ART = '/art/ghostie'
const ART_URLS = [
  'phone-nocturne-780.webp', 'phone-nocturne-1170.webp', 'paper-quill-94.webp', 'paper-quill-188.webp', 'paper-quill-282.webp',
  'ghostie-compact-36.webp', 'ghostie-compact-72.webp', 'ghostie-compact-108.webp', 'ghostie-sigil-128.webp', 'ghostie-sigil-256.webp', 'ghostie-sigil-384.webp',
].map(f => `${ART}/${f}`)

type View = { name: 'card'; runId?: string } | { name: 'receipt'; key: string } | { name: 'home' } | { name: 'new' } | { name: 'captures' }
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

export default function GhostieWritingPage() {
  const w = useWriting()
  const navigate = useNavigate()
  const [params, setParams] = useSearchParams()
  // Entry points (Today, Challenges, chat, the Writing habit) open the current exercise in one tap.
  const [view, setViewState] = useState<View | null>(() => params.get('open') === 'card' ? { name: 'card' } : readView())
  const [menuOpen, setMenuOpen] = useState(false)
  // Consume the one-tap entry flag, so a reload (or the browser discarding a hidden tab) restores the saved screen.
  useEffect(() => {
    if (params.get('open') !== 'card') return
    saveView({ name: 'card' })
    const next = new URLSearchParams(params); next.delete('open')
    setParams(next, { replace: true })
  }, [params, setParams])
  const setView = (v: View) => { saveView(v); setViewState(v); setMenuOpen(false); window.scrollTo(0, 0) }

  // Ask the service worker to keep the artwork for offline opening.
  useEffect(() => {
    if (!('serviceWorker' in navigator)) return
    void navigator.serviceWorker.ready.then(reg => reg.active?.postMessage({ type: 'cache-art', urls: ART_URLS })).catch(() => {})
  }, [])

  const leave = () => { try { sessionStorage.removeItem(VIEW_KEY) } catch { /* private mode */ } ; const from = params.get('from'); navigate(from && from.startsWith('/') && !from.startsWith('//') ? from : '/') }

  if (w.phase === 'loading') return <Shell onBack={leave}><p className="gw-note" role="status">Opening Ghostie Writing…</p></Shell>
  if (w.phase === 'no-owner') return <Shell onBack={leave}><section className="gw-body"><h1 className="gw-title">Ghostie Writing</h1><p className="gw-copy">Open this page once while connected. After that it works on this phone without a connection.</p></section></Shell>

  const { sync, snap } = w
  const run = view?.name === 'card' && view.runId ? snap.runs.find(r => r.id === view.runId) ?? null : activeRun(snap.runs)
  const receiptLocal = view?.name === 'receipt' ? snap.locals.find(l => l.key === view.key) ?? null : null
  const effective: View = view?.name === 'receipt' && !receiptLocal ? { name: 'card' }
    : view ?? (run ? { name: 'card' } : { name: 'home' })

  const menu = <Menu open={menuOpen} onToggle={() => setMenuOpen(o => !o)} onPick={setView} w={w} />
  const banner = <SyncBanner snap={snap} durable={w.durable} onRetry={async () => { await sync.resume(); await w.syncNow() }} />

  if (effective.name === 'receipt' && receiptLocal) {
    const r = snap.runs.find(x => x.id === receiptLocal.runId) ?? null
    return <Shell onBack={leave} menu={menu}>{banner}<Receipt key={receiptLocal.key} local={receiptLocal} run={r} snap={snap} sync={sync}
      onFinish={leave} onUndone={() => setView({ name: 'card', runId: receiptLocal.runId })} onNext={() => setView({ name: 'card', runId: receiptLocal.runId })} /></Shell>
  }
  if (effective.name === 'new') return <Shell onBack={() => setView({ name: 'home' })} menu={menu}>{banner}<NewProgramme snap={snap} sync={sync} onStarted={id => setView({ name: 'card', runId: id })} /></Shell>
  if (effective.name === 'captures') return <Shell onBack={() => setView({ name: 'home' })} menu={menu}>{banner}<Captures snap={snap} sync={sync} run={run} /></Shell>
  if (effective.name === 'card' && run) {
    const step = nextStepFor(run, snap.locals)
    if (step) return <Shell onBack={leave} menu={menu}>{banner}<PromptCard key={`${run.id}:${step.stepId}:${step.revision}`} run={run} step={step} sync={sync}
      onSaved={key => setView({ name: 'receipt', key })} /></Shell>
  }
  return <Shell onBack={leave} menu={menu}>{banner}<Home snap={snap} onOpen={id => setView({ name: 'card', runId: id })} onNew={() => setView({ name: 'new' })} onCaptures={() => setView({ name: 'captures' })} /></Shell>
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

function Menu({ open, onToggle, onPick, w }: { open: boolean; onToggle: () => void; onPick: (v: View) => void; w: Extract<ReturnType<typeof useWriting>, { phase: 'ready' }> }) {
  return <div className="gw-menu-wrap">
    <button type="button" className="gw-icon-btn" aria-label="More" aria-expanded={open} aria-controls="gw-menu" onClick={onToggle}>
      <svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true"><circle cx="5" cy="12" r="1.8" fill="currentColor" /><circle cx="12" cy="12" r="1.8" fill="currentColor" /><circle cx="19" cy="12" r="1.8" fill="currentColor" /></svg>
    </button>
    {open && <div className="gw-menu" id="gw-menu">
      <button type="button" onClick={() => onPick({ name: 'card' })}>Current exercise</button>
      <button type="button" onClick={() => onPick({ name: 'home' })}>Writing home</button>
      <button type="button" onClick={() => onPick({ name: 'new' })}>Start a programme</button>
      <button type="button" onClick={() => onPick({ name: 'captures' })}>Captures</button>
      <label className="gw-check">
        <input type="checkbox" checked={w.offlineCopy} disabled={!w.durable} onChange={e => void w.setOfflineCopy(e.target.checked)} />
        <span>Keep exercises on this phone for offline use</span>
      </label>
    </div>}
  </div>
}

function SyncBanner({ snap, durable, onRetry }: { snap: Snapshot; durable: boolean; onRetry: () => void }) {
  if (!durable) return <p className="gw-banner gw-banner--error" role="alert">This browser is not letting the page save on this phone. Nothing can be saved until storage is allowed.</p>
  if (snap.status.paused) return <div className="gw-banner gw-banner--warn" role="status"><span>{snap.status.paused.message}</span>
    {snap.status.paused.reason !== 'owner' && <button type="button" className="gw-link-btn" onClick={onRetry}>Try again</button>}</div>
  if (!snap.status.online) return <p className="gw-banner" role="status">Offline. Work is saved on this phone and sent later.</p>
  return null
}

// ------------------------------------------------------------------ prompt (U6 left)

function PromptCard({ run, step, sync, onSaved }: { run: RunLike; step: RunStep; sync: WritingSync; onSaved: (key: string) => void }) {
  const compact = useCompact()
  const dKey = draftKey(run.id, step.stepId, step.revision)
  const [mode, setMode] = useState<WorkMode>('paper')
  const [noteRef, setNoteRef] = useState('')
  const [save, setSave] = useState<LocalSave | null>(null)
  const [copied, setCopied] = useState<'ok' | 'failed' | null>(null)
  const loaded = useRef(false)
  const { day, total } = dayOf(run, step)
  const title = titleOf(step, run)
  const prompt = step.promptText ?? findPrompt(catalogue, step.promptRef)?.promptText ?? ''
  const exercise = copyText(title, prompt, step.minutes)

  // Fetch the receipt's quill now, so it is in hand if the connection drops before Done.
  useEffect(() => {
    const img = new Image()
    img.srcset = `${ART}/paper-quill-94.webp 1x, ${ART}/paper-quill-188.webp 2x, ${ART}/paper-quill-282.webp 3x`
    img.src = `${ART}/paper-quill-94.webp`
  }, [])

  // Restore the working choice for this exact run, day and revision.
  useEffect(() => {
    let live = true
    void sync.draft(dKey).then(d => { if (live && d) { setMode(d.mode); setNoteRef(d.place) } loaded.current = true })
    return () => { live = false }
  }, [sync, dKey])
  useEffect(() => {
    if (!loaded.current) return
    const t = setTimeout(() => void sync.saveDraft(dKey, mode, noteRef).catch(() => {}), 300)
    return () => clearTimeout(t)
  }, [sync, dKey, mode, noteRef])
  useEffect(() => {
    const onHide = () => { if (document.visibilityState === 'hidden' && loaded.current) void sync.saveDraft(dKey, mode, noteRef).catch(() => {}) }
    document.addEventListener('visibilitychange', onHide)
    return () => document.removeEventListener('visibilitychange', onHide)
  }, [sync, dKey, mode, noteRef])

  const copy = async () => {
    try { await navigator.clipboard.writeText(exercise); setCopied('ok') } catch { setCopied('failed') }
  }
  const done = async () => {
    setSave('saving')
    try {
      const local = await sync.complete(run, step, mode, mode === 'obsidian' ? noteRef : null, null)
      onSaved(local.key)
    } catch { setSave('failed') }
  }
  const href = obsidianHref(noteRef)

  return <article className="gw-card" aria-labelledby="gw-prompt-title">
    {!compact && <img className="gw-scene" alt="" src={`${ART}/phone-nocturne-780.webp`} srcSet={`${ART}/phone-nocturne-780.webp 780w, ${ART}/phone-nocturne-1170.webp 1170w`} sizes="100vw" width="780" height="390" />}
    <div className="gw-body">
      <p className="gw-eyebrow"><span>Day {day} of {total}</span><span className="gw-eyebrow-sep" aria-hidden="true">/</span><span>{step.minutes} min</span></p>
      <h1 className="gw-title" id="gw-prompt-title">{title}</h1>
      <p className="gw-prompt">{prompt}</p>
      <button type="button" className="gw-text-btn" onClick={() => void copy()}>
        <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true"><rect x="8" y="8" width="12" height="12" rx="2" fill="none" stroke="currentColor" strokeWidth="1.8" /><path d="M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2" fill="none" stroke="currentColor" strokeWidth="1.8" /></svg>
        Copy prompt
      </button>
      <p className="gw-live" role="status">{copied === 'ok' ? 'Prompt copied.' : copied === 'failed' ? 'Copy did not work here. Select the prompt and copy it.' : ''}</p>
      <hr className="gw-rule" />
      <div className="gw-modes" role="radiogroup" aria-label="Where you are writing">
        {(['paper', 'obsidian'] as const).map(m => <button key={m} type="button" role="radio" aria-checked={mode === m} className={`gw-mode${mode === m ? ' is-on' : ''}`} onClick={() => setMode(m)}>
          {mode === m && <svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true"><path d="M5 12.5l4.5 4.5L19 7.5" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" /></svg>}
          {MODE_LABEL[m]}
        </button>)}
      </div>
      {mode === 'obsidian' && <div className="gw-field">
        <label htmlFor="gw-note">Note to open <span className="gw-optional">optional</span></label>
        <input id="gw-note" type="text" inputMode="url" autoComplete="off" spellCheck={false} value={noteRef} onChange={e => setNoteRef(e.target.value)} placeholder="Folder/Note.md or obsidian:// link" maxLength={400} />
        {href ? <a className="gw-text-btn" href={href}>Open in Obsidian</a> : noteRef.trim() && <p className="gw-hint">Only a note path or an obsidian:// link opens.</p>}
      </div>}
      {save === 'failed' ? <SaveFailed exercise={exercise} mode={mode} place={mode === 'obsidian' ? noteRef : ''} onRetry={() => void done()} />
        : <button type="button" className="gw-primary" onClick={() => void done()} disabled={save === 'saving'}>{save === 'saving' ? 'Saving…' : completionLabel(mode)}</button>}
      <p className="gw-privacy">
        <svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true"><rect x="5" y="11" width="14" height="9" rx="2" fill="none" stroke="currentColor" strokeWidth="1.8" /><path d="M8 11V8a4 4 0 0 1 8 0v3" fill="none" stroke="currentColor" strokeWidth="1.8" /></svg>
        Your words stay with you.
      </p>
    </div>
  </article>
}

/** A failed save never shows success: the input stays, with Copy and a download. */
function SaveFailed({ exercise, mode, place, onRetry }: { exercise: string; mode: WorkMode; place: string; onRetry: () => void }) {
  const view = receiptView('failed', 'pending')
  const text = `${exercise}\n\nWritten on: ${MODE_LABEL[mode]}${place.trim() ? `\nWorking place: ${place.trim()}` : ''}\nNot saved: ${new Date().toISOString()}\n`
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

function Receipt({ local, run, snap, sync, onFinish, onUndone, onNext }: { local: LocalCompletion; run: RunLike | null; snap: Snapshot; sync: WritingSync; onFinish: () => void; onUndone: () => void; onNext: () => void }) {
  const remote = remoteOf(snap, local.key)
  const view = receiptView('saved', remote)
  const [time, setTime] = useState(local.minutes === null ? '' : String(local.minutes))
  const [timeError, setTimeError] = useState<string | null>(null)
  const [editingTime, setEditingTime] = useState(false)
  const [place, setPlace] = useState(local.place ?? '')
  const [busy, setBusy] = useState(false)
  const step = run ? liveSteps(run).find(s => s.stepId === local.stepId) : null
  const title = step && run ? titleOf(step, run) : findPrompt(catalogue, local.promptRef)?.title ?? 'Exercise'
  const next = run ? nextStepFor(run, snap.locals) : null
  const nextDay = next && run ? dayOf(run, next).day : null
  const items = snap.outbox.filter(i => i.localKey === local.key)
  const conflict = items.find(i => i.state === 'conflict')
  const repair = items.find(i => i.state === 'repair')
  const sentOnce = items.every(i => i.envelope.kind !== 'step.complete' || i.attempts > 0) && remote !== 'rejected'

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

      {conflict && <ConflictPanel item={conflict} local={local} onKeepService={() => void sync.discard(local.key).then(onUndone)}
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
      </dl>

      {next && nextDay && run && <section className="gw-next" aria-label="Up next">
        <p className="gw-eyebrow">Up next</p>
        <button type="button" className="gw-next-btn" onClick={onNext}>Day {nextDay} · {titleOf(next, run)}</button>
      </section>}

      <button type="button" className="gw-primary" onClick={onFinish}>Finish here</button>
      <button type="button" className="gw-text-btn gw-center" onClick={() => void undo()} disabled={busy}>Undo completion</button>
    </div>
  </article>
}

function ConflictPanel({ item, local, onKeepService, onRetry }: { item: OutboxItem; local: LocalCompletion; onKeepService: () => void; onRetry: (() => void) | null }) {
  const reason = item.conflict?.reason ?? 'conflict'
  return <div className="gw-panel gw-panel--warn" role="alert">
    <p className="gw-panel-title">Needs review</p>
    <p>{CONFLICT_TEXT[reason] ?? 'It changed elsewhere after this phone saved it.'}</p>
    <dl className="gw-compare">
      <div><dt>On this phone</dt><dd>Day {local.day} · {MODE_LABEL[local.mode]} · {timeLabel(local.minutes)}</dd></div>
      <div><dt>On the service</dt><dd>{item.conflict?.currentRevision != null ? `Revision ${item.conflict.currentRevision}` : 'Changed'}</dd></div>
    </dl>
    <div className="gw-row-actions">
      {onRetry && reason !== 'completion_undone' && reason !== 'run_archived' && <button type="button" className="gw-secondary" onClick={onRetry}>Log it on the current exercise</button>}
      <button type="button" className="gw-secondary" onClick={onKeepService}>Keep the service version</button>
    </div>
  </div>
}

// ------------------------------------------------------------------ home (M06, M07)

function Home({ snap, onOpen, onNew, onCaptures }: { snap: Snapshot; onOpen: (runId: string) => void; onNew: () => void; onCaptures: () => void }) {
  const runs = snap.runs.filter(r => r.state === 'active').sort((a, b) => (a.runKind === b.runKind ? 0 : a.runKind === 'programme' ? -1 : 1))
  const recent = [...snap.locals].sort((a, b) => b.savedAt.localeCompare(a.savedAt)).slice(0, 5)
  if (runs.length === 0) return <section className="gw-body gw-empty">
    <img className="gw-sigil" src={`${ART}/ghostie-sigil-128.webp`} srcSet={`${ART}/ghostie-sigil-128.webp 1x, ${ART}/ghostie-sigil-256.webp 2x, ${ART}/ghostie-sigil-384.webp 3x`} width="128" height="128" alt="" />
    <h1 className="gw-title">Ghostie Writing</h1>
    <p className="gw-copy">No programme is running.</p>
    <button type="button" className="gw-primary" onClick={onNew}>Start a programme</button>
    <button type="button" className="gw-text-btn gw-center" onClick={onCaptures}>Captures</button>
    {!snap.status.online && <p className="gw-hint">Offline: exercises appear here once this phone has synced, or when offline use is switched on in the menu.</p>}
  </section>
  return <section className="gw-body">
    <h1 className="gw-title">Writing</h1>
    <ul className="gw-list">
      {runs.map(r => {
        const step = nextStepFor(r, snap.locals)
        const steps = liveSteps(r)
        const done = steps.filter(s => !step || s.position < step.position).length
        return <li key={r.id}>
          <button type="button" className="gw-run" onClick={() => onOpen(r.id)} disabled={!step}>
            <span className="gw-run-title">{r.purpose}</span>
            <span className="gw-run-meta">{step ? `Day ${dayOf(r, step).day} of ${steps.length} · ${titleOf(step, r)} · ${step.minutes} min` : `All ${steps.length} days done`}</span>
            {r.pendingOp && <span className="gw-run-meta gw-gold">Waiting to sync</span>}
            <span className="gw-progress" aria-hidden="true"><span style={{ width: `${steps.length ? (done / steps.length) * 100 : 0}%` }} /></span>
          </button>
        </li>
      })}
    </ul>
    {recent.length > 0 && <>
      <h2 className="gw-h2">Recent</h2>
      <ul className="gw-list gw-recent">{recent.map(l => <li key={l.key}>Day {l.day} · {findPrompt(catalogue, l.promptRef)?.title ?? 'Exercise'} · {MODE_LABEL[l.mode]} · {timeLabel(l.minutes)}{l.state === 'undone' ? ' · undone' : ''}</li>)}</ul>
    </>}
    <div className="gw-row-actions">
      <button type="button" className="gw-secondary" onClick={onNew}>Start a programme</button>
      <button type="button" className="gw-secondary" onClick={onCaptures}>Captures</button>
    </div>
  </section>
}

// ------------------------------------------------------------------ start a programme (M04)

function NewProgramme({ snap, sync, onStarted }: { snap: Snapshot; sync: WritingSync; onStarted: (runId: string) => void }) {
  const [pick, setPick] = useState<CatalogueProgramme | null>(null)
  const [preview, setPreview] = useState<Preview | null>(null)
  const [replace, setReplace] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const primary = snap.runs.find(r => r.state === 'active' && r.runKind === 'programme') ?? null
  const baseRevision = primary?.revision ?? 0
  const serverVersion = sync.catalogueVersion
  const stale = serverVersion !== null && serverVersion !== catalogue.catalogueVersion
  const refreshRequired = snap.outbox.some(i => i.envelope.kind === 'run.start' && i.conflict?.reason === 'catalogue_refresh_required')
  const draft = pick && { programmeId: pick.programmeId, steps: pick.steps.map(s => [s.promptRef, s.minutes, s.stoppingRule]), replace: replace ? primary?.id ?? null : null }

  if (stale || refreshRequired) return <section className="gw-body"><h1 className="gw-title">Update needed</h1>
    <p className="gw-copy">The exercise list on this phone is older than the service’s. Reload the app before starting a programme.</p>
    <button type="button" className="gw-primary" onClick={() => location.reload()}>Reload</button></section>

  const confirm = async () => {
    if (!pick || !draft) return
    if (!previewValid(preview, draft, baseRevision, serverVersion)) { setError('This preview is out of date. Check it again before starting.'); setPreview(null); return }
    if (primary && !replace) { setError(`“${primary.purpose}” is running. Choose to replace it, or keep it.`); return }
    setPreview({ ...preview!, used: true })
    try {
      const run = await sync.startRun(pick, preview!.previewId, catalogue.catalogueVersion, replace && primary ? { runId: primary.id, revision: primary.revision } : null)
      onStarted(run.id)
    } catch { setError('Save failed. Nothing was started.'); setPreview(null) }
  }

  if (!pick) return <section className="gw-body">
    <h1 className="gw-title">Start a programme</h1>
    <ul className="gw-list">{catalogue.programmes.map(p => <li key={p.programmeId}>
      <button type="button" className="gw-run" onClick={() => { setPick(p); setPreview(null); setReplace(false); setError(null) }}>
        <span className="gw-run-title">{p.title}</span>
        <span className="gw-run-meta">{p.days} days · {Math.min(...p.steps.map(s => s.minutes))}–{Math.max(...p.steps.map(s => s.minutes))} min</span>
      </button>
    </li>)}</ul>
  </section>

  return <section className="gw-body">
    <p className="gw-eyebrow"><span>Preview</span></p>
    <h1 className="gw-title">{pick.title}</h1>
    <ol className="gw-steps">{pick.steps.map(s => <li key={s.promptRef}><span className="gw-step-day">Day {s.day}</span><span>{s.title}</span><span className="gw-step-min">{s.minutes} min</span></li>)}</ol>
    {primary && <label className="gw-check"><input type="checkbox" checked={replace} onChange={e => { setReplace(e.target.checked); setPreview(null) }} /><span>Replace “{primary.purpose}”</span></label>}
    {error && <p className="gw-error" role="alert">{error}</p>}
    {preview && draft && previewValid(preview, draft, baseRevision, serverVersion)
      ? <button type="button" className="gw-primary" onClick={() => void confirm()}>Start this programme</button>
      : <button type="button" className="gw-primary" onClick={() => { if (draft) { setPreview(makePreview(draft, baseRevision, catalogue.catalogueVersion, newUuid)); setError(null) } }}>I’ve checked these days</button>}
    <button type="button" className="gw-text-btn gw-center" onClick={() => { setPick(null); setPreview(null) }}>Back to the list</button>
  </section>
}

// ------------------------------------------------------------------ captures (M12, M13)

const CANDIDATE_TEXT: Record<string, string> = { awaiting_audition: 'Awaiting audition in Studio', needs_review: 'Needs review in Studio', removed: 'Removed in Studio' }

function Captures({ snap, sync, run }: { snap: Snapshot; sync: WritingSync; run: RunLike | null }) {
  const [kind, setKind] = useState<Capture['kind']>('line')
  const [text, setText] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [sending, setSending] = useState<string | null>(null)
  const [effect, setEffect] = useState('')
  const step = run ? nextStepFor(run, snap.locals) : null

  const add = async () => {
    if (!text.trim()) return
    try { await sync.capture(kind, text, run?.id ?? null, step?.stepId ?? null); setText(''); setError(null) } catch { setError('Save failed. Your text is still here.') }
  }
  const send = async (id: string) => {
    if (!effect.trim()) { setError('Say what the line should do in the song.'); return }
    try { await sync.sendToStudio(id, effect); setSending(null); setEffect(''); setError(null) } catch { setError('Save failed. Nothing was sent.') }
  }
  const label: Record<Capture['kind'], string> = { page: 'Page', note: 'Note link', line: 'Line' }

  return <section className="gw-body">
    <h1 className="gw-title">Captures</h1>
    <p className="gw-hint">Kept on this phone. A capture logs no time and completes nothing.</p>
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
      return <li key={c.id} className="gw-capture">
        <p className="gw-capture-kind">{label[c.kind]}</p>
        {c.kind === 'note' && obsidianHref(c.text) ? <a href={obsidianHref(c.text)!} className="gw-capture-text">{c.text}</a> : <p className="gw-capture-text">{c.text}</p>}
        <div className="gw-row-actions">
          {c.kind === 'line' && !c.sent && <button type="button" className="gw-link-btn" aria-pressed={c.favourite} onClick={() => void sync.setFavourite(c.id, !c.favourite)}>{c.favourite ? '★ Favourite' : '☆ Favourite'}</button>}
          {c.kind === 'line' && c.favourite && !c.sent && sending !== c.id && <button type="button" className="gw-link-btn" onClick={() => { setSending(c.id); setEffect('') }}>Send to Studio</button>}
          {!c.sent && <button type="button" className="gw-link-btn" onClick={() => void sync.removeCapture(c.id).catch(() => {})}>Remove</button>}
        </div>
        {sending === c.id && <div className="gw-field">
          <label htmlFor={`gw-effect-${c.id}`}>What should this line do?</label>
          <input id={`gw-effect-${c.id}`} type="text" maxLength={400} value={effect} onChange={e => setEffect(e.target.value)} />
          <div className="gw-row-actions">
            <button type="button" className="gw-secondary" onClick={() => void send(c.id)}>Send</button>
            <button type="button" className="gw-link-btn" onClick={() => setSending(null)}>Cancel</button>
          </div>
        </div>}
        {c.sent && <p className={`gw-hint${pending ? ' gw-gold' : ''}`}>{pending ? 'Waiting to send to Studio' : CANDIDATE_TEXT[c.candidateState ?? ''] ?? 'Sent to Studio'}</p>}
      </li>
    })}</ul>
  </section>
}

