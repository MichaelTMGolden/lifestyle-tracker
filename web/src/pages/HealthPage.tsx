// Health: today's readiness and its inputs, trends from Garmin, and saved weekly reviews.
import { useState, type FormEvent } from 'react'
import { useQueries, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router-dom'
import { api, type ReviewOutput, type ReviewRecommendation, type WeeklyReview } from '../api'
import { dateKey, recommendationTag } from '../dailyPlanning'
import { useTodayBundle } from '../todayData'
import { Button, Card, Pill, Ring, SectionHead, Skeleton, Spark, Stat, Tabs } from '../ui'
import { useToast } from '../ui/hooks'
import { ageDays, ago, daily, trend, trendIntervals, validReading } from './health/data'
import './health/health.css'
import { useContrast } from '../contrast/release'
import { formatMinutes } from '../contrast/present'
import { Choices, Expand, Heading, Info, Meter, MiniBars, PageTitle } from './progress/Progress'
import { addDays } from './habits/insights'

const METRICS = [
  { key: 'sleep_score', label: 'Sleep score', fmt: (v: number) => Math.round(v).toString(), unit: '', better: 'up' },
  { key: 'resting_hr', label: 'Resting HR', fmt: (v: number) => Math.round(v).toString(), unit: 'bpm', better: 'down' },
  { key: 'hrv', label: 'HRV', fmt: (v: number) => Math.round(v).toString(), unit: 'ms', better: 'up' },
  { key: 'sleep_total_min', label: 'Sleep', fmt: (v: number) => `${Math.floor(v / 60)}h ${Math.round(v % 60)}m`, unit: '', better: 'up' },
  { key: 'steps', label: 'Steps', fmt: (v: number) => Math.round(v).toLocaleString(), unit: '', better: 'up' },
  { key: 'stress_avg', label: 'Stress', fmt: (v: number) => Math.round(v).toString(), unit: 'avg', better: 'down' },
  { key: 'body_battery', label: 'Body Battery', fmt: (v: number) => Math.round(v).toString(), unit: '', better: 'up' },
] as const
const ranges = [{ value: '14', label: '2 weeks' }, { value: '30', label: '30 days' }, { value: '90', label: '90 days' }] as const

export default function HealthPage() {
  const today = dateKey()
  const contrast = useContrast()
  const sync = useQuery({ queryKey: ['garmin-status'], queryFn: api.garminStatus, enabled: contrast })
  const [range, setRange] = useState<(typeof ranges)[number]['value']>('30')
  const days = Number(range)
  const bundle = useTodayBundle()
  const trajectory = useQuery({ queryKey: ['health-trajectory'], queryFn: api.healthTrajectory })
  const series = useQueries({ queries: METRICS.map(m => ({ queryKey: ['metric', m.key], queryFn: () => api.metric(m.key, 180) })) })
  const t = bundle.data?.today
  // When today has no reading yet, the latest one stands in, dimmed and dated.
  const latest = (key: (typeof METRICS)[number]['key']) => {
    const q = series[METRICS.findIndex(m => m.key === key)]
    // Only valid, genuine readings stand in (see validReading).
    const last = q?.data ? daily(q.data.filter(p => validReading(key, p))).at(-1) : undefined
    return last ? { value: last.value, when: ago(last.date, today) } : null
  }
  const reading = (now: number | null, key: (typeof METRICS)[number]['key'], show: (v: number) => string) => {
    if (now != null) return { value: show(now) }
    const l = latest(key)
    return l ? { value: show(l.value), sub: l.when, stale: true } : { value: '–', sub: 'No reading', unit: undefined }
  }

  const todayView = <>
    <header className="hl-head">
      <h1>Health</h1>
      <p className="hl-head__sub">From Garmin · <Link to="/settings/connect">sync and sources</Link></p>
    </header>

    <Card title="Today" aside={t?.readinessLabel && <Pill tone={t.readiness == null ? 'warn' : t.readiness >= 70 ? 'good' : undefined}>{t.readinessLabel}</Pill>}>
      {!t ? <Skeleton lines={2} /> : <>
        <div className="hl-today">
          {t.readiness != null
            ? <Ring value={t.readiness} max={100} size={72} stroke={5} label={`Readiness ${t.readiness} of 100`}>{t.readiness}</Ring>
            : <div className="hl-today__none" aria-hidden="true">–</div>}
          <div className="hl-today__stats">
            <Stat label="Sleep" {...reading(t.lastSleepScore, 'sleep_score', v => String(Math.round(v)))} />
            <Stat label="Resting HR" unit="bpm" {...reading(t.restingHr, 'resting_hr', v => String(Math.round(v)))} />
            <Stat label="HRV" unit="ms" {...reading(t.hrv ?? null, 'hrv', v => String(Math.round(v)))} />
            <Stat label="Body Battery" {...reading(t.bodyBattery, 'body_battery', v => String(Math.round(v)))} />
            <Stat label="Steps" {...reading(t.stepsToday, 'steps', v => Math.round(v).toLocaleString())} />
          </div>
        </div>
        <ul className="hl-inputs" aria-label="Readiness inputs">
          {t.readinessComponents.map(c => <li key={c.key}>
            <span>{c.label}</span>
            <span className={c.status === 'fresh' ? 'hl-ok' : 'hl-stale'}>{c.status === 'missing' ? 'Not recorded'
              : c.recordedAt ? `${c.status === 'fresh' ? 'Up to date' : 'Stale'} · ${ageDays(c.recordedAt.slice(0, 10), today) === 0 ? 'today' : `${ageDays(c.recordedAt.slice(0, 10), today)}d ago`}` : c.status}</span>
          </li>)}
        </ul>
      </>}
      <WeightQuickLog />
    </Card>

  </>

  const baselines = trajectory.data && trajectory.data.metrics.some(m => m.sampleCount > 0 || m.startingBaseline != null) && (
      <Card title="Where I Was → Where I Am" aside={<Pill>Rolling vs Baseline</Pill>}>
        <div className="hl-trends">
          {trajectory.data.metrics.filter(m => m.sampleCount > 0 || m.startingBaseline != null).map(m => {
            const fmtVal = (v: number | null) => {
              if (v == null) return '—'
              if (m.key === 'sleep_total_min') return `${Math.floor(v / 60)}h ${Math.round(v % 60)}m`
              return `${Number.isInteger(v) ? v : v.toFixed(1)}${m.unit ? ` ${m.unit}` : ''}`
            }
            const tone = m.direction === 'improving' ? 'good' : m.direction === 'declining' ? 'warn' : undefined
            const sign = m.deltaFromStart != null && m.deltaFromStart > 0 ? '+' : ''
            return (
              <div key={m.key} className="hl-trend">
                <div className="hl-trend__text">
                  <span className="hl-trend__label">{m.label}</span>
                  <span className="hl-trend__value" style={{ fontSize: 16 }}>
                    {fmtVal(m.startingBaseline)} → {fmtVal(m.current14d)}
                  </span>
                  <span className="hl-trend__sub">
                    {m.ninetyDaysAgo != null && <>90d ago: {fmtVal(m.ninetyDaysAgo)} · </>}
                    {m.deltaFromStart != null && <>Net {sign}{m.deltaFromStart.toFixed(1)} {m.unit}</>}
                    {m.target != null && <> · Goal {fmtVal(m.target)}</>}
                  </span>
                </div>
                <Pill tone={tone}>{m.direction}</Pill>
              </div>
            )
          })}
        </div>
      </Card>
    )

  const trends = <section aria-labelledby="hl-trends" className="hl-section">
      <SectionHead id="hl-trends" title="Trends" />
      {!contrast && <Tabs options={ranges} value={range} onChange={setRange} label="Trend range" />}
      <div className="hl-trends">
        {METRICS.map((m, i) => {
          const q = series[i]
          if (q.isPending) return <div key={m.key} className="hl-trend"><Skeleton height={36} /></div>
          const genuine = daily((q.data ?? []).filter(p => validReading(m.key, p)))
          const s = trend(genuine, days, today)
          // Nothing in range: show the last genuine reading, dimmed, rather than a dash.
          const old = s.avg == null ? genuine.at(-1) ?? null : null
          const good = s.change == null || Math.abs(s.change) < 0.5 ? null : (s.change > 0) === (m.better === 'up')
          return <div key={m.key} className="hl-trend">
            <div className="hl-trend__text">
              <span className="hl-trend__label">{m.label}</span>
              <span className={`hl-trend__value${old ? ' hl-trend__value--stale' : ''}`}>{s.avg != null ? m.fmt(s.avg) : old ? m.fmt(old.value) : '–'}{(s.avg != null || old) && m.unit && <small> {m.unit}</small>}</span>
              <span className="hl-trend__sub">
                {s.avg != null ? `${days}-day average` : old ? `Last reading ${ago(old.date, today)}` : 'No readings yet'}
                {s.change != null && Math.abs(s.change) >= 0.5 && <span className={good ? 'hl-ok' : 'hl-stale'}> · {s.change > 0 ? '▲' : '▼'} {m.fmt(Math.abs(s.change))}</span>}
              </span>
            </div>
            <Spark values={s.recent.map(p => p.value)} label={`${m.label}, last ${days} days`} />
          </div>
        })}
      </div>
    </section>

  if (!contrast) return <div className="hl-page">{todayView}{baselines}{trends}<WeeklySummary /></div>

  // The API holds the current readiness score, not a series of historical
  // scores. Graph a real recorded metric, with its own unit and no imputation.
  const chart = METRICS.map((m, i) => {
    const points = daily((series[i].data ?? []).filter(p => validReading(m.key, p)))
    return { metric: m, recent: trend(points, days, today).recent }
  }).find(m => m.recent.length)
  const bars = trendIntervals(chart?.recent ?? [], days, today).map(({ start, end, value }) => {
    return { value: value == null ? null : Math.round(value), label: end ? `−${end}d` : 'Now',
      hint: `${addDays(today, -start)} – ${addDays(today, -end)} · ${value == null ? 'No data' : chart?.metric.fmt(value)}` }
  })
  const stamp = sync.data?.lastSyncedAt ? new Date(sync.data.lastSyncedAt) : null
  const sleep = latest('sleep_total_min')
  const current = [
    { label: 'Sleep', ...(sleep ? { value: formatMinutes(sleep.value), sub: sleep.when === 'today' ? undefined : sleep.when } : { value: '–', sub: 'No reading' }) },
    { label: 'Resting HR', ...reading(t?.restingHr ?? null, 'resting_hr', v => Math.round(v) + ' bpm') },
    { label: 'HRV', ...reading(t?.hrv ?? null, 'hrv', v => Math.round(v) + ' ms') },
    { label: 'Body Battery', ...reading(t?.bodyBattery ?? null, 'body_battery', v => Math.round(v) + ' / 100') },
    { label: 'Steps', ...reading(t?.stepsToday ?? null, 'steps', v => Math.round(v).toLocaleString() + (t?.settings.stepsTarget ? ' / ' + t.settings.stepsTarget.toLocaleString() : '')) },
  ]
  const baseline = trajectory.data?.metrics.filter(m => m.sampleCount > 0 || m.startingBaseline != null) ?? []
  const primary = baseline.filter(m => ['resting_hr', 'hrv'].includes(m.key))
  const trendUnit = chart?.metric.key === 'sleep_score' || chart?.metric.key === 'body_battery' ? 'Out of 100'
    : chart?.metric.key === 'sleep_total_min' ? 'minutes' : chart?.metric.unit
  return <div className="pd-progress" data-page="health">
    <PageTitle title="Health"><Link className="link" to="/settings/connect">Connections</Link></PageTitle>
    <div className="meta">Garmin{stamp && <> · {dateKey(stamp) === today ? 'Today' : stamp.toLocaleDateString()}, {stamp.toLocaleTimeString('en-IE', { hour: '2-digit', minute: '2-digit' })}</>}</div>
    <div className="cols paneGrid sep">
      <section data-zone="habits" aria-label="Today’s readiness">
        {bundle.error && <button className="link" onClick={() => void bundle.refetch()}>Retry today’s readings</button>}
        <Expand label="Readiness inputs, sleep score and freshness" summary={
          <div className="entry stack">
            <div className="label">Today’s readiness</div>
            <div className="big">{t?.readiness ?? '–'} <small>/ 100</small></div>
            {t?.readiness != null && <Meter label="Readiness" value={t.readiness} max={100} />}
          </div>
        }>
          <div className="meta">{t?.readinessLabel}</div>
          <Info name="Sleep score" value={t?.lastSleepScore ?? (latest('sleep_score') ? `${latest('sleep_score')?.value} · ${latest('sleep_score')?.when}` : '–')} />
          {t?.readinessComponents.map(c => <Info key={c.key} name={c.label}
            value={c.status === 'missing' ? 'Not recorded' : (c.status === 'fresh' ? 'Up to date' : 'Stale') + (c.recordedAt ? ' · ' + ago(c.recordedAt.slice(0, 10), today) : '')} />)}
        </Expand>
        {current.map(r => <Info key={r.label} name={r.label} value={<>{r.value}{r.sub && <small> · {r.sub}</small>}</>} />)}
      </section>
      <section data-zone="plan" aria-label="Trends">
        <Heading title="Trends" icon="trend" />
        <Choices options={ranges} current={range} onChoose={setRange} label="Trend range" />
        {chart && <MiniBars key={chart.metric.key + range} label={chart.metric.label} rows={bars} />}
        <Expand label="View all seven trends and comparisons" summary={<div className="meta">{chart ? [chart.metric.label, trendUnit].filter(Boolean).join(' · ') : 'View all readings'}</div>}>
          {trends}
        </Expand>
        <Heading title="Where I was → Where I am" />
        {baseline.length ? <Expand label="View all rolling results, goals and baselines" summary={
          (primary.length ? primary : baseline.slice(0, 2)).map(m => {
            const fmt = (v: number | null) => v == null ? '–' : m.key === 'sleep_total_min' ? formatMinutes(v) : Number(v.toFixed(1))
            return <Info key={m.key} name={m.label} value={`${fmt(m.startingBaseline)} → ${fmt(m.current14d)} ${m.key === 'sleep_total_min' ? '' : m.unit}`} />
          })
        }>{baselines}</Expand> : trajectory.isError ? <button className="link" onClick={() => void trajectory.refetch()}>Retry baselines</button> :
          <div className="meta">{trajectory.isPending ? 'Loading…' : 'No baseline recorded yet.'}</div>}
        <Heading title="Weight" />
        <WeightQuickLog compact />
        <WeeklySummary />
      </section>
    </div>
  </div>
}

/** Show saved reviews and offer generation when it has been enabled on the server. */
function WeeklySummary() {
  const qc = useQueryClient()
  const toast = useToast()
  const latest = useQuery({ queryKey: ['review-latest'], queryFn: api.latestReview })
  const [busy, setBusy] = useState(false)
  const lastMonday = (() => { const d = new Date(); d.setHours(12); d.setDate(d.getDate() - ((d.getDay() + 6) % 7) - 7); return dateKey(d) })()

  async function writeNow() {
    setBusy(true)
    try {
      const r = await api.generateReview(lastMonday)
      toast.show({ message: r.status === 'Generated' ? 'Summary written.' : "Couldn't write the summary this time.", tone: r.status === 'Generated' ? undefined : 'error' })
      await qc.invalidateQueries({ queryKey: ['review-latest'] })
    } catch (e) { toast.show({ message: e instanceof Error ? e.message : String(e), tone: 'error' }) }
    finally { setBusy(false) }
  }

  const review = latest.data?.review ?? null
  if (!latest.data?.enabled && review?.status !== 'Generated') return null
  return <section aria-labelledby="hl-summary" className="hl-section">
    <SectionHead id="hl-summary" title={latest.data?.enabled ? 'Weekly summary' : 'Saved weekly summary'} aside={review?.status === 'Generated' && <span className="hl-muted">Week of {new Date(`${review.weekStart}T12:00:00`).toLocaleDateString(undefined, { day: 'numeric', month: 'short' })}</span>} />
    {!review || review.status !== 'Generated' ? <Card>
        <p className="hl-p">{review?.status === 'Failed' ? "Last week's summary couldn't be written. It will try again automatically." : 'Your first summary arrives Monday at 8:00.'}</p>
        <Button size="sm" disabled={busy} onClick={() => void writeNow()}>{busy ? 'Writing…' : "Write last week's now"}</Button>
      </Card>
      : <ReviewCard review={review} />}
  </section>
}

function WeightQuickLog({ compact = false }: { compact?: boolean }) {
  const qc = useQueryClient()
  const toast = useToast()
  const [kg, setKg] = useState('')
  const [busy, setBusy] = useState(false)
  async function submit(e: FormEvent) {
    e.preventDefault()
    const val = parseFloat(kg)
    if (!Number.isFinite(val) || val < 30 || val > 250 || busy) return
    setBusy(true)
    try {
      await api.addWeight(val)
      setKg('')
      toast.show({ message: `Weight logged · ${val} kg` })
      await Promise.all([qc.invalidateQueries({ queryKey: ['metric'] }), qc.invalidateQueries({ queryKey: ['today-bundle'] })])
    } catch (err) { toast.show({ message: err instanceof Error ? err.message : String(err), tone: 'error' }) }
    finally { setBusy(false) }
  }
  if (compact) return <form className="stack sep" onSubmit={e => void submit(e)}>
    <label>Kilograms<input type="number" inputMode="decimal" step="0.1" min={30} max={250} required value={kg} onChange={e => setKg(e.target.value)} /></label>
    <button className="primary block" type="submit" disabled={busy}>{busy ? 'Saving…' : 'Log weight'}</button>
  </form>
  return <form onSubmit={e => void submit(e)} style={{ display: 'flex', gap: 8, alignItems: 'center', marginTop: 12 }}>
    <label className="ui-sr-only" htmlFor="hl-weight-input">Body weight (kg)</label>
    <input id="hl-weight-input" className="hb-input" style={{ maxWidth: 132 }} type="number" inputMode="decimal" step="0.1" min={30} max={250}
      placeholder="Weight (kg)" value={kg} onChange={e => setKg(e.target.value)} />
    <Button type="submit" size="sm" variant="quiet" disabled={busy || !kg.trim()}>{busy ? 'Saving…' : 'Log weight'}</Button>
  </form>
}

function ReviewCard({ review }: { review: WeeklyReview }) {
  const qc = useQueryClient()
  const toast = useToast()
  const todos = useQuery({ queryKey: ['todos'], queryFn: api.todos })
  const [addingTag, setAddingTag] = useState<string | null>(null)
  const out = review.output && !('error' in review.output) ? review.output as ReviewOutput : null
  const recs = [...(out?.recommendations ?? [])].sort((a, b) => rank(a.priority) - rank(b.priority))
  const existingTags = new Set((todos.data ?? []).flatMap(t => t.notes?.match(/\[weekly-review:[^\]]+\]/g) ?? []))

  async function addToPlan(r: ReviewRecommendation) {
    const tag = recommendationTag(review.weekStart, r)
    if (addingTag || existingTags.has(tag)) return
    setAddingTag(tag)
    try {
      await api.createTodo({ title: r.text.trim(), notes: tag, priority: r.priority === 'high' ? 1 : 2, scope: 'personal' })
      await qc.invalidateQueries({ queryKey: ['todos'] })
      toast.show({ message: 'Added to Plan.' })
    } catch (e) { toast.show({ message: e instanceof Error ? e.message : String(e), tone: 'error' }) }
    finally { setAddingTag(null) }
  }

  return <Card tone="accent">
    {review.narrative && <p className="hl-narrative">{review.narrative}</p>}
    {(out?.wins?.length ?? 0) > 0 && <div className="hl-list"><h3 className="hl-label">Went well</h3><ul>{out!.wins!.map(w => <li key={w.factId + w.text}>{w.text}</li>)}</ul></div>}
    {(out?.misses?.length ?? 0) > 0 && <div className="hl-list"><h3 className="hl-label">Slipped</h3><ul>{out!.misses!.map(m => <li key={m.factId + m.text}>{m.text}</li>)}</ul></div>}
    {recs.length > 0 && <div className="hl-list"><h3 className="hl-label">This week</h3><ul>{recs.map(r => {
      const tag = recommendationTag(review.weekStart, r)
      const planned = existingTags.has(tag)
      return <li key={r.text} style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
        <span>{r.priority === 'high' && <Pill tone="accent">Priority</Pill>} {r.text}</span>
        {planned ? <span className="hl-muted" style={{ fontSize: 12 }}>In Plan ✓</span>
          : <Button size="sm" variant="quiet" disabled={addingTag === tag} onClick={() => void addToPlan(r)}>+ Plan</Button>}
      </li>
    })}</ul></div>}
  </Card>
}
const rank = (p: string | null) => p === 'high' ? 0 : p === 'medium' ? 1 : 2
