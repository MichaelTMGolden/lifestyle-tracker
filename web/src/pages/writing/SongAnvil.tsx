import { useCallback, useEffect, useState } from 'react'
import { Button, Card, Pill } from '../../ui'
import { songsApi, type SongApiError, type SongProject, type SongsOverview } from '../../songsApi'
import {
  canCritiqueSong,
  createBuffer,
  editSongBuffer,
  loadPersistedBuffers,
  markBufferConflict,
  markBufferFailed,
  markBufferPending,
  persistBuffers,
  reconcileSongBuffers,
  recordSongBackup,
  setCritiqueApproval,
  undoSongBuffer,
  type SongBuffer,
  type SongFields,
} from './songBuffers'
import './anvil.css'

export interface SongAnvilProps {
  onScoreChanged?: () => void
}

const SAVE_STATE_LABEL: Record<SongBuffer['saveState'], { text: string; tone?: 'accent' | 'good' | 'warn' }> = {
  clean: { text: 'Saved' },
  dirty: { text: 'Unsaved draft', tone: 'warn' },
  pending: { text: 'Saving…', tone: 'warn' },
  saved: { text: 'Saved', tone: 'good' },
  conflict: { text: 'Conflict · Needs review', tone: 'warn' },
  failed: { text: 'Save failed', tone: 'warn' },
}

export function SongAnvil({ onScoreChanged }: SongAnvilProps) {
  const [data, setData] = useState<SongsOverview | null>(null)
  const [loading, setLoading] = useState(true)
  const [err, setErr] = useState<string | null>(null)
  const [newTitle, setNewTitle] = useState('')
  const [newCentral, setNewCentral] = useState('')
  const [putInAnvil, setPutInAnvil] = useState(false)
  const [busyId, setBusyId] = useState<number | null>(null)
  const [buffers, setBuffers] = useState<Record<number, SongBuffer>>(() => loadPersistedBuffers())
  const [expandedVaultId, setExpandedVaultId] = useState<number | null>(null)

  const updateBuffers = useCallback((fn: (prev: Record<number, SongBuffer>) => Record<number, SongBuffer>) => {
    setBuffers((prev) => {
      const next = fn(prev)
      persistBuffers(next)
      return next
    })
  }, [])

  const applyOverview = useCallback((res: SongsOverview, justSavedSongId: number | null = null) => {
    setData(res)
    updateBuffers((prev) => reconcileSongBuffers(prev, res.songs, justSavedSongId))
    setErr(null)
    setLoading(false)
  }, [updateBuffers])

  const load = useCallback(async (justSavedSongId: number | null = null) => {
    try {
      applyOverview(await songsApi.songs(), justSavedSongId)
    } catch (e) {
      setErr(e instanceof Error ? e.message : 'Could not load songs')
      setLoading(false)
    }
  }, [applyOverview])

  useEffect(() => {
    let live = true
    songsApi.songs().then(
      (res) => { if (live) applyOverview(res) },
      (e) => {
        if (!live) return
        setErr(e instanceof Error ? e.message : 'Could not load songs')
        setLoading(false)
      },
    )
    return () => { live = false }
  }, [applyOverview])

  async function handleCreate(e: React.FormEvent) {
    e.preventDefault()
    if (!newTitle.trim()) return
    setErr(null)
    try {
      await songsApi.createSong({
        title: newTitle.trim(),
        centralLine: newCentral.trim() || null,
        inAnvil: putInAnvil,
        stage: putInAnvil ? 'anvil' : 'vault',
      })
      setNewTitle('')
      setNewCentral('')
      setPutInAnvil(false)
      await load()
      onScoreChanged?.()
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : 'Failed to create song')
    }
  }

  function editField(song: SongProject, patch: Partial<SongFields>) {
    updateBuffers((prev) => editSongBuffer(prev, song, patch))
  }

  function undoField(songId: number) {
    updateBuffers((prev) => undoSongBuffer(prev, songId))
  }

  async function saveSong(
    song: SongProject,
    overrides?: Partial<SongProject> & { resolveLegacy?: boolean; forceRevision?: number },
  ) {
    const buf = buffers[song.id] ?? createBuffer(song)
    const d = buf.fields
    setBusyId(song.id)
    setErr(null)
    updateBuffers((prev) => markBufferPending(prev, song))
    try {
      const notesChanged = d.humanNotes !== buf.serverFields.humanNotes
      await songsApi.updateSong(song.id, {
        title: overrides?.title ?? d.title,
        centralLine: overrides?.centralLine !== undefined ? overrides.centralLine : d.centralLine,
        currentLyricsText: overrides?.currentLyricsText !== undefined ? overrides.currentLyricsText : d.lyrics,
        notes: overrides?.notes !== undefined ? overrides.notes : (notesChanged || overrides?.resolveLegacy ? d.humanNotes : undefined),
        inAnvil: overrides?.inAnvil,
        inCampaign: overrides?.inCampaign,
        bandLocked: overrides?.bandLocked,
        stage: overrides?.stage,
        revision: overrides?.forceRevision ?? buf.baseRevision ?? song.revision,
        resolveLegacy: overrides?.resolveLegacy,
      })
      await load(song.id)
      onScoreChanged?.()
    } catch (ex) {
      const apiErr = ex as SongApiError
      if (apiErr?.status === 409 && apiErr.conflict) {
        updateBuffers((prev) =>
          markBufferConflict(
            prev,
            song,
            apiErr.conflict?.error ?? 'conflict',
            apiErr.conflict?.message ?? apiErr.message,
            apiErr.conflict?.current ?? null,
          ),
        )
      } else {
        const msg = ex instanceof Error ? ex.message : 'Could not save song'
        updateBuffers((prev) => markBufferFailed(prev, song, msg))
        setErr(msg)
      }
    } finally {
      setBusyId(null)
    }
  }

  function keepServerVersion(song: SongProject) {
    const buf = buffers[song.id]
    if (buf?.dirty) {
      recordSongBackup({
        songId: song.id,
        baseRevision: buf.baseRevision,
        fields: buf.fields,
        reason: 'conflict_discarded_for_service',
        savedAt: new Date().toISOString(),
      })
    }
    const target = (buf?.conflictServer as SongProject | null) ?? song
    updateBuffers((prev) => ({ ...prev, [song.id]: createBuffer(target) }))
    void load()
  }

  async function runCritique(song: SongProject) {
    const buf = buffers[song.id] ?? createBuffer(song)
    const gate = canCritiqueSong(buf, song)
    if (!gate.ok) {
      setErr(gate.reason)
      return
    }
    setBusyId(song.id)
    setErr(null)
    try {
      await songsApi.critiqueSong(song.id, { expectedRevision: song.revision ?? 1, approved: true })
      await load()
      onScoreChanged?.()
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : 'AI Critique failed')
    } finally {
      setBusyId(null)
    }
  }

  async function archiveSong(song: SongProject) {
    const buf = buffers[song.id]
    if (buf?.dirty) {
      recordSongBackup({
        songId: song.id,
        baseRevision: buf.baseRevision,
        fields: buf.fields,
        reason: 'archived_with_unsaved_draft',
        savedAt: new Date().toISOString(),
      })
    }
    await saveSong(song, { inAnvil: false, stage: 'archived' })
  }

  async function restoreArchivedSong(song: SongProject) {
    setBusyId(song.id)
    setErr(null)
    try {
      await songsApi.updateSong(song.id, { stage: 'vault', inAnvil: false, revision: song.revision })
      await load(song.id)
      onScoreChanged?.()
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : 'Could not restore song')
    } finally {
      setBusyId(null)
    }
  }

  async function removeSong(song: SongProject) {
    const buf = buffers[song.id]
    if (buf?.dirty) {
      recordSongBackup({
        songId: song.id,
        baseRevision: buf.baseRevision,
        fields: buf.fields,
        reason: 'local_delete_backup',
        savedAt: new Date().toISOString(),
      })
    }
    setBusyId(song.id)
    setErr(null)
    try {
      await songsApi.deleteSong(song.id)
      updateBuffers((prev) => {
        const next = { ...prev }
        delete next[song.id]
        return next
      })
      await load()
      onScoreChanged?.()
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : 'Could not delete song')
    } finally {
      setBusyId(null)
    }
  }

  if (loading && !data) return <Card>Loading Writing Anvil…</Card>
  if (!data) return <Card>{err ?? 'Writing Anvil unavailable'}</Card>

  const anvilSongs = data.songs.filter((s) => s.inAnvil && s.stage !== 'shipped' && s.stage !== 'archived')
  const otherSongs = data.songs.filter((s) => (!s.inAnvil || s.stage === 'shipped') && s.stage !== 'archived')
  const archivedSongs = data.songs.filter((s) => s.stage === 'archived')

  const renderConflictAndLegacy = (s: SongProject, buf: SongBuffer) => (
    <>
      {s.legacyDisagreement && (
        <div className="anvil-conflict-box" role="alert">
          <strong>Legacy lyric snapshot disagrees with shared lyric</strong>
          <span>Both versions and your human notes were kept. Choose which lyric becomes authoritative:</span>
          <div className="anvil-compare-grid">
            <div>
              <div className="anvil__meta">Shared lyric (Rev {s.revision ?? 1})</div>
              <div className="anvil-compare-pane">{s.legacyDisagreement.sharedLyrics || '(blank)'}</div>
            </div>
            <div>
              <div className="anvil__meta">Legacy embedded snapshot</div>
              <div className="anvil-compare-pane">{s.legacyDisagreement.embeddedLyrics || '(blank)'}</div>
            </div>
          </div>
          <div className="anvil__actions">
            <Button
              size="sm"
              variant="primary"
              disabled={busyId === s.id}
              onClick={() => void saveSong(s, { currentLyricsText: s.currentLyricsText, resolveLegacy: true })}
            >
              Keep shared lyric
            </Button>
            <Button
              size="sm"
              variant="ghost"
              disabled={busyId === s.id}
              onClick={() => {
                const chosen = s.legacyDisagreement?.embeddedLyrics ?? ''
                editField(s, { lyrics: chosen })
                void saveSong(s, { currentLyricsText: chosen, resolveLegacy: true })
              }}
            >
              Use legacy snapshot
            </Button>
          </div>
        </div>
      )}

      {buf.saveState === 'conflict' && (
        <div className="anvil-conflict-box" role="alert">
          <strong>
            {buf.conflictReason === 'archived'
              ? 'Archived song conflict · Pending edit held for review'
              : `Revision conflict · Your base Rev ${buf.baseRevision} vs service Rev ${buf.conflictServer?.revision ?? s.revision ?? '?'}`}
          </strong>
          <span>{buf.error ?? 'Both versions are preserved. Compare them before deciding.'}</span>
          <div className="anvil-compare-grid">
            <div>
              <div className="anvil__meta">Your unsaved draft on this device</div>
              <div className="anvil-compare-pane">{buf.fields.lyrics || '(blank)'}</div>
            </div>
            <div>
              <div className="anvil__meta">Service version (Rev {buf.conflictServer?.revision ?? s.revision ?? 1})</div>
              <div className="anvil-compare-pane">{buf.conflictServer?.currentLyricsText ?? s.currentLyricsText ?? '(blank)'}</div>
            </div>
          </div>
          <div className="anvil__actions">
            {buf.conflictReason !== 'archived' && (
              <Button
                size="sm"
                variant="primary"
                disabled={busyId === s.id}
                onClick={() => void saveSong(s, { forceRevision: buf.conflictServer?.revision ?? s.revision })}
              >
                Save my draft as next revision
              </Button>
            )}
            <Button size="sm" variant="ghost" disabled={busyId === s.id} onClick={() => keepServerVersion(s)}>
              Keep service version (backup local draft)
            </Button>
          </div>
        </div>
      )}

      {buf.saveState === 'failed' && buf.error && (
        <p role="alert" className="anvil__error">Save failed: {buf.error} (your draft is still held locally).</p>
      )}
    </>
  )

  return (
    <section className="hb-sheet__section anvil" aria-labelledby="hb-anvil">
      <Card>
        <div className="anvil__head">
          <div>
            <h3 id="hb-anvil" className="anvil__title">Songwriting Vault &amp; 2-Slot Anvil</h3>
            <p className="anvil__sub">
              Capture up to 30 ideas in the Vault; forge strictly 2 active songs on The Anvil at once to protect Finish Rate.
            </p>
          </div>
          <div className="anvil__caps">
            <Pill tone="good">Anvil {data.anvilCount}/{data.anvilMax}</Pill>
            <Pill>Vault {data.vaultCount}/{data.vaultMax}</Pill>
            <Pill tone={data.campaignCount > 0 ? 'warn' : undefined}>Campaign {data.campaignCount}/{data.campaignMax}</Pill>
            <Pill>Shipped {data.shippedCount}</Pill>
          </div>
        </div>

        <form className="anvil__new" onSubmit={handleCreate} style={{ marginTop: 12 }}>
          <input
            className="hb-input"
            placeholder="New song title…"
            value={newTitle}
            onChange={(e) => setNewTitle(e.target.value)}
            aria-label="New song title"
          />
          <input
            className="hb-input"
            placeholder="Central thesis line (optional hook)…"
            value={newCentral}
            onChange={(e) => setNewCentral(e.target.value)}
            aria-label="Central line"
          />
          <div className="anvil__actions">
            <label style={{ fontSize: 12.5, display: 'inline-flex', alignItems: 'center', gap: 6 }}>
              <input
                type="checkbox"
                checked={putInAnvil}
                disabled={data.anvilCount >= data.anvilMax}
                onChange={(e) => setPutInAnvil(e.target.checked)}
              />
              Put on Anvil
            </label>
            <Button type="submit" size="sm" variant="primary" disabled={!newTitle.trim()}>
              Add Song
            </Button>
          </div>
        </form>
        {err && <p role="alert" className="anvil__error">{err}</p>}
      </Card>

      <div className="anvil__slots">
        {anvilSongs.length === 0 && (
          <Card>
            <p className="anvil__sub">No songs currently on The Anvil. Promote an idea from your Vault below.</p>
          </Card>
        )}
        {anvilSongs.map((s) => {
          const buf = buffers[s.id] ?? createBuffer(s)
          const d = buf.fields
          const a = s.analysis
          const busy = busyId === s.id
          const stateBadge = SAVE_STATE_LABEL[buf.saveState]
          const critiqueGate = canCritiqueSong(buf, s)
          return (
            <Card key={s.id} className="anvil-song">
              <div className="anvil-status-row">
                <span>
                  Rev {s.revision ?? 1}
                  {(s.dossierRevision ?? 0) > 0 ? ` · Hub dossier v${s.dossierRevision}` : ''}
                  {(s.pendingCandidates ?? 0) > 0 ? ` · ${s.pendingCandidates} candidate${s.pendingCandidates === 1 ? '' : 's'} pending` : ''}
                </span>
                <div className="anvil__actions">
                  <Pill tone={stateBadge.tone}>{stateBadge.text}</Pill>
                  {buf.history.length > 0 && (
                    <Button size="sm" variant="quiet" disabled={busy} onClick={() => undoField(s.id)}>
                      Undo edit
                    </Button>
                  )}
                </div>
              </div>
              <div className="anvil__head">
                <input
                  className="hb-input"
                  value={d.title}
                  onChange={(e) => editField(s, { title: e.target.value })}
                  aria-label="Song title"
                />
                <Pill tone="good">Base {s.deterministicScore.toFixed(1)}/8.5</Pill>
              </div>
              <input
                className="hb-input"
                placeholder="Central thesis line / chorus hook…"
                value={d.centralLine}
                onChange={(e) => editField(s, { centralLine: e.target.value })}
                aria-label="Central line"
              />
              <textarea
                className="anvil-song__textarea"
                placeholder="Write verse / chorus / bridge stanzas separated by blank lines…"
                value={d.lyrics}
                onChange={(e) => editField(s, { lyrics: e.target.value })}
                aria-label={`Lyrics for ${s.title}`}
              />
              <textarea
                className="anvil-notes-field"
                placeholder="Human notes (kept separate from lyrics and Hub dossier)…"
                value={d.humanNotes}
                onChange={(e) => editField(s, { humanNotes: e.target.value })}
                aria-label={`Notes for ${s.title}`}
              />

              {renderConflictAndLegacy(s, buf)}

              <div className="anvil-song__metrics">
                <span className="anvil-metric-badge">Words <strong>{a.wordCount}</strong></span>
                <span className="anvil-metric-badge">MATTR <strong>{(a.mattr * 100).toFixed(0)}%</strong></span>
                <span className="anvil-metric-badge">Imagery <strong>{(a.concreteness * 100).toFixed(0)}%</strong></span>
                <span className="anvil-metric-badge">Symmetry <strong>{(a.syllableSymmetry * 100).toFixed(0)}%</strong></span>
                <span className="anvil-metric-badge">Rhyme <strong>{(a.rhymeDensity * 100).toFixed(0)}%</strong></span>
                <span className="anvil-metric-badge">Edit Ratio <strong>{(a.editRatio * 100).toFixed(0)}%</strong></span>
                {a.clichesFound.length > 0 && (
                  <span className="anvil-metric-badge" style={{ color: '#e57373' }}>
                    Clichés: {a.clichesFound.join(', ')}
                  </span>
                )}
              </div>

              {s.criticFeedback && (
                <div className="anvil-critic-box">
                  <strong>Critic ({s.criticScore?.toFixed(1) ?? '—'}/8.5):</strong> {s.criticFeedback}
                </div>
              )}

              <div className="anvil__actions">
                <Button size="sm" variant="primary" disabled={busy} onClick={() => void saveSong(s)}>
                  Save &amp; Re-grade
                </Button>
                <Button
                  size="sm"
                  variant={s.bandLocked ? 'primary' : 'ghost'}
                  disabled={busy}
                  onClick={() => void saveSong(s, { bandLocked: !s.bandLocked })}
                >
                  {s.bandLocked ? 'Band Locked ✓' : 'Lock Arrangement'}
                </Button>
                <Button
                  size="sm"
                  variant="ghost"
                  disabled={busy}
                  onClick={() => void saveSong(s, { inCampaign: !s.inCampaign })}
                >
                  {s.inCampaign ? 'In 6-Campaign ✓' : '+ 6-Campaign'}
                </Button>
                <Button
                  size="sm"
                  variant="quiet"
                  disabled={busy}
                  onClick={() => void saveSong(s, { inAnvil: false, stage: 'vault' })}
                >
                  Park to Vault
                </Button>
                <Button
                  size="sm"
                  variant="quiet"
                  disabled={busy}
                  onClick={() => void saveSong(s, { inAnvil: false, stage: 'shipped' })}
                >
                  Ship Song
                </Button>
                <Button
                  size="sm"
                  variant="quiet"
                  disabled={busy}
                  onClick={() => void archiveSong(s)}
                >
                  Archive
                </Button>
              </div>

              {data.criticEnabled && (
                <div className="anvil-critique-gate">
                  <label style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
                    <input
                      type="checkbox"
                      checked={buf.critiqueApprovedForRevision === (s.revision ?? 1) && !buf.dirty}
                      disabled={buf.dirty || buf.saveState === 'conflict'}
                      onChange={(e) => updateBuffers((prev) => setCritiqueApproval(prev, s, e.target.checked))}
                    />
                    Approve sending saved Rev {s.revision ?? 1} for external critique
                  </label>
                  <Button size="sm" variant="ghost" disabled={busy || !critiqueGate.ok} onClick={() => void runCritique(s)}>
                    AI Critique
                  </Button>
                  {buf.dirty && <span>Save changes first</span>}
                </div>
              )}
            </Card>
          )
        })}
      </div>

      {otherSongs.length > 0 && (
        <Card>
          <h4 style={{ margin: '0 0 8px' }}>Song Vault &amp; Shipped Catalogue</h4>
          {otherSongs.map((s) => {
            const buf = buffers[s.id] ?? createBuffer(s)
            const stateBadge = SAVE_STATE_LABEL[buf.saveState]
            return (
              <div key={s.id}>
                <div className="anvil-vault-row">
                  <div>
                    <strong>{s.title}</strong>{' '}
                    <span className="anvil__meta">
                      · {s.stage} · Rev {s.revision ?? 1} · {s.analysis.wordCount}w · Score {s.deterministicScore.toFixed(1)}/8.5
                      {s.inCampaign ? ' · Campaign' : ''}
                      {s.bandLocked ? ' · Band Locked' : ''}
                      {buf.dirty ? ` · ${stateBadge.text}` : ''}
                    </span>
                  </div>
                  <div className="anvil__actions">
                    {s.stage !== 'shipped' && (
                      <Button
                        size="sm"
                        variant="ghost"
                        disabled={busyId === s.id || data.anvilCount >= data.anvilMax}
                        onClick={() => void saveSong(s, { inAnvil: true, stage: 'anvil' })}
                      >
                        Move to Anvil
                      </Button>
                    )}
                    <Button
                      size="sm"
                      variant="quiet"
                      onClick={() => setExpandedVaultId((id) => (id === s.id ? null : s.id))}
                    >
                      {expandedVaultId === s.id ? 'Close' : 'Edit'}
                    </Button>
                    <Button size="sm" variant="quiet" disabled={busyId === s.id} onClick={() => void archiveSong(s)}>
                      Archive
                    </Button>
                    <Button size="sm" variant="quiet" disabled={busyId === s.id} onClick={() => void removeSong(s)}>
                      Delete
                    </Button>
                  </div>
                </div>
                {(expandedVaultId === s.id || buf.saveState === 'conflict') && (
                  <div style={{ padding: '8px 0 12px', display: 'flex', flexDirection: 'column', gap: 8 }}>
                    <div className="anvil-status-row">
                      <span>Rev {s.revision ?? 1}</span>
                      <div className="anvil__actions">
                        <Pill tone={stateBadge.tone}>{stateBadge.text}</Pill>
                        {buf.history.length > 0 && (
                          <Button size="sm" variant="quiet" onClick={() => undoField(s.id)}>
                            Undo edit
                          </Button>
                        )}
                      </div>
                    </div>
                    <input
                      className="hb-input"
                      value={buf.fields.centralLine}
                      placeholder="Central line…"
                      onChange={(e) => editField(s, { centralLine: e.target.value })}
                    />
                    <textarea
                      className="anvil-song__textarea"
                      value={buf.fields.lyrics}
                      onChange={(e) => editField(s, { lyrics: e.target.value })}
                    />
                    <textarea
                      className="anvil-notes-field"
                      placeholder="Human notes…"
                      value={buf.fields.humanNotes}
                      onChange={(e) => editField(s, { humanNotes: e.target.value })}
                    />
                    {renderConflictAndLegacy(s, buf)}
                    <div className="anvil__actions">
                      <Button size="sm" variant="primary" disabled={busyId === s.id} onClick={() => void saveSong(s)}>
                        Save Draft
                      </Button>
                    </div>
                  </div>
                )}
              </div>
            )
          })}
        </Card>
      )}

      {archivedSongs.length > 0 && (
        <Card>
          <details>
            <summary style={{ cursor: 'pointer', fontWeight: 600 }}>
              Archived Songs ({archivedSongs.length})
            </summary>
            <div style={{ marginTop: 8 }}>
              {archivedSongs.map((s) => {
                const buf = buffers[s.id] ?? createBuffer(s)
                return (
                  <div key={s.id} className="anvil-vault-row">
                    <div>
                      <strong>{s.title}</strong>{' '}
                      <span className="anvil__meta">
                        · archived · Rev {s.revision ?? 1}
                        {(s.pendingCandidates ?? 0) > 0
                          ? ` · ${s.pendingCandidates} candidate${s.pendingCandidates === 1 ? '' : 's'} held for review`
                          : ''}
                      </span>
                      {buf.saveState === 'conflict' && renderConflictAndLegacy(s, buf)}
                    </div>
                    <div className="anvil__actions">
                      <Button size="sm" variant="ghost" disabled={busyId === s.id} onClick={() => void restoreArchivedSong(s)}>
                        Restore to Vault
                      </Button>
                    </div>
                  </div>
                )
              })}
            </div>
          </details>
        </Card>
      )}
    </section>
  )
}
