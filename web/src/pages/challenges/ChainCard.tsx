// One Daily challenge as a chain of beads. Tap any past day (or today) to set
// what really happened, so a forgotten day can be back-filled.
import { useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import type { Challenge } from '../../api'
import type { SkillGoal } from '../../skillGoals'
import { chainColumns, chainOf, dayName, isAvoid, type BeadState } from '../../challengeChain'
import { Button, Card, Tabs } from '../../ui'
import { Meter } from '../progress/Progress'
import { Ico } from '../../contrast/icons'
import { addDays } from '../habits/insights'

export type DayState = 'done' | 'clean' | 'slip' | 'none'
export type SetDay = (date: string, state: DayState, label?: string | null) => Promise<void>

const longDate = (key: string) => new Date(`${key}T12:00:00`).toLocaleDateString(undefined, { weekday: 'long', day: 'numeric', month: 'long' })

function join(prev: BeadState | undefined, cur: BeadState) {
  if (prev === 'clean' && (cur === 'clean' || cur === 'today')) return 'var(--rite-accent)'
  if (prev === 'slip' || cur === 'slip' || prev === 'miss' || cur === 'miss') return 'transparent'
  return 'var(--rite-border)'
}

export function ChainCard({ c, today, linkedGoals, onSet, onDelete, compact = false }: {
  compact?: boolean
  c: Challenge
  today: string
  linkedGoals?: SkillGoal[]
  onSet: SetDay
  onDelete: () => void
}) {
  const avoid = isAvoid(c)
  const chain = chainOf(c, today)
  const cols = chainColumns(c.target)
  const [selected, setSelected] = useState<string | null>(null)
  const [slipping, setSlipping] = useState(false)
  const [expanded, setExpanded] = useState(false)
  const [trigger, setTrigger] = useState('')
  const [busy, setBusy] = useState(false)
  const triggers = new Map(c.entries.filter(e => e.isSlip && e.label).map(e => [e.date, e.label!]))

  async function run(date: string, state: DayState, label?: string | null) {
    if (busy) return
    setBusy(true)
    try { await onSet(date, state, label); setSelected(null); setSlipping(false); setTrigger('') }
    finally { setBusy(false) }
  }
  const pick = (date: string) => { setSlipping(false); setTrigger(triggers.get(date) ?? ''); setSelected(s => (s === date ? null : date)) }
  const logSlip = (e: FormEvent, date: string) => { e.preventDefault(); void run(date, 'slip', trigger.trim() || null) }

  const note = chain.best > chain.current && chain.today !== 'clean'
    ? `Your best is ${chain.best}. Back on it.`
    : `${chain.toGo} to go`
  const selBead = selected ? chain.beads.find(b => b.date === selected) : undefined

  const full = <Card className="ch-card">
    <div className="ch-head">
      <h3>{c.name}</h3>
      <Button size="sm" variant="quiet" icon="close" className="ch-danger" aria-label={`Delete ${c.name}`} onClick={onDelete} />
    </div>
    <div className="cg-headline">
      <span className="cg-big">{chain.current}<small>{chain.current === 1 ? 'day' : 'days'}</small></span>
      <span className="cg-note">{note}</span>
    </div>

    <div className="cg-chain" role="group" aria-label={`${c.name}: tap a day to change it`} style={{ ['--cols' as string]: cols }}>
      {chain.beads.map((b, i) => {
        const finish = i === chain.beads.length - 1 && b.state === 'future'
        const what = b.state === 'future' ? 'still to come' : b.state === 'today' ? 'not logged yet' : b.state === 'slip' ? 'slipped' : b.state === 'miss' ? 'missed' : avoid ? 'clean' : 'done'
        const label = `${dayName(b.date, today)}: ${what}${triggers.get(b.date) ? ` (${triggers.get(b.date)})` : ''}`
        return <button key={b.date} type="button" className="cg-link" data-state={b.state}
          data-row-start={i % cols === 0 ? '' : undefined} data-finish={finish ? '' : undefined}
          style={{ ['--join' as string]: i % cols === 0 ? 'transparent' : join(chain.beads[i - 1]?.state, b.state) }}
          disabled={b.state === 'future'} aria-pressed={selected === b.date} aria-label={label} title={label}
          onClick={() => pick(b.date)}><i>{finish ? '★' : ''}</i></button>
      })}
    </div>

    {selBead && <DayPanel date={selBead.date} state={selBead.state} today={today} avoid={avoid} busy={busy}
      trigger={trigger} slipping={slipping || selBead.state === 'slip'}
      onTrigger={setTrigger} onSlipMode={() => setSlipping(true)}
      onSet={(state, label) => void run(selBead.date, state, label)} onClose={() => setSelected(null)} />}

    {!selBead && (slipping
      ? <form className="cg-slip" onSubmit={e => logSlip(e, today)}>
        <label className="ch-field">What set it off? (optional)
          <input className="ch-input" autoFocus maxLength={80} value={trigger} onChange={e => setTrigger(e.target.value)} placeholder="e.g. bored after work" />
        </label>
        <div className="cg-slip__btns">
          <Button type="submit" size="sm" variant="primary" disabled={busy}>Log slip</Button>
          <Button size="sm" variant="quiet" onClick={() => { setSlipping(false); setTrigger('') }}>Cancel</Button>
        </div>
      </form>
      : <TodayActions avoid={avoid} state={chain.today} busy={busy} trigger={triggers.get(today)}
        onSlip={() => setSlipping(true)} onSet={s => void run(today, s)} />)}

    {linkedGoals && linkedGoals.length > 0 && <ul className="ch-linked-goals" aria-label="Linked goals">
      {linkedGoals.map(g => <li key={g.id}><Link to={`/goals/${g.id}`}>{g.title}</Link></li>)}
    </ul>}
  </Card>
  if (!compact) return full
  const value = avoid || c.strict ? c.currentStreak : c.daysDone
  const lastWeek = Array.from({ length: 7 }, (_, i) => addDays(today, i - 6))
  const beadMap = new Map(chain.beads.map(b => [b.date,b.state]))
  const entered = chain.today === 'clean'
  const slip = chain.today === 'slip'
  const todayLabel = slip ? 'Slip recorded' : entered ? avoid ? 'Clean today' : 'Done today' : 'Today'
  function tapToday() {
    if (avoid && !slip) { setSelected(today); setSlipping(true); return }
    void run(today, entered || slip ? 'none' : 'done')
  }
  return <div className="section entry" id={`challenge-${c.id}`} data-zone={avoid ? 'brief' : 'habits'}>
    <div className="label">{avoid ? 'Avoid it' : 'Do it'}</div>
    <div className="heading">
      <h2><button className="pd-heading-btn" aria-expanded={expanded}
        onClick={() => { setExpanded(!expanded); setSelected(null); setSlipping(false) }}>{c.name}</button></h2>
      <b className="pd-counter">{`${value} / ${c.target}`}</b>
    </div>
    <Meter label={c.name} value={value} max={c.target} />
    <div className="days">
      {lastWeek.map(date => {
        const state = beadMap.get(date)
        const what = !state ? 'before start' : state === 'clean' ? avoid ? 'clean' : 'done' : state === 'slip' ? 'slipped' : state === 'miss' ? 'missed' : 'not logged'
        return <span key={date}><button type="button" disabled={!state || busy} onClick={() => pick(date)}
          aria-pressed={selected === date} aria-label={longDate(date) + ' · ' + what}>
          {new Date(date + 'T12:00:00').toLocaleDateString('en-IE', { weekday: 'narrow' })}
          <i className={state === 'clean' ? 'yes' : undefined}>{state === 'clean' ? <Ico name="check" size={14} /> : state === 'slip' ? '×' : '·'}</i>
        </button></span>
      })}
    </div>
    <div className="space">
      <div className="meta">{todayLabel}</div>
      <button type="button" className="link" disabled={busy} onClick={tapToday}>{avoid ? slip ? 'Undo slip' : 'I slipped' : entered ? 'Undo' : 'Mark done'}</button>
    </div>
    {expanded ? <div className="pd-extra pd-expanded">{full}</div> : selBead &&
      <div className="pd-extra"><DayPanel date={selBead.date} state={selBead.state} today={today} avoid={avoid} busy={busy}
        trigger={trigger} slipping={slipping || selBead.state === 'slip'}
        onTrigger={setTrigger} onSlipMode={() => setSlipping(true)}
        onSet={(state, label) => void run(selBead.date, state, label)} onClose={() => { setSelected(null); setSlipping(false) }} /></div>}
  </div>
}

function TodayActions({ avoid, state, busy, trigger, onSlip, onSet }: {
  avoid: boolean; state: 'pending' | 'clean' | 'slip'; busy: boolean; trigger?: string
  onSlip: () => void; onSet: (s: DayState) => void
}) {
  if (avoid) {
    if (state === 'slip') return <div className="cg-actions">
      <span className="cg-actions__note">Slipped today{trigger ? ` · “${trigger}”` : ''}. Back on it tomorrow.</span>
      <Button size="sm" variant="quiet" disabled={busy} onClick={() => onSet('none')}>Undo</Button>
    </div>
    if (state === 'clean') return <div className="cg-actions">
      <span className="cg-actions__done">✓ Sealed for today</span>
      <Button size="sm" variant="quiet" disabled={busy} onClick={() => onSet('none')}>Undo</Button>
    </div>
    return <div className="cg-actions">
      <span className="cg-actions__note">Clean so far today</span>
      <Button size="sm" variant="quiet" disabled={busy} onClick={onSlip}>I slipped</Button>
    </div>
  }
  return state === 'clean'
    ? <div className="cg-actions"><span className="cg-actions__done">✓ Done today</span><Button size="sm" variant="quiet" disabled={busy} onClick={() => onSet('none')}>Undo</Button></div>
    : <div className="cg-actions"><span className="cg-actions__note">Not done yet today</span><Button size="sm" variant="primary" icon="check" disabled={busy} onClick={() => onSet('done')}>Done</Button></div>
}

function DayPanel({ date, state, today, avoid, busy, trigger, slipping, onTrigger, onSlipMode, onSet, onClose }: {
  date: string; state: BeadState; today: string; avoid: boolean; busy: boolean; trigger: string; slipping: boolean
  onTrigger: (v: string) => void; onSlipMode: () => void; onSet: (state: DayState, label?: string | null) => void; onClose: () => void
}) {
  const name = dayName(date, today)
  const sub = name === 'Today' || name === 'Yesterday' ? longDate(date) : ''
  type Opt = 'clean' | 'slip' | 'done' | 'miss'
  const options: readonly { value: Opt; label: string }[] = avoid
    ? [{ value: 'clean', label: 'Clean' }, { value: 'slip', label: 'Slipped' }]
    : [{ value: 'done', label: 'Done' }, { value: 'miss', label: 'Missed' }]
  const current: Opt | '' = avoid
    ? (slipping ? 'slip' : state === 'clean' ? 'clean' : '')
    : (state === 'clean' ? 'done' : state === 'miss' ? 'miss' : '')
  const choose = (v: Opt) => {
    if (v === 'slip') return onSlipMode()
    onSet(v === 'clean' ? 'clean' : v === 'done' ? 'done' : 'none')
  }
  return <div className="cg-day">
    <div className="cg-day__head">
      <span className="cg-day__date">{name}{sub && <small>{sub}</small>}</span>
      <Button size="sm" variant="quiet" icon="close" aria-label="Close" onClick={onClose} />
    </div>
    <Tabs options={options} value={current as Opt} onChange={choose} label={`What happened ${name.toLowerCase()}`} />
    {avoid && slipping && <form className="cg-slip" style={{ border: 0, padding: 0 }} onSubmit={e => { e.preventDefault(); onSet('slip', trigger.trim() || null) }}>
      <input className="ch-input" maxLength={80} value={trigger} onChange={e => onTrigger(e.target.value)} placeholder="What set it off? (optional)" aria-label="What set it off" />
      <div className="cg-slip__btns"><Button type="submit" size="sm" variant="primary" disabled={busy}>Save slip</Button></div>
    </form>}
  </div>
}
