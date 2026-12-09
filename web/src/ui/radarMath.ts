// Pure SVG geometry helpers for <Radar /> — zero React/DOM/CSS imports so Node tests can import directly.

export interface RadarPoint {
  x: number
  y: number
}

export function clampSpoke(value: number, max = 10): number {
  if (!Number.isFinite(value)) return 0
  return Math.max(0, Math.min(max, Math.round(value * 100) / 100))
}

/** Vertex on a regular n-gon starting at 12 o'clock (-PI/2) moving clockwise. */
export function radarVertex(
  index: number,
  total: number,
  value: number,
  radius: number,
  cx: number,
  cy: number,
  max = 10,
): RadarPoint {
  const safeTotal = Math.max(3, total)
  const angle = -Math.PI / 2 + (index * 2 * Math.PI) / safeTotal
  const norm = clampSpoke(value, max) / max
  return {
    x: Math.round((cx + Math.cos(angle) * radius * norm) * 100) / 100,
    y: Math.round((cy + Math.sin(angle) * radius * norm) * 100) / 100,
  }
}

export function radarPolygonPoints(
  values: readonly number[],
  radius: number,
  cx: number,
  cy: number,
  max = 10,
): string {
  return values
    .map((v, i) => {
      const p = radarVertex(i, values.length, v, radius, cx, cy, max)
      return `${p.x},${p.y}`
    })
    .join(' ')
}

export function radarLabelAnchor(index: number, total: number): 'start' | 'middle' | 'end' {
  const angle = -Math.PI / 2 + (index * 2 * Math.PI) / Math.max(3, total)
  const cos = Math.cos(angle)
  if (Math.abs(cos) < 0.18) return 'middle'
  return cos > 0 ? 'start' : 'end'
}
