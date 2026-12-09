import { useCallback, useEffect, useState } from 'react'
import { Button, Card } from '../../ui'
import { pillarsApi } from '../../pillarsApi'
import type { WeeklyDeckResponse } from '../../pillarsApi'
import './deck.css'

const MATCH_LABEL: Record<string, string> = {
  hevy_push: 'Auto: Hevy Push',
  hevy_pull: 'Auto: Hevy Pull',
  hevy_legs: 'Auto: Hevy Legs',
  run: 'Auto: Garmin / Strava Run',
  habit_log: 'Auto: Habit Practice Log',
  manual: 'Manual Deck Card',
}

export function WeeklyDeck() {
  const [deck, setDeck] = useState<WeeklyDeckResponse | null>(null)
  const [busy, setBusy] = useState(false)
  const [err, setErr] = useState<string | null>(null)
  const [newTitle, setNewTitle] = useState('')
  const [newTarget, setNewTarget] = useState(2)

  const applyDeck = useCallback((d: WeeklyDeckResponse) => {
    setDeck(d)
    setErr(null)
  }, [])

  const load = useCallback(async () => {
    try {
      applyDeck(await pillarsApi.weeklyDeck())
    } catch (e) {
      setErr(e instanceof Error ? e.message : 'Could not load weekly deck')
    }
  }, [applyDeck])

  useEffect(() => {
    let live = true
    pillarsApi.weeklyDeck().then(
      (d) => { if (live) applyDeck(d) },
      (e) => { if (live) setErr(e instanceof Error ? e.message : 'Could not load weekly deck') },
    )
    return () => { live = false }
  }, [applyDeck])

  async function changeMode(mode: 'normal' | 'travel' | 'deload') {
    if (!deck || busy) return
    setBusy(true)
    try {
      setDeck(await pillarsApi.setDeckMode(mode, deck.weekStart))
    } catch (e) {
      setErr(e instanceof Error ? e.message : 'Could not switch mode')
    } finally {
      setBusy(false)
    }
  }

  async function claim(templateId: number, delta: number) {
    if (!deck || busy) return
    setBusy(true)
    try {
      setDeck(await pillarsApi.claimDeckCard(templateId, delta, deck.weekStart))
    } catch (e) {
      setErr(e instanceof Error ? e.message : 'Could not update claim')
    } finally {
      setBusy(false)
    }
  }

  async function addCard(e: React.FormEvent) {
    e.preventDefault()
    if (!newTitle.trim() || busy) return
    setBusy(true)
    try {
      await pillarsApi.createDeckTemplate({
        title: newTitle.trim(),
        targetCount: newTarget,
        travelTargetCount: Math.max(0, newTarget - 1),
        deloadTargetCount: Math.max(1, Math.ceil(newTarget / 2)),
      })
      setNewTitle('')
      await load()
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : 'Could not add card')
    } finally {
      setBusy(false)
    }
  }

  if (!deck) return <Card>{err ?? 'Loading weekly session deck...'}</Card>

  const pct = deck.totalTargetSessions > 0 ? Math.round((deck.completedSessions / deck.totalTargetSessions) * 100) : 100

  return (
    <div className="deck">
      <Card>
        <div className="deck-head">
          <div>
            <h3 style={{ margin: 0 }}>
              Weekly Session Deck · {deck.weekStart} to {deck.weekEnd}
            </h3>
            <p className="deck-card__meta" style={{ margin: '4px 0 0' }}>
              {deck.completedSessions} / {deck.totalTargetSessions} sessions cleared ({pct}%) — resets Mondays
            </p>
          </div>
          <div className="deck-modes" role="group" aria-label="Week intensity mode">
            {(['normal', 'travel', 'deload'] as const).map((m) => (
              <button
                key={m}
                type="button"
                className={`deck-mode-btn${deck.mode === m ? ' is-active' : ''}`}
                disabled={busy}
                onClick={() => changeMode(m)}
              >
                {m === 'normal' ? 'Normal' : m === 'travel' ? 'Travel Week' : 'Deload Week'}
              </button>
            ))}
          </div>
        </div>

        <div className="deck-bar" style={{ marginTop: 12 }}>
          <div className="deck-bar__fill" style={{ width: `${Math.min(100, pct)}%` }} />
        </div>

        {deck.mode !== 'normal' && (
          <div className="deck-shield" style={{ marginTop: 12 }}>
            {deck.mode === 'travel'
              ? 'Travel Week active — minimum session targets lowered and streak/goal-pace alert nags paused.'
              : 'Deload Week active — recovery targets enabled and streak/goal-pace alert nags paused.'}
          </div>
        )}
        {err && <p className="pillar-status-msg">{err}</p>}
      </Card>

      <div className="deck-grid">
        {deck.cards.map((c) => {
          const fillPct = c.effectiveTarget > 0 ? Math.min(100, Math.round((c.completedCount / c.effectiveTarget) * 100)) : 100
          return (
            <Card key={c.id} className={`deck-card${c.isComplete ? ' is-complete' : ''}`}>
              <div className="deck-card__top">
                <div>
                  <h4 className="deck-card__title">{c.title}</h4>
                  <span className="deck-card__meta">
                    {MATCH_LABEL[c.autoMatchKind] ?? c.autoMatchKind}
                    {c.inSeason ? ' · In Season' : ''}
                  </span>
                </div>
                <span className="pillar-pill pillar-pill--accent">
                  {c.completedCount} / {c.effectiveTarget}
                </span>
              </div>

              <div className="deck-bar">
                <div className="deck-bar__fill" style={{ width: `${fillPct}%` }} />
              </div>

              <div className="deck-card__actions">
                <span className="deck-card__meta">
                  {c.autoClaimedCount > 0 ? `${c.autoClaimedCount} synced` : 'No auto-sync yet'}
                  {c.manualClaimedCount > 0 ? ` · ${c.manualClaimedCount} manual` : ''}
                </span>
                <div className="pillar-actions">
                  {c.manualClaimedCount > 0 && (
                    <Button size="sm" variant="quiet" disabled={busy} onClick={() => claim(c.id, -1)}>
                      -1
                    </Button>
                  )}
                  <Button size="sm" variant="ghost" disabled={busy} onClick={() => claim(c.id, +1)}>
                    +1 Claim
                  </Button>
                </div>
              </div>
            </Card>
          )
        })}
      </div>

      <Card>
        <form onSubmit={addCard} style={{ display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'center' }}>
          <input
            className="hb-input"
            placeholder="Custom weekly session card (e.g. Vocal Booth Take)..."
            value={newTitle}
            onChange={(e) => setNewTitle(e.target.value)}
          />
          <input
            className="hb-input"
            type="number"
            min={1}
            max={14}
            value={newTarget}
            onChange={(e) => setNewTarget(Number(e.target.value) || 1)}
            style={{ width: 80 }}
            aria-label="Weekly target sessions"
          />
          <Button type="submit" size="sm" variant="ghost" disabled={busy || !newTitle.trim()}>
            Add Deck Card
          </Button>
        </form>
      </Card>
    </div>
  )
}
