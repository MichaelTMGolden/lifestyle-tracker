import { useCallback, useEffect, useState } from 'react'
import { Button, Card, Pill } from '../../ui'
import { songsApi, type SongProject, type SongsOverview } from '../../songsApi'
import './anvil.css'

export interface SongAnvilProps {
  onScoreChanged?: () => void
}

export function SongAnvil({ onScoreChanged }: SongAnvilProps) {
  const [data, setData] = useState<SongsOverview | null>(null)
  const [loading, setLoading] = useState(true)
  const [err, setErr] = useState<string | null>(null)
  const [newTitle, setNewTitle] = useState('')
  const [newCentral, setNewCentral] = useState('')
  const [putInAnvil, setPutInAnvil] = useState(false)
  const [busyId, setBusyId] = useState<number | null>(null)
  const [drafts, setDrafts] = useState<Record<number, { title: string; centralLine: string; lyrics: string; notes: string }>>({})
  const [expandedVaultId, setExpandedVaultId] = useState<number | null>(null)

  const applyOverview = useCallback((res: SongsOverview) => {
    setData(res)
    const nextDrafts: Record<number, { title: string; centralLine: string; lyrics: string; notes: string }> = {}
    for (const s of res.songs) {
      nextDrafts[s.id] = {
        title: s.title,
        centralLine: s.centralLine ?? '',
        lyrics: s.currentLyricsText,
        notes: s.notes ?? '',
      }
    }
    setDrafts(nextDrafts)
    setErr(null)
    setLoading(false)
  }, [])

  const load = useCallback(async () => {
    try {
      applyOverview(await songsApi.songs())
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

  async function saveSong(song: SongProject, overrides?: Partial<SongProject>) {
    const d = drafts[song.id]
    setBusyId(song.id)
    setErr(null)
    try {
      await songsApi.updateSong(song.id, {
        title: overrides?.title ?? d?.title ?? song.title,
        centralLine: overrides?.centralLine !== undefined ? overrides.centralLine : d?.centralLine ?? song.centralLine,
        currentLyricsText: d?.lyrics ?? song.currentLyricsText,
        notes: d?.notes ?? song.notes,
        inAnvil: overrides?.inAnvil,
        inCampaign: overrides?.inCampaign,
        bandLocked: overrides?.bandLocked,
        stage: overrides?.stage,
        revision: song.revision,
      })
      await load()
      onScoreChanged?.()
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : 'Could not save song')
    } finally {
      setBusyId(null)
    }
  }

  async function runCritique(song: SongProject) {
    setBusyId(song.id)
    setErr(null)
    try {
      await songsApi.critiqueSong(song.id)
      await load()
      onScoreChanged?.()
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : 'AI Critique failed')
    } finally {
      setBusyId(null)
    }
  }

  async function removeSong(id: number) {
    setBusyId(id)
    setErr(null)
    try {
      await songsApi.deleteSong(id)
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
  const otherSongs = data.songs.filter((s) => !s.inAnvil || s.stage === 'shipped')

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
          const d = drafts[s.id] ?? { title: s.title, centralLine: s.centralLine ?? '', lyrics: s.currentLyricsText, notes: s.notes ?? '' }
          const a = s.analysis
          const busy = busyId === s.id
          return (
            <Card key={s.id} className="anvil-song">
              <div className="anvil__head">
                <input
                  className="hb-input"
                  value={d.title}
                  onChange={(e) => setDrafts((m) => ({ ...m, [s.id]: { ...d, title: e.target.value } }))}
                  aria-label="Song title"
                />
                <Pill tone="good">Base {s.deterministicScore.toFixed(1)}/8.5</Pill>
              </div>
              <input
                className="hb-input"
                placeholder="Central thesis line / chorus hook…"
                value={d.centralLine}
                onChange={(e) => setDrafts((m) => ({ ...m, [s.id]: { ...d, centralLine: e.target.value } }))}
                aria-label="Central line"
              />
              <textarea
                className="anvil-song__textarea"
                placeholder="Write verse / chorus / bridge stanzas separated by blank lines…"
                value={d.lyrics}
                onChange={(e) => setDrafts((m) => ({ ...m, [s.id]: { ...d, lyrics: e.target.value } }))}
              />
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
                {data.criticEnabled && (
                  <Button size="sm" variant="ghost" disabled={busy} onClick={() => void runCritique(s)}>
                    AI Critique
                  </Button>
                )}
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
              </div>
            </Card>
          )
        })}
      </div>

      {otherSongs.length > 0 && (
        <Card>
          <h4 style={{ margin: '0 0 8px' }}>Song Vault &amp; Shipped Catalogue</h4>
          {otherSongs.map((s) => (
            <div key={s.id}>
              <div className="anvil-vault-row">
                <div>
                  <strong>{s.title}</strong>{' '}
                  <span className="anvil__meta">
                    · {s.stage} · {s.analysis.wordCount}w · Score {s.deterministicScore.toFixed(1)}/8.5
                    {s.inCampaign ? ' · Campaign' : ''}
                    {s.bandLocked ? ' · Band Locked' : ''}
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
                  <Button size="sm" variant="quiet" disabled={busyId === s.id} onClick={() => void removeSong(s.id)}>
                    Delete
                  </Button>
                </div>
              </div>
              {expandedVaultId === s.id && drafts[s.id] && (
                <div style={{ padding: '8px 0 12px', display: 'flex', flexDirection: 'column', gap: 8 }}>
                  <input
                    className="hb-input"
                    value={drafts[s.id].centralLine}
                    placeholder="Central line…"
                    onChange={(e) =>
                      setDrafts((m) => ({ ...m, [s.id]: { ...drafts[s.id], centralLine: e.target.value } }))
                    }
                  />
                  <textarea
                    className="anvil-song__textarea"
                    value={drafts[s.id].lyrics}
                    onChange={(e) =>
                      setDrafts((m) => ({ ...m, [s.id]: { ...drafts[s.id], lyrics: e.target.value } }))
                    }
                  />
                  <div className="anvil__actions">
                    <Button size="sm" variant="primary" onClick={() => void saveSong(s)}>
                      Save Draft
                    </Button>
                  </div>
                </div>
              )}
            </div>
          ))}
        </Card>
      )}
    </section>
  )
}
