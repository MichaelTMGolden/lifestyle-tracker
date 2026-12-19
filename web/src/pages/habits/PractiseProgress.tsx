// Practise Hub on the Singing / Guitar habit page: what's getting better,
// where the time goes, recent personal bests and the weekly rhythm. Built
// from the sessions the desktop app sends; shows nothing for other habits.
import { useQuery } from '@tanstack/react-query'
import { api, type PractiseInstrument, type PractiseProgress as Progress, type PractiseSkill } from '../../api'
import { fmtHours, LOCALE } from '../../lib'
import { Bars, Progress as Bar, Spark, Stat } from '../../ui'
import './practise.css'
import { Link } from 'react-router-dom'
import { WritingEntry } from '../../ghostie/writing/WritingEntry'

const AREA_LABELS: Record<string, string> = {
  pitch_ear: 'Pitch & ear', breath_efficiency: 'Breath & support', range_register: 'Range', distortion_extreme: 'Grit & extreme vocals',
  technique_speed: 'Technique & speed', fretboard_harmony: 'Fretboard & chords', ear_fluency: 'Ear', rhythm_groove: 'Rhythm & timing',
  observation_ideas: 'Observation & ideas', imagery_wordcraft: 'Imagery & wordcraft', hooks_central_line: 'Hooks & central line',
  rhythm_prosody: 'Rhythm & prosody', structure_arc: 'Structure & arc', revision_finishing: 'Revision & finishing',
}
const areaLabel = (a: string) => AREA_LABELS[a] ?? a.replace(/_/g, ' ')
const shortDate = (k: string) => new Date(`${k}T12:00:00`).toLocaleDateString(LOCALE, { day: 'numeric', month: 'short' })
const MILESTONES = [5, 10, 25, 50, 100, 250, 500, 1000].map(h => h * 60)

/** The next hours milestone and how far along it you are. */
function nextMilestone(minutes: number) {
  const next = MILESTONES.find(m => m > minutes) ?? Math.ceil((minutes + 1) / 60000) * 60000
  const prev = [...MILESTONES].reverse().find(m => m <= minutes) ?? 0
  return { next, fraction: (minutes - prev) / (next - prev) }
}

function delta(now: number, before: number, unit: string) {
  const d = now - before
  if (d > 0) return { text: `▲ ${d} ${unit} on the 7 before`, tone: 'good' as const }
  if (d < 0) return { text: `${before} ${unit} the 7 before`, tone: undefined }
  return { text: 'same as the 7 before', tone: undefined }
}

/** Shows only on the habit(s) Practise Hub sends minutes to; both instruments when they share one habit. */
export function PractiseProgressSection({ habitId }: { habitId: number }) {
  const status = useQuery({ queryKey: ['practise-hub-status'], queryFn: api.practiseHubStatus })
  const habits = status.data?.habits
  const isWriting = habits?.writing === habitId
  const instruments = (['voice', 'guitar', 'writing'] as const).filter(i => habits?.[i] === habitId)
  const writingHist = useQuery({ queryKey: ['writing-history'], queryFn: api.writingHistory, enabled: isWriting })
  return <>
    {isWriting && <WritingEntry />}
    {isWriting && writingHist.data && <section className="pp" aria-label="Writing history summary">
      <div className="hb-card__goal-line">
        <span><b>{writingHist.data.summary.headline}</b></span>
        <Link to="/ghostie/writing?view=history">Writing history</Link>
      </div>
      {writingHist.data.summary.creditedMinutes !== writingHist.data.summary.reportedMinutes && (
        <p className="pp-note">{writingHist.data.summary.creditedMinutes} min credited to this habit · {writingHist.data.summary.reportedMinutes} min reported.</p>
      )}
    </section>}
    {instruments.map(i => <InstrumentProgress key={i} instrument={i} />)}
  </>
}

function InstrumentProgress({ instrument }: { instrument: PractiseInstrument }) {
  const progress = useQuery({ queryKey: ['practise-progress', instrument], queryFn: () => api.practiseProgress(instrument) })
  if (!progress.data?.hasData) return null
  return <Section p={progress.data} />
}

function Section({ p }: { p: Progress }) {
  const week = delta(p.thisWeek.minutes, p.lastWeek.minutes, 'min')
  const days = delta(p.thisWeek.days, p.lastWeek.days, p.thisWeek.days === 1 ? 'day' : 'days')
  const ms = nextMilestone(p.totals.minutes)
  const improving = p.skills.filter(s => (s.changePct ?? 0) > 2)
  const top = (improving.length ? improving : p.skills.filter(s => s.days >= 2)).slice(0, 4)
  const rest = p.skills.filter(s => !top.includes(s))
  const areaMax = Math.max(1, ...p.areas.map(a => a.minutes30))
  const quiet = p.quietAreas.map(areaLabel)

  const titleId = `pp-title-${p.instrument}`
  return <section className="pp" aria-labelledby={titleId}>
    <h3 id={titleId} className="hb-sheet__label">Practise Hub · {p.instrument === 'voice' ? 'voice' : p.instrument === 'writing' ? 'writing' : 'guitar'} skills</h3>

    <div className="hb-sheet__stats">
      <Stat label="Last 7 days" value={p.thisWeek.minutes} unit="min" sub={week.text} tone={week.tone} />
      <Stat label="Days practised" value={p.thisWeek.days} sub={days.text} tone={days.tone} />
      <Stat label="All time" value={fmtHours(p.totals.minutes)} sub={`${p.totals.sessions} sessions`} />
      <Stat label="Personal bests" value={p.personalBests30} sub="last 30 days" tone={p.personalBests30 ? 'accent' : undefined} />
    </div>
    <div className="pp-milestone">
      <div className="hb-card__goal-line"><span>Next milestone: {fmtHours(ms.next)}</span><span>{fmtHours(ms.next - p.totals.minutes)} to go</span></div>
      <Bar value={Math.round(ms.fraction * 100)} max={100} label={`${Math.round(ms.fraction * 100)}% of the way to ${fmtHours(ms.next)}`} />
    </div>

    <h4 className="pp-sub">{improving.length ? 'Getting better' : 'Your skills'}</h4>
    {top.length
      ? <ul className="pp-skills">{top.map(s => <SkillRow key={`${s.kind}|${s.activity}`} s={s} />)}</ul>
      : <p className="pp-empty">Trends appear once a skill has scores on two different days. Keep going.</p>}

    {p.recentBests.length > 0 && <>
      <h4 className="pp-sub">Recent personal bests</h4>
      <ul className="pp-bests">
        {p.recentBests.map(b => <li key={`${b.kind}|${b.activity}`}>
          <span className="pp-bests__name">{b.name}</span>
          <span><b>{b.display}</b>{b.previousDisplay && <small> · beat {b.previousDisplay}</small>}</span>
          <small className="pp-muted">{shortDate(b.date)}</small>
        </li>)}
      </ul>
    </>}

    <h4 className="pp-sub">Where your time goes · last 30 days</h4>
    <ul className="pp-areas">
      {p.areas.map(a => {
        const d = a.minutes30 - a.minutesPrev30
        return <li key={a.area}>
          <span className="pp-areas__name">{areaLabel(a.area)}{p.focusArea === a.area && <span className="pp-tag">focus</span>}</span>
          <span className="pp-areas__bar" aria-hidden="true"><span style={{ width: `${(a.minutes30 / areaMax) * 100}%` }} /></span>
          <span className="pp-areas__num">{a.minutes30} min{a.minutesPrev30 > 0 || a.minutes30 > 0 ? <small className={d > 0 ? 'pp-up' : 'pp-muted'}> {d > 0 ? `▲ ${d}` : d < 0 ? `▼ ${-d}` : '='}</small> : null}</span>
        </li>
      })}
    </ul>
    {quiet.length > 0 && <p className="pp-note">Not practised in the last two weeks: {quiet.join(', ')}.</p>}

    <h4 className="pp-sub">Practice per week · last 12 weeks</h4>
    <Bars label="Practise Hub minutes per week" bars={p.weeks.map(w => ({
      key: w.weekStart, label: String(Number(w.weekStart.slice(8))), value: w.minutes,
      readout: `Week of ${shortDate(w.weekStart)}: ${w.minutes} min, ${w.sessions} session${w.sessions === 1 ? '' : 's'}`,
    }))} />

    {rest.length > 0 && <details className="pp-all">
      <summary>All {p.skills.length} scored skills</summary>
      <ul className="pp-skills">{rest.map(s => <SkillRow key={`${s.kind}|${s.activity}`} s={s} />)}</ul>
    </details>}
  </section>
}

function SkillRow({ s }: { s: PractiseSkill }) {
  const values = s.points.map(p => s.higherIsBetter ? p.value : -p.value)
  const change = s.changePct
  return <li className="pp-skill">
    <div className="pp-skill__text">
      <span className="pp-skill__name">{s.name}{s.kind === 'bench' && <span className="pp-tag">test</span>}</span>
      <small className="pp-muted">{areaLabel(s.area)} · {s.days} day{s.days === 1 ? '' : 's'} · best {s.bestDisplay}</small>
      <span className="pp-skill__journey">{s.days >= 2 ? <>{s.firstDisplay} → <b>{s.latestDisplay}</b></> : <b>{s.latestDisplay}</b>}</span>
    </div>
    <div className="pp-skill__trend">
      <Spark values={values} label={`${s.name} trend over ${s.days} days`} width={96} height={30} />
      {change !== null && <span className={change > 2 ? 'pp-up' : change < -2 ? 'pp-down' : 'pp-muted'}>{change > 0 ? '+' : ''}{change}%</span>}
    </div>
  </li>
}
