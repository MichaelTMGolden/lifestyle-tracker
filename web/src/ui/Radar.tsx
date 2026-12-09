import { clampSpoke, radarLabelAnchor, radarPolygonPoints, radarVertex } from './radarMath'

export interface RadarSpokeInput {
  key: string
  label: string
  base: number
  total: number
}

export interface RadarProps {
  spokes: RadarSpokeInput[]
  size?: number
  max?: number
  selectedKey?: string | null
  onSelect?: (key: string) => void
  className?: string
  ariaLabel?: string
}

const RINGS = [2.5, 5.0, 7.5, 10.0]

export function Radar({
  spokes,
  size = 276,
  max = 10,
  selectedKey = null,
  onSelect,
  className,
  ariaLabel = 'Pillar skill radar chart',
}: RadarProps) {
  const cx = size / 2
  const cy = size / 2
  const radius = size * 0.30
  const labelRadius = radius + 16
  const baseValues = spokes.map((s) => clampSpoke(s.base, max))
  const totalValues = spokes.map((s) => clampSpoke(s.total, max))

  const basePoly = radarPolygonPoints(baseValues, radius, cx, cy, max)
  const totalPoly = radarPolygonPoints(totalValues, radius, cx, cy, max)

  return (
    <svg
      className={`ui-radar ${className ?? ''}`}
      viewBox={`0 0 ${size} ${size}`}
      role="img"
      aria-label={ariaLabel}
    >
      {/* Concentric threshold rings (2.5 / 5.0 / 7.5 / 10) */}
      {RINGS.map((ringVal) => (
        <polygon
          key={ringVal}
          className={`ui-radar__ring${ringVal === 8.5 ? ' ui-radar__ring--cap' : ''}`}
          points={radarPolygonPoints(spokes.map(() => ringVal), radius, cx, cy, max)}
        />
      ))}

      {/* Spoke axis lines */}
      {spokes.map((s, i) => {
        const tip = radarVertex(i, spokes.length, max, radius, cx, cy, max)
        return <line key={s.key} className="ui-radar__axis" x1={cx} y1={cy} x2={tip.x} y2={tip.y} />
      })}

      {/* Outer polygon: Base + Practice Momentum (0..10) */}
      <polygon className="ui-radar__momentum" points={totalPoly} />

      {/* Inner polygon: Locked Objective Base (0..8.5) */}
      <polygon className="ui-radar__base" points={basePoly} />

      {/* Interactive nodes & labels */}
      {spokes.map((s, i) => {
        const pt = radarVertex(i, spokes.length, s.total, radius, cx, cy, max)
        const lblPt = radarVertex(i, spokes.length, max, labelRadius, cx, cy, max)
        const anchor = radarLabelAnchor(i, spokes.length)
        const active = selectedKey === s.key
        const shortName = s.label.split('&')[0].trim()
        return (
          <g
            key={s.key}
            className={`ui-radar__spoke${active ? ' is-selected' : ''}`}
            onClick={() => onSelect?.(s.key)}
            role={onSelect ? 'button' : undefined}
            tabIndex={onSelect ? 0 : undefined}
            onKeyDown={(e) => {
              if (onSelect && (e.key === 'Enter' || e.key === ' ')) {
                e.preventDefault()
                onSelect(s.key)
              }
            }}
            aria-label={`${s.label}: ${s.total.toFixed(1)} of 10`}
          >
            <circle className="ui-radar__hit" cx={lblPt.x} cy={lblPt.y} r={20} />
            <circle className="ui-radar__dot" cx={pt.x} cy={pt.y} r={active ? 4.5 : 3.2} />
            <text
              className="ui-radar__label"
              x={lblPt.x}
              y={lblPt.y - 3}
              textAnchor={anchor}
            >
              {shortName}
            </text>
            <text
              className="ui-radar__score"
              x={lblPt.x}
              y={lblPt.y + 9}
              textAnchor={anchor}
            >
              {clampSpoke(s.total, max).toFixed(1)}
            </text>
          </g>
        )
      })}
    </svg>
  )
}
