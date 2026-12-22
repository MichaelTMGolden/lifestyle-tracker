import type { HeatCell } from '../../ui/hooks'
import { trendIntervals } from '../health/data'
import { addDays } from '../habits/insights'

/** Separate the display intensity from the underlying completion level. */
export function activitySeries(cells: HeatCell[]) {
  return cells.map(({ date, title, level }) => ({ date, title, percent: level * 25 }))
}

type TrendMetric = {
  key: string
  label: string
  unit: string
  fmt: (value: number) => string
}

/** Keep the caption and date ranges tied to the series that supplied the data. */
export function healthSeries(metric: TrendMetric, points: {date: string; value: number}[], days: number, today: string) {
  const unit = metric.key === 'sleep_score' || metric.key === 'body_battery' ? 'Out of 100'
    : metric.key === 'sleep_total_min' ? 'minutes' : metric.unit
  const rows = trendIntervals(points, days, today).map(({ start, end, value }) => ({
    value: value == null ? null : Math.round(value),
    label: end ? `−${end}d` : 'Now',
    hint: `${addDays(today, -start)} – ${addDays(today, -end)} · ${value == null ? 'No data' : metric.fmt(value)}`,
  }))
  return { key: metric.key, label: metric.label, unit, rows }
}
