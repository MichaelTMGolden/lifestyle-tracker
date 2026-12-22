// Challenges: things with a finish line. Daily chains ("do it" or "avoid it")
// shown as beads you don't want to break, counts toward a number, and the ones
// you've finished. Finishing is what earns XP; individual days don't.
import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from 'react'
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import { useContrast } from '../contrast/release'
import { GhostMark, Ico } from '../contrast/icons'
import { Choices, Expand, Heading, Info, Meter, PageTitle } from './progress/Progress'
import { api, type Challenge, type ChallengeInput } from '../api'
import { isRunning, useChallengeCache, useChallenges } from '../challengesData'
import { Celebration } from '../components/Celebration'
import { dateKey } from '../dailyPlanning'
import { fmtCount, fmtDate } from '../lib'
import type { SkillGoal } from '../skillGoals'
import { Button, Card, Progress, Sheet, Skeleton, Tabs } from '../ui'
import { useToast } from '../ui/hooks'
import { challengeXp } from './habits/levels'
import { useSkillGoals } from './habits/useSkillGoals'
import { ChainCard, type DayState } from './challenges/ChainCard'
import { dayName } from '../challengeChain'
import '../components/Challenges.css'
import './challenges/challenges.css'
import { WritingEntry } from '../ghostie/writing/WritingEntry'

// Celebrate a challenge's finish only once, not on every load.
const CELEB_KEY = 'pd:challenges-celebrated'
const loadCelebrated = (): number[] => { try { return JSON.parse(localStorage.getItem(CELEB_KEY) || '[]') } catch { return [] } }
const message = (e: unknown) => (e instanceof Error ? e.message : String(e))

export default function ChallengesPage() {
  const contrast = useContrast()
  const [params] = useSearchParams()
  const navigate = useNavigate()
  const [saving, setSaving] = useState(false)
  const toast = useToast()
  const { hash } = useLocation()
  const arrived = useRef('')
  const challenges = useChallenges()
  const cache = useChallengeCache()
  const goals = useSkillGoals().all
  const linkedById = useMemo(() => {
    const links = new Map<number, SkillGoal[]>()
    for (const goal of goals) {
      if (goal.challengeId == null) continue
      const group = links.get(goal.challengeId)
      if (group) group.push(goal)
      else links.set(goal.challengeId, [goal])
    }
    return links
  }, [goals])
  const [adding, setAdding] = useState(false)
  const [celebrated, setCelebrated] = useState(loadCelebrated)
  const today = dateKey()

  const all = challenges.data ?? []
  const running = all.filter(c => isRunning(c) || (!c.isComplete && hash === `#challenge-${c.id}`))
  const finished = all.filter(c => c.isComplete && (!c.archived || hash === `#challenge-${c.id}`))

  useEffect(() => {
    if (!hash.startsWith('#challenge-')) { arrived.current = ''; return }
    const card = document.getElementById(hash.slice(1))
    if (card && arrived.current !== hash) { card.scrollIntoView({ block: 'center' }); arrived.current = hash }
  }, [hash, challenges.data])

  const failed = (e: unknown) => { toast.show({ message: `Couldn't save: ${message(e)}`, tone: 'error' }); void cache.refetch() }

  const setDay = (c: Challenge) => async (date: string, state: DayState, label?: string | null) => {
    try {
      cache.put(await api.setChallengeDay(c.id, date, state, label))
      if (state === 'slip') toast.show({ message: `${dayName(date, today)} logged as a slip. The chain picks up again the next day.` })
    } catch (e) { failed(e) }
  }
  const remove = (c: Challenge) => {
    if (!confirm(`Delete the challenge "${c.name}" and all its days? This can't be undone.`)) return
    api.deleteChallenge(c.id).then(() => cache.drop(c.id), failed)
  }
  const create = async (input: ChallengeInput) => {
    if (saving) return
    setSaving(true)
    try {
      cache.put(await api.createChallenge(input))
      setAdding(false)
      if (contrast) navigate('/challenges', { replace: true })
    } catch (e) { failed(e) }
    finally { setSaving(false) }
  }

  const celebrating = finished.find(c => !celebrated.includes(c.id)) ?? null
  const markCelebrated = (id: number) => {
    const ids = [...new Set([...loadCelebrated(), id])]
    try { localStorage.setItem(CELEB_KEY, JSON.stringify(ids)) } catch { /* private mode */ }
    setCelebrated(ids)
  }

  if (contrast) {
    if (params.get('new') === '1') return <div className="pd-progress pageWidth" data-page="newchallenge">
      <PageTitle title="New challenge" />
      <NewChallengeForm compact saving={saving} onSubmit={input => void create(input)} />
    </div>
    return <div className="pd-progress" data-page="challenges">
      <PageTitle title="Challenges">
        <div className="wrap">
          <Link className="ghost link" to="/ghostie/writing?open=card&from=%2Fchallenges"><GhostMark />Ghostie Writing <Ico name="right" size={13} /></Link>
          <Link className="primary" to="?new=1"><Ico name="plus" size={15} />New challenge</Link>
        </div>
      </PageTitle>
      {challenges.error && <p role="alert">Couldn't load challenges. <button className="link" onClick={() => void challenges.refetch()}>Retry</button></p>}
      {challenges.isPending ? <Skeleton height={180} /> : <div className="tiles sep">
        {running.map(c => c.mode === 'Daily'
          ? <ChainCard key={c.id} compact c={c} today={today} linkedGoals={linkedById.get(c.id)} onSet={setDay(c)} onDelete={() => remove(c)} />
          : <CountCard key={c.id} compact c={c} linkedGoals={linkedById.get(c.id)} onChange={cache.put} onFail={failed} onDelete={() => remove(c)} />)}
      </div>}
      {challenges.isSuccess && !running.length && <div className="meta">No challenges running.</div>}
      <Heading title="Finished" />
      {finished.map(c => <Expand key={c.id} id={`challenge-${c.id}`} label="Challenge details" initial={hash === `#challenge-${c.id}`}
        summary={<Info name={c.name} value={fmtCount(c.mode === 'Quantity' ? c.total : c.strict || c.kind === 'avoid' ? c.bestStreak ?? c.target : c.daysDone) + ' / ' + fmtCount(c.target)} />}>
        <div className="meta">{c.completedAt ? fmtDate(c.completedAt.slice(0, 10)) : 'Completed'} · {c.mode === 'Quantity' ? c.unit || 'Count' : c.strict || c.kind === 'avoid' ? 'Unbroken chain' : 'Days completed'}</div>
        <div className="wrap">
          {linkedById.get(c.id)?.map(g => <Link className="link" key={g.id} to={`/goals/${g.id}`}>{g.title}</Link>)}
          <button type="button" className="quiet" onClick={() => remove(c)}>Delete {c.name}</button>
        </div>
      </Expand>)}
      {celebrating && <FinishCelebration key={celebrating.id} c={celebrating} onDone={() => markCelebrated(celebrating.id)} />}
    </div>
  }
  return <div className="cg-page">
    <header className="cg-head">
      <div>
        <h1>Challenges</h1>
        <p>Don't break the chain.</p>
      </div>
      <Button size="sm" variant="quiet" icon="plus" onClick={() => setAdding(true)}>New challenge</Button>
    </header>
    <WritingEntry />

    {challenges.error && <p className="ch-error" role="alert">Couldn't load challenges ({message(challenges.error)}). <Button size="sm" variant="quiet" onClick={() => void challenges.refetch()}>Retry</Button></p>}
    {challenges.isPending && <div className="ch-grid"><Skeleton height={220} radius={18} /><Skeleton height={220} radius={18} /></div>}

    {!challenges.isPending && <div className="ch-grid">
      {running.map(c => <div key={c.id} id={`challenge-${c.id}`}>
        {c.mode === 'Daily'
          ? <ChainCard c={c} today={today} linkedGoals={linkedById.get(c.id)} onSet={setDay(c)} onDelete={() => remove(c)} />
          : <CountCard c={c} linkedGoals={linkedById.get(c.id)} onChange={cache.put} onFail={failed} onDelete={() => remove(c)} />}
      </div>)}
      {challenges.isSuccess && running.length === 0 && <Card>
        <p className="ch-muted">Nothing running. Start a chain like “30 days no YouTube”, or a count like “write 100 songs”.</p>
        <Button size="sm" variant="primary" icon="plus" onClick={() => setAdding(true)}>New challenge</Button>
      </Card>}
    </div>}

    {finished.length > 0 && <Card title="Finished" flush>
      {finished.map(c => <div key={c.id} id={`challenge-${c.id}`} className="ui-list-row">
        <span className="cg-finished-star" aria-hidden="true">★</span>
        <span className="ui-list-row__text">
          <span className="ui-list-row__title">{c.name}</span>
          <span className="ui-list-row__meta">
            {c.mode === 'Quantity' ? `${fmtCount(c.target)} ${c.unit ?? ''}`.trim() : `${c.target} days, unbroken`}
            {c.completedAt ? ` · ${fmtDate(c.completedAt.slice(0, 10))}` : ''}
          </span>
          {linkedById.has(c.id) && <span className="ui-list-row__meta">
            {linkedById.get(c.id)!.map((g, idx) => <span key={g.id}>{idx > 0 ? ' · ' : ''}<Link to={`/goals/${g.id}`}>{g.title}</Link></span>)}
          </span>}
        </span>
        <Button size="sm" variant="quiet" icon="close" className="ch-danger" aria-label={`Delete ${c.name}`} onClick={() => remove(c)} />
      </div>)}
    </Card>}

    <Sheet open={adding} onClose={() => setAdding(false)} title="New challenge" labelledBy="cg-new-title">
      {adding && <NewChallengeForm onSubmit={input => void create(input)} />}
    </Sheet>

    {celebrating && !adding && <FinishCelebration key={celebrating.id} c={celebrating} onDone={() => markCelebrated(celebrating.id)} />}
  </div>
}

/** The moment a challenge is finished. The close callback is kept stable so the auto-close isn't restarted by re-renders. */
function FinishCelebration({ c, onDone }: { c: Challenge; onDone: () => void }) {
  const latest = useRef(onDone)
  useEffect(() => { latest.current = onDone })
  const done = useCallback(() => latest.current(), [])
  return <Celebration eyebrow="Challenge finished" title={c.name}
    figure={c.mode === 'Quantity' ? fmtCount(c.target) : `${c.target} days`}
    note={`+${challengeXp([c])} XP · ${c.mode === 'Quantity' ? 'target reached.' : 'chain unbroken.'}`} onDone={done} />
}

/** A count toward a number ("write 100 songs"): add one at a time, optionally named. */
function CountCard({ c, linkedGoals, onChange, onFail, onDelete, compact = false }: {
  compact?: boolean
  c: Challenge
  linkedGoals?: SkillGoal[]
  onChange: (c: Challenge) => void
  onFail: (e: unknown) => void
  onDelete: () => void
}) {
  const [label, setLabel] = useState('')
  const [expanded, setExpanded] = useState(false)
  const [busy, setBusy] = useState(false)
  const unit = c.unit || 'done'
  const add = async (e: FormEvent) => {
    e.preventDefault()
    if (busy) return
    setBusy(true)
    try {
      onChange(await api.incrementChallenge(c.id, { amount: 1, label: label.trim() || undefined }))
      setLabel('')
    } catch (err) { onFail(err) } finally { setBusy(false) }
  }
  const removeEntry = async (id: number) => {
    if (busy) return
    setBusy(true)
    try { onChange(await api.deleteChallengeEntry(id)) }
    catch (err) { onFail(err) } finally { setBusy(false) }
  }
  const recent = [...c.entries].reverse()
  if (compact) return <div className="section entry" id={`challenge-${c.id}`} data-zone="goals">
    <div className="label">Count</div>
    <div className="heading">
      <h2><button className="pd-heading-btn" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>{c.name}</button></h2>
        <b className="pd-counter">{`${fmtCount(c.total)} / ${fmtCount(c.target)}`}</b>
    </div>
    <Meter label={c.name} value={c.total} max={c.target} />
    <form onSubmit={e => void add(e)}>
      {expanded && <label className="sep">Name (optional)<input value={label} onChange={e => setLabel(e.target.value)} placeholder={unit === 'songs' ? 'Song title' : 'Note'} /></label>}
      <div className="space sep">
        <button className="subtle" disabled={busy} type="submit"><Ico name="plus" size={14} />Add one</button>
        <button className="quiet" type="button" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>Entries <Ico name="down" size={14} /></button>
      </div>
    </form>
    {expanded && <>
      <small>{fmtCount(c.total)} {unit}</small>
      {recent.map(e => <Info key={e.id} name={`${e.label || '+' + fmtCount(e.amount)} · ${fmtDate(e.date)}`} value={<button type="button" className="link" disabled={busy} onClick={() => void removeEntry(e.id)}>Remove</button>} />)}
      <div className="wrap">{linkedGoals?.map(g => <Link key={g.id} className="link" to={`/goals/${g.id}`}>{g.title}</Link>)}
        <button className="quiet" onClick={onDelete}>Delete challenge</button></div>
    </>}
  </div>
  return <Card className="ch-card">
    <div className="ch-head">
      <h3>{c.name}</h3>
      <Button size="sm" variant="quiet" icon="close" className="ch-danger" aria-label={`Delete ${c.name}`} onClick={onDelete} />
    </div>
    <div className="cg-headline">
      <span className="cg-big">{fmtCount(c.total)}<small>{unit}</small></span>
      <span className="cg-note">heading for {fmtCount(c.target)}</span>
    </div>
    <Progress value={c.total} max={c.target} label={`${c.name}: ${fmtCount(c.total)} of ${fmtCount(c.target)}`} />
    <form className="ch-add" onSubmit={e => void add(e)}>
      <label className="ui-sr-only" htmlFor={`cg-label-${c.id}`}>Name (optional)</label>
      <input id={`cg-label-${c.id}`} className="ch-input" placeholder={unit === 'songs' ? 'Song title (optional)' : 'Note (optional)'} value={label} onChange={e => setLabel(e.target.value)} />
      <Button size="sm" variant="primary" type="submit" disabled={busy}>Add</Button>
    </form>
    {recent.length > 0 && <details className="ch-entries">
      <summary>Entries <span>{recent.length}</span></summary>
      <ul>{recent.map(e => <li key={e.id}>
        <span>{e.label || `+${fmtCount(e.amount)}`}</span>
        <span className="ch-muted">{fmtDate(e.date)}</span>
        <Button size="sm" variant="quiet" icon="close" className="ch-danger" disabled={busy} aria-label={`Remove ${e.label || 'entry'}`}
          onClick={() => void removeEntry(e.id)} />
      </li>)}</ul>
    </details>}
    {linkedGoals && linkedGoals.length > 0 && <ul className="ch-linked-goals" aria-label="Linked goals">
      {linkedGoals.map(g => <li key={g.id}><Link to={`/goals/${g.id}`}>{g.title}</Link></li>)}
    </ul>}
  </Card>
}

type Kind = 'do' | 'avoid' | 'count'
const kinds = [{ value: 'do', label: 'Do it' }, { value: 'avoid', label: 'Avoid it' }, { value: 'count', label: 'Count' }] as const
const LENGTHS = [7, 14, 21, 30, 60, 90, 100]

function NewChallengeForm({ onSubmit, compact = false, saving = false }: { onSubmit: (input: ChallengeInput) => void; compact?: boolean; saving?: boolean }) {
  const [kind, setKind] = useState<Kind>(compact ? 'do' : 'avoid')
  const [name, setName] = useState('')
  const [days, setDays] = useState(30)
  const [target, setTarget] = useState(compact ? '10' : '100')
  const [unit, setUnit] = useState('')
  const count = kind === 'count'
  const goal = count ? parseInt(target, 10) || 0 : days
  const reward = count ? challengeXp([{ mode: 'Quantity', target: goal, isComplete: true }]) : challengeXp([{ mode: 'Daily', target: days, isComplete: true }])
  const submit = (e: FormEvent) => {
    e.preventDefault()
    if (!name.trim() || goal <= 0) return
    onSubmit(count
      ? { name: name.trim(), mode: 'Quantity', target: goal, unit: unit.trim() || null }
      : { name: name.trim(), mode: 'Daily', target: days, strict: true, kind: kind === 'avoid' ? 'avoid' : 'do' })
  }
  if (compact) return <>
    <div className="sep"><Choices options={kinds} current={kind} onChoose={setKind} label="Kind of challenge" /></div>
    <form className="stack sep" onSubmit={submit}>
      <label>Challenge<input value={name} onChange={e => setName(e.target.value)} required maxLength={80} /></label>
      <label>{count ? 'Target count' : 'Days'}
        <input type="number" min={1} max={count ? undefined : 3650} inputMode="numeric" required
          value={count ? target : days || ''} onChange={e => count ? setTarget(e.target.value) : setDays(Number(e.target.value))} />
      </label>
      {count && <label>Unit (optional)<input value={unit} onChange={e => setUnit(e.target.value)} placeholder="songs" /></label>}
      <button type="submit" className="primary block" disabled={saving}>{saving ? 'Saving…' : 'Create challenge'}</button>
    </form>
  </>
  return <form className="ch-form" onSubmit={submit}>
    <Tabs options={kinds} value={kind} onChange={setKind} label="Kind of challenge" />
    <p className="ch-muted">{kind === 'avoid'
      ? <>Every day counts as clean unless you tap <b>I slipped</b>. A slip restarts the chain, but your best run stays on record.</>
      : kind === 'do' ? 'Tick each day you do it. A missed day restarts the chain.' : 'Add to a running count toward a number.'}</p>
    <label className="ch-field"><span>Name</span>
      <input className="ch-input" value={name} onChange={e => setName(e.target.value)} required maxLength={80}
        placeholder={kind === 'avoid' ? 'e.g. No YouTube' : kind === 'do' ? 'e.g. 10 pull-ups a day' : 'e.g. Write 100 songs'} />
    </label>
    {count ? <div className="ch-two">
      <label className="ch-field"><span>Target</span>
        <input className="ch-input" type="number" min={1} inputMode="numeric" value={target} onChange={e => setTarget(e.target.value)} />
      </label>
      <label className="ch-field"><span>Unit (optional)</span>
        <input className="ch-input" value={unit} onChange={e => setUnit(e.target.value)} placeholder="songs" />
      </label>
    </div> : <div className="ch-field"><span>Length</span>
      <div className="cg-lengths" role="group" aria-label="Length">
        {LENGTHS.map(l => <button key={l} type="button" className="cg-length" aria-pressed={days === l} onClick={() => setDays(l)}>{l} days</button>)}
      </div>
    </div>}
    <p className="ch-muted">Finish it{count ? '' : ' unbroken'} for <span className="cg-reward">+{reward} XP</span>.</p>
    <Button type="submit" variant="primary" block disabled={!name.trim() || goal <= 0}>Start challenge</Button>
  </form>
}
