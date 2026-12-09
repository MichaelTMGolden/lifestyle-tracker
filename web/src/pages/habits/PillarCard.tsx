import { useMemo, useState } from 'react'
import { Button, Card, Radar } from '../../ui'
import { pillarsApi } from '../../pillarsApi'
import type { LadderTierState, PillarSummary, PillarsOverview } from '../../pillarsApi'
import './pillars.css'

export interface PillarCardProps {
  pillar: PillarSummary
  ladders: LadderTierState[]
  todayIso: string
  bwLabel?: string
  ironMarksCount?: number
  onUpdated: (overview: PillarsOverview) => void
  onOpenWritingAnvil?: () => void
}

export function PillarCard({
  pillar,
  ladders,
  todayIso,
  bwLabel,
  ironMarksCount,
  onUpdated,
  onOpenWritingAnvil,
}: PillarCardProps) {
  const [selectedKey, setSelectedKey] = useState<string>(pillar.spokes[0]?.key ?? '')
  const [showLadders, setShowLadders] = useState(false)
  const [busy, setBusy] = useState(false)
  const [notice, setNotice] = useState<string | null>(null)

  const selectedSpoke = useMemo(
    () => pillar.spokes.find((s) => s.key === selectedKey) ?? pillar.spokes[0],
    [pillar.spokes, selectedKey],
  )

  const pillarLadders = useMemo(
    () => ladders.filter((l) => l.pillarKey === pillar.key),
    [ladders, pillar.key],
  )

  const chains = useMemo(() => {
    const map = new Map<string, { label: string; tiers: LadderTierState[] }>()
    for (const tier of pillarLadders) {
      const entry = map.get(tier.chain) ?? { label: tier.chainLabel, tiers: [] }
      entry.tiers.push(tier)
      map.set(tier.chain, entry)
    }
    return Array.from(map.entries())
  }, [pillarLadders])

  const lockedCount = pillarLadders.filter((l) => l.status === 'locked').length
  const provisionalCount = pillarLadders.filter((l) => l.status === 'provisional').length

  async function logMinutes(minutes: number) {
    if (!selectedSpoke || busy) return
    setBusy(true)
    setNotice(null)
    try {
      const res = await pillarsApi.logSpokePractice(pillar.key, selectedSpoke.key, {
        minutes,
        habitId: pillar.habitId ?? undefined,
        alsoLogHabit: Boolean(pillar.habitId),
      })
      onUpdated(res.overview)
      setNotice(`+${minutes}m logged on ${selectedSpoke.label}`)
    } catch (e) {
      setNotice(e instanceof Error ? e.message : 'Failed to log practice')
    } finally {
      setBusy(false)
    }
  }

  async function passLadder(tierCode: string) {
    if (busy) return
    setBusy(true)
    setNotice(null)
    try {
      const res = await pillarsApi.logLadderPass({ tierCode })
      onUpdated(res.overview)
      setNotice(
        res.status === 'locked'
          ? '2/2 calendar days reached — Objective Base permanently locked!'
          : '1/2 Provisional pass logged — confirm again on another day to lock.',
      )
    } catch (e) {
      setNotice(e instanceof Error ? e.message : 'Could not log ladder pass')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Card className="pillar-card">
      <div className="pillar-card__head">
        <div>
          <h3 className="pillar-card__title">{pillar.name}</h3>
          <p className="pillar-card__sub">{pillar.subtitle}</p>
        </div>
        <div className="pillar-card__metrics">
          <span className="pillar-pill pillar-pill--accent">{pillar.averageScore.toFixed(1)} / 10</span>
          <span className="pillar-pill">{pillar.totalMinutes28d}m · 28d</span>
          {bwLabel && <span className="pillar-pill">{bwLabel}</span>}
          {typeof ironMarksCount === 'number' && ironMarksCount > 0 && (
            <span className="pillar-pill pillar-pill--gold">{ironMarksCount} Iron Marks</span>
          )}
        </div>
      </div>

      <Radar
        spokes={pillar.spokes.map((s) => ({
          key: s.key,
          label: s.label,
          base: s.objectiveBase,
          total: s.total,
        }))}
        selectedKey={selectedSpoke?.key ?? null}
        onSelect={setSelectedKey}
        ariaLabel={`${pillar.name} skill radar`}
      />

      <div className="pillar-spoke-chips" role="tablist" aria-label={`${pillar.name} spokes`}>
        {pillar.spokes.map((s) => (
          <button
            key={s.key}
            type="button"
            className={`pillar-chip${selectedSpoke?.key === s.key ? ' is-active' : ''}`}
            onClick={() => setSelectedKey(s.key)}
          >
            {s.label.split('&')[0].trim()} · {s.total.toFixed(1)}
          </button>
        ))}
      </div>

      {selectedSpoke && (
        <div className="pillar-spoke-box">
          <div className="pillar-spoke-box__top">
            <span className="pillar-spoke-box__name">{selectedSpoke.label}</span>
            <span className="pillar-spoke-box__break">
              Base {selectedSpoke.objectiveBase.toFixed(1)}/8.5 + Momentum {selectedSpoke.momentum.toFixed(1)}/1.5 ={' '}
              <strong>{selectedSpoke.total.toFixed(1)}</strong>
            </span>
          </div>
          <p className="pillar-spoke-box__source">{selectedSpoke.sourceSummary}</p>
          <div className="pillar-actions">
            <Button size="sm" variant="ghost" disabled={busy} onClick={() => logMinutes(15)}>
              +15m
            </Button>
            <Button size="sm" variant="ghost" disabled={busy} onClick={() => logMinutes(30)}>
              +30m
            </Button>
            {pillar.key === 'writing' && onOpenWritingAnvil && (
              <Button size="sm" variant="primary" onClick={onOpenWritingAnvil}>
                Open Song Anvil
              </Button>
            )}
            {pillarLadders.length > 0 && (
              <Button size="sm" variant="quiet" onClick={() => setShowLadders((v) => !v)}>
                {showLadders
                  ? 'Hide Ladders'
                  : `2-Day Ladders (${lockedCount} locked${provisionalCount > 0 ? `, ${provisionalCount} provisional` : ''})`}
              </Button>
            )}
          </div>
        </div>
      )}

      {notice && <p className="pillar-status-msg">{notice}</p>}

      {showLadders && chains.length > 0 && (
        <div className="pillar-ladders">
          {chains.map(([chainKey, group]) => (
            <div key={chainKey} className="pillar-chain">
              <div className="pillar-chain__title">
                <span>{group.label}</span>
                <span className="pillar-spoke-box__break">
                  {group.tiers.filter((t) => t.status === 'locked').length}/{group.tiers.length} locked
                </span>
              </div>
              {group.tiers.map((tier) => {
                const alreadyToday = tier.passedDates.includes(todayIso)
                const badgeClass =
                  tier.status === 'locked'
                    ? 'pillar-pill pillar-pill--gold'
                    : tier.status === 'provisional'
                      ? 'pillar-pill pillar-pill--accent'
                      : 'pillar-pill'
                const badgeText =
                  tier.status === 'locked'
                    ? `Locked (${tier.baseFloor.toFixed(1)})`
                    : tier.status === 'provisional'
                      ? '1/2 Provisional'
                      : 'Open'
                return (
                  <div key={tier.code} className="pillar-tier-row">
                    <div className="pillar-tier-meta">
                      <strong>{tier.label}</strong>
                      <span className="pillar-tier-crit">{tier.criteria}</span>
                      {tier.passedDates.length > 0 && (
                        <span className="pillar-tier-crit">Confirmed: {tier.passedDates.join(' · ')}</span>
                      )}
                    </div>
                    <div className="pillar-actions">
                      <span className={badgeClass}>{badgeText}</span>
                      {tier.status !== 'locked' && (
                        <Button
                          size="sm"
                          variant={tier.status === 'provisional' ? 'primary' : 'ghost'}
                          disabled={busy || alreadyToday}
                          onClick={() => passLadder(tier.code)}
                        >
                          {alreadyToday ? 'Logged today' : tier.status === 'provisional' ? 'Confirm 2/2' : 'Pass 1/2'}
                        </Button>
                      )}
                    </div>
                  </div>
                )
              })}
            </div>
          ))}
        </div>
      )}
    </Card>
  )
}
