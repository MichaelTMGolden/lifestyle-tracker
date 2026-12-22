import { useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router-dom'
import type { TodayBundle } from '../../api'
import { dateKey } from '../../dailyPlanning'
import { addMinutes, QUEUED } from '../../offline/habitSync'
import { openQuestionsApi, openQuestionsKey, type FlagFeedbackKind } from '../../openQuestions'
import { useTodayBundle, useTodayWrites } from '../../todayData'
import { Button, Icon, ListRow, SectionHead, Sheet, Skeleton } from '../../ui'
import { useToast } from '../../ui/hooks'
import { useWorkBrief } from '../work/useWorkBrief'
import { useDayPlan, type DayItem, type DayPlan, type PlanEvent } from './useDayPlan'
import { LogTimeSheet } from './parts'
import { BacklogStart } from './BacklogStart'
import { alternatives } from './dayLayout'
import './planner.css'

type Props = { plan: DayPlan; data: TodayBundle }
const fullPath = '/tasks?view=day-plan'
const clock = (iso: string) => new Date(iso).toLocaleTimeString('en-IE', { hour: '2-digit', minute: '2-digit', hour12: false })
const display = (x: DayItem) => x.kind === 'habit' && x.tracksTime && /^(guitar|piano|singing|violin|bass|drums)$/i.test(x.title)
  ? `Practise ${x.title.toLocaleLowerCase()}` : x.title
const label = (x: DayItem) => x.kind === 'backlog' ? `Give it ${x.minutes} min` :
  x.kind === 'habit' && x.tracksTime ? 'Start focus' :
  x.kind === 'brief' || x.kind === 'open_question' ? 'View request' : 'Mark done'

function Primary({ plan, item }: { plan: DayPlan; item: DayItem }) {
  const timed = item.kind === 'habit' && item.tracksTime
  if (!item.fits) return <Button variant="primary" onClick={() => plan.show({ id: item.id })}>See details</Button>
  return <Button variant="primary" icon={timed ? 'play' : undefined} disabled={plan.busy || plan.pending.includes(item.sourceId)}
    onClick={() => item.kind === 'backlog' ? plan.show({ starter: item.id }) :
      timed ? plan.begin(item) : (item.kind === 'brief' || item.kind === 'open_question') ? plan.show({ id: item.id }) : plan.complete(item)}>
    {label(item)}
  </Button>
}

function LoadPlan({ plan }: { plan: DayPlan }) {
  return plan.error ? <p className="td-error" role="alert">Couldn’t load your plan.
    <Button size="sm" variant="quiet" onClick={() => void plan.retry()}>Retry</Button></p> : <Skeleton height={150} radius={18} />
}

export function AdaptiveFocus({ plan }: Props) {
  const p = plan.data
  if (!p) return <LoadPlan plan={plan} />
  const item = p.current
  if (item) return <section className={`ct-lead${/guitar/i.test(item.title) && item.kind === 'habit' ? ' ct-guitar' : ''}`}>
    <div className="ct-kicker"><Icon name="ghost" size={19} />
      Ghostie suggests · {item.minutes} min
      <button className="dp-why" aria-label="Why this suggestion?" onClick={() => plan.show({ id: item.id })}><Icon name="why" size={17} /></button>
    </div>
    <h2>{display(item)}</h2>
    {item.kind === 'habit' && item.goalId &&
      <Link to={`/goals/${item.goalId}`} className="ct-goal">{item.detail}</Link>}
    {(item.kind === 'backlog' || item.kind === 'open_question' || item.urgent) && <small className="dp-origin">{item.detail}</small>}
    <p>{item.reason}</p>
    {!item.fits && <small className="dp-origin">{p.activeTimer ? 'After your focus session' :
      p.busyUntil ? 'After your call' : 'For your next free stretch'}</small>}
    {item.checkIn && <button className="dp-link dp-question" onClick={() => plan.show({ id: item.id })}>
      Still worth doing? Adjust this suggestion
    </button>}
    <div className="ct-buttons"><Primary plan={plan} item={item} />
      <Button variant="quiet" onClick={() => plan.show('swap')}>Something else</Button>
      {!item.pinned && !item.urgent && <Button variant="quiet" disabled={plan.busy} aria-label="Snooze for today"
        onClick={() => plan.command('defer', item.id)}>Snooze</Button>}
    </div>
  </section>

  const busy = p.busyUntil && Date.parse(p.busyUntil) > plan.asOf
  const light = p.lightDayMode || p.lighter
  const title = light || p.gentle ? 'Take it easy' : p.short ? 'Nothing short on your list' : 'Room for a break'
  const description = light ? 'Optional activities are set aside. Your appointments and pins stay in place.'
    : p.short ? 'Remove the 10-minute limit to see longer ideas.'
    : 'A walk or a few pages of a book could be a good way to unwind.'
  return <section className="ct-lead">
    <div className="ct-kicker"><Icon name="ghost" size={19} />Ghostie suggests</div>
    <h2>{title}</h2><p>{description}</p>
    <div className="ct-buttons">
      {busy ? <Button variant="primary" onClick={() => plan.command('free')}>Call ended</Button>
        : p.lighter && !p.lightDayMode ? <Button variant="primary" onClick={() => plan.command('usual')}>Resume usual day</Button>
        : p.short ? <Button onClick={() => plan.command('unlimit')}>Show longer ideas</Button>
        : <Button onClick={() => plan.show('adjust')}>Adjust suggestions</Button>}
      <Link to="/focus" className="ui-btn ui-btn--quiet">Choose habit</Link>
    </div>
  </section>
}

function Row({ x, plan, now = false, aside = false }: { x: DayItem; plan: DayPlan; now?: boolean; aside?: boolean }) {
  const timed = x.kind === 'habit' && x.tracksTime
  const busy = plan.busy || plan.pending.includes(x.sourceId)
  return <div className="dp-row">
    <button className={timed ? 'dp-log' : 'dp-check'} aria-label={timed ? `Log ${x.title} minutes` : `Mark ${x.title} done`}
      disabled={busy} onClick={() => plan.complete(x)}>{timed ? <Icon name="plus" size={16}/> : <span/>}</button>
    <button className="dp-name" onClick={() => plan.show({ id: x.id })}>
      <strong>{x.title}</strong><small>{aside ? x.pauseUntil
        ? `Paused until ${new Date(x.pauseUntil + 'T12:00:00').toLocaleDateString('en-IE', { day: 'numeric', month: 'short' })}` : 'Set aside'
        : x.pinned ? 'Pinned' : x.urgent ? x.detail : x.kind === 'backlog' ? 'Long-term to-do' :
          now ? 'Suggested next' : x.kind === 'habit' ? (x.goalId ? 'Goal' : 'Habit') :
          (x.kind === 'brief' || x.kind === 'open_question') ? 'You owe' :
            x.kind === 'promise' ? 'Promise' : 'To-do'} · {x.minutes} min</small>
    </button>
    {aside && !plan.data?.lighter && !plan.data?.lightDayMode
      ? <Button size="sm" variant="quiet" disabled={busy} onClick={() => plan.command('restore', x.id)}>Restore</Button>
      : <button className="dp-pin" disabled={busy} aria-pressed={x.pinned} aria-label={`${x.pinned ? 'Unpin' : 'Pin'} ${x.title}`}
          onClick={() => plan.command(x.pinned ? 'unpin' : 'pin', x.id)}><Icon name="pin" size={17} /></button>}
  </div>
}

function AddLine({ onAdd, full, count }: { onAdd: (title: string) => void; full: boolean; count: number }) {
  const [text, setText] = useState('')
  return <form className="dp-add" onSubmit={e => {
    e.preventDefault()
    if (!text.trim()) return
    onAdd(text.trim())
    setText('')
  }}>
    <Icon name="plus" size={17} />
    <input required value={text} onChange={e => setText(e.target.value)} aria-label="Add to today" placeholder="Add to today…" maxLength={180} />
    {text.trim() ? <Button size="sm" variant="quiet" type="submit">Add</Button> :
      !full && <Link to={fullPath}>Full plan{count > 0 ? ` +${count}` : ''}</Link>}
  </form>
}

export function AdaptiveList({ plan, data, onAdd, full = false }: Props & { onAdd: (title: string) => void; full?: boolean }) {
  const p = plan.data
  const rows = p ? full ? p.later : alternatives(p.later, p.current) : []
  const state = p?.busyUntil ? 'In a call' : p?.lightDayMode || p?.lighter ? 'Light day' : p?.short ? '10 min free' : 'Adjust'
  return <section aria-label="Today’s plan" className="dp-list">
    <SectionHead title={full ? 'Today’s suggestions' : 'Other ideas'} aside={<Button className="dp-adjust" size="sm" icon="settings" variant="quiet"
      disabled={!p || plan.busy} aria-label="Adjust today’s plan" onClick={() => plan.show('adjust')}>{plan.generating ? 'Planning…' : state}</Button>} />
    {p && full && <p className="td-hint">{p.generatedAt ? `AI plan · ${clock(p.generatedAt)}` : 'Dashboard priorities'} · {p.later.filter(x => x.pinned).length + (p.current?.pinned ? 1 : 0)} pinned</p>}
    <div className="dp-card">
      {!p && <LoadPlan plan={plan} />}
      {full && p?.current && <Row plan={plan} x={p.current} now />}
      {rows.map(x => <Row key={x.id} plan={plan} x={x} />)}
      {p && !rows.length && !(full && p.current) && <p className="dp-empty">{p.aside.length ? 'Optional items are set aside in Plan.' : 'Nothing else lined up.'}</p>}
      <AddLine onAdd={onAdd} full={full} count={(p?.later.length ?? 0) - rows.length} />
    </div>
    {p?.gentle && p.current && !p.lighter && !p.lightDayMode && <button className="dp-link dp-rest" disabled={plan.busy}
      onClick={() => plan.show('adjust')}>Take it easy today? See lighter options</button>}
    {p && plan.error && <p role="status" className="td-hint">Showing your last plan. <button className="dp-link" onClick={() => void plan.retry()}>Retry</button></p>}
    {full && p && p.aside.length > 0 && <><SectionHead title="Set aside" /><div className="dp-card">
      {p.aside.map(x => <Row key={x.id} plan={plan} x={x} aside />)}
    </div></>}
    <PlanSheets data={data} plan={plan} />
  </section>
}

const sourceName = (e: PlanEvent) => e.source === 'protected' ? 'Protected' : e.source === 'work' ? 'Work' : 'Personal'

export function PlanCalendar({ plan, data }: Props) {
  const events = plan.data?.events ?? data.schedule.events.filter(e => !e.allDay && Date.parse(e.endsAt) > plan.asOf)
    .map(e => ({ ...e, source: 'personal' }))
  return <section aria-label="Calendar">
    <SectionHead title="On the calendar" aside={<Link to="/tasks?view=today">Plan</Link>} />
    {plan.data?.calendarNotice && <p className="td-hint" role="status">{plan.data.calendarNotice}</p>}
    {events.length ? <div className="dp-card dp-events">
      {events.slice(0, 6).map((e, i) => <button className="dp-event" key={i} onClick={() => plan.show({ event: e })}>
        <time>{Date.parse(e.startsAt) <= plan.asOf ? 'Now' : clock(e.startsAt)}</time>
        <span>{e.title}</span><small>{sourceName(e)}</small></button>)}
      {events.length > 6 && <Link to="/tasks?view=today" className="dp-link">View calendar</Link>}
    </div> : <p className="td-hint">{plan.isPending ? 'Checking your calendar…' : 'No upcoming appointments to show.'}</p>}
  </section>
}

export function PlanSheets({ plan, data }: Props) {
  const toast = useToast()
  const qc = useQueryClient()
  const p = plan.data
  const panel = plan.panel
  const close = () => plan.show(null)
  if (!panel) return null
  if (typeof panel === 'object' && 'event' in panel) {
    const e = panel.event
    return <Sheet open onClose={close} title={e.title} labelledBy="dp-event">
      <p>{sourceName(e)} · {clock(e.startsAt)}{Date.parse(e.endsAt) > Date.parse(e.startsAt)
        ? ` – ${clock(e.endsAt)}` : ' · End time unknown'}</p>
      <p className="td-hint">Your plan keeps this time free.</p>
    </Sheet>
  }
  if (!p) return null
  const all = [...(p.current ? [p.current] : []), ...p.later, ...p.aside]
  if (typeof panel === 'object' && 'log' in panel) {
    const candidate = all.find(x => x.kind === 'habit' && Number(x.sourceId) === panel.log)
    if (!candidate) return null
    return <LogTimeSheet initialHabit={panel.log} habits={data.habits} onClose={close}
      onLog={async (habit, minutes) => {
        if (await addMinutes(habit, dateKey(), minutes) === QUEUED) {
          toast.show({ message: 'Saved on this device. Your plan will update after sync.' })
        } else {
          toast.show({ message: `${habit.name} · ${minutes} min logged` })
          await plan.refresh()
        }
      }}
      onStart={h => {
        const match = all.find(x => x.kind === 'habit' && Number(x.sourceId) === h.id)
        if (match?.fits && !p.aside.includes(match)) plan.begin(match)
        else toast.show({ message: 'This isn’t in your current window. Choose it on Focus to start manually.' })
      }} />
  }
  if (panel === 'adjust') {
    const canLighten = !p.lightDayMode
    return <Sheet open onClose={close} title="Adjust today’s plan" labelledBy="dp-adjust">
      <div className="dp-sheet">
        <p className="td-hint">{p.generatedAt ? `AI plan from ${clock(p.generatedAt)} · Adjusts as you go.` :
          p.lastAttempt ? 'AI was unavailable. Using dashboard priorities.' : 'The AI plan runs with the 8 am Dublin brief.'}</p>
        {!p.busyUntil && !p.activeTimer && <ListRow icon="schedule" title={p.short ? 'Use my available time' : 'I only have 10 minutes'}
          meta={p.short ? 'Remove the limit.' : 'Choose something short for this gap.'}
          onClick={() => plan.command(p.short ? 'unlimit' : 'short')} />}
        <ListRow icon="chat" title={p.busyUntil ? 'The call is over' : 'A call just came in'}
          meta={p.busyUntil ? `Time held until ${clock(p.busyUntil)}.` : 'Keep the next idea ready while you’re busy for up to 30 minutes.'}
          onClick={() => plan.command(p.busyUntil ? 'free' : 'call')} />
        {canLighten ? <ListRow icon="health" title={p.lighter ? 'Resume my usual day' : 'Take it easy today'}
          meta={p.lighter ? 'Bring back optional activities.' : 'Keep deadlines, pins and appointments.'}
          onClick={() => plan.command(p.lighter ? 'usual' : 'light')} />
          : <p className="td-hint">Your saved lighter schedule is active. The planner respects those changes.</p>}
        <ListRow icon="refresh" title="Replan with AI" meta="Ask AI to prioritise what’s left. Keep my pins and calendar."
          onClick={() => plan.command('replan')} />
        <p className="td-hint">Adjustments only affect today’s suggestions. Your deadlines and calendar stay as they are.</p>
      </div>
    </Sheet>
  }
  if (panel === 'swap') {
    const choices = p.later.filter(x => !p.short || x.minutes <= 10)
    return <Sheet open onClose={close} title="Something else" labelledBy="dp-swap">
      <div className="dp-sheet">
        <p className="td-hint">{choices.length ? 'Choose what you’d like to do next, whenever you’re ready.' : 'No other suggestions. You can still choose a habit.'}</p>
        {choices.map(x => <ListRow key={x.id} title={x.title} meta={`${x.minutes} min · ${x.detail}`}
          icon={x.kind === 'habit' ? 'focus' : 'check'} onClick={() => plan.command('choose', x.id)} />)}
        {p.current && !p.current.pinned && !p.current.urgent && <ListRow icon="undo" title="Set this suggestion aside"
          meta="You can restore it in Plan." onClick={() => plan.command('defer', p.current?.id)} />}
        <ListRow icon="settings" title="Adjust today’s plan" onClick={() => plan.show('adjust')} />
        <Link className="dp-link" to="/focus">Choose another habit</Link>
      </div>
    </Sheet>
  }
  if ('starter' in panel) {
    const starter = panel.starter
    const item = all.find(candidate => candidate.id === starter && candidate.kind === 'backlog')
    return item ? <BacklogStart key={item.id} item={item} onClose={close} onDone={() => plan.complete(item)} />
      : <Sheet open onClose={close} title="Suggestions updated" labelledBy="dp-updated"><p>This to-do has changed. Check Plan before continuing.</p></Sheet>
  }
  const x = all.find(item => item.id === panel.id)
  if (!x) return <Sheet open onClose={close} title="Plan updated" labelledBy="dp-updated"><p>This item has left today’s plan.</p></Sheet>
  const aside = p.aside.includes(x)
  const current = x.id === p.current?.id
  const related = [plan.brief?.first, ...(plan.brief?.owe ?? [])].find(b => b?.key === x.sourceId)
  return <Sheet open onClose={close} title={current ? 'Why this suggestion?' : 'Plan details'} labelledBy="dp-reason">
    <div className="dp-sheet">
      <div className="dp-explain"><strong>{x.title} · {x.minutes} min</strong>
        <span>{x.detail}</span>
        <p>{x.reason}</p>
        <small>{x.ai ? 'AI plan' : 'Dashboard priorities'}{x.pinned && ' · Pinned'}{x.urgent && ' · Due'}
          {p.short && ' · 10-minute limit'}</small>
      </div>
      {p.calendarNotice && <p className="td-hint">{p.calendarNotice}</p>}
      {x.kind === 'open_question' && x.sourceUrl && /^https:\/\//i.test(x.sourceUrl) &&
        <a href={x.sourceUrl} target="_blank" rel="noopener noreferrer" className="dp-link">Open message ↗</a>}
      {x.kind === 'brief' && related?.sources.filter(s => /^https:\/\//i.test(s.url)).slice(0, 3).map((s, i) =>
        <a key={i} href={s.url} target="_blank" rel="noopener noreferrer" className="dp-link">{s.label}</a>)}
      {x.goalId && <Link className="dp-link" to={`/goals/${x.goalId}`}>View goal</Link>}
      {(x.kind === 'brief' || x.kind === 'promise' || x.kind === 'open_question') && <Link className="dp-link" to="/brief">View daily brief</Link>}
      {!x.fits && !aside && <p className="td-hint">Save this idea for when you have {x.minutes} minutes free.</p>}
      {x.checkIn && !aside && <div className="dp-checkin">
        <b>Still worth doing?</b>
        <p>You’ve snoozed this on a couple of days. Keep it in the mix or take a week off.</p>
        <Button size="sm" onClick={() => plan.command('restore', x.id)}>Keep suggesting</Button>
        <Button size="sm" variant="quiet" onClick={() => plan.command('pause', x.id)}>Pause for a week</Button>
      </div>}
      {x.fits && !aside && (x.kind === 'backlog' || x.kind === 'habit' && x.tracksTime) &&
        <Primary plan={plan} item={x} />}
      {!current && !aside && (!p.short || x.minutes <= 10) &&
        <Button onClick={() => plan.command('choose', x.id)}>Pick this next</Button>}
      <ListRow icon={x.tracksTime ? 'plus' : 'check'} title={x.tracksTime ? 'Log minutes' :
        (x.kind === 'brief' || x.kind === 'open_question') ? 'Mark handled' :
        x.kind === 'backlog' ? 'Mark whole to-do done' : 'Mark done'} onClick={() => plan.complete(x)} />
      {x.kind === 'open_question' && (
        <>
          <ListRow
            icon="chat"
            title="Answered elsewhere (Slack / Email / Call)"
            meta="Closes this request and logs cross-channel reply."
            onClick={() => {
              close()
              void openQuestionsApi.flag(Number(x.sourceId), { kind: 'answered_elsewhere' as FlagFeedbackKind, resolutionChannel: 'Slack / another channel' })
                .then(async () => {
                  toast.show({ message: 'Marked answered on another channel.' })
                  await qc.invalidateQueries({ queryKey: openQuestionsKey })
                  await plan.refresh()
                })
            }}
          />
          <ListRow
            icon="close"
            title="Flag false positive (Not directed at me / FYI)"
            meta="Teaches the AI Judge without muting important asks."
            onClick={() => {
              close()
              void openQuestionsApi.flag(Number(x.sourceId), { kind: 'not_for_me' as FlagFeedbackKind })
                .then(async () => {
                  toast.show({ message: 'Flagged false positive for AI learning.' })
                  await qc.invalidateQueries({ queryKey: openQuestionsKey })
                  await plan.refresh()
                })
            }}
          />
        </>
      )}
      <ListRow icon="pin" title={x.pinned ? 'Unpin from today' : 'Pin to today'}
        meta={x.pinned ? 'Allow this to move again.' : 'Keep it on the plan even on a lighter day.'}
        onClick={() => plan.command(x.pinned ? 'unpin' : 'pin', x.id)} />
      {!x.pinned && !x.urgent && !(aside && (p.lighter || p.lightDayMode)) &&
        <ListRow icon="undo" title={aside ? 'Restore to today' : 'Snooze for today'}
          meta={aside ? undefined : 'Keep it in Plan for later.'} onClick={() => plan.command(aside ? 'restore' : 'defer', x.id)} />}
    </div>
  </Sheet>
}

export function FullDayPlan() {
  const bundle = useTodayBundle()
  const brief = useWorkBrief()
  const plan = useDayPlan(bundle.data, brief.data)
  const writes = useTodayWrites()
  const toast = useToast()
  return <div className="dp-full">
    <div className="dp-links"><Link to="/">Today</Link><Link to="/tasks">Manage tasks</Link></div>
    <h1>Plan</h1>
    {bundle.data ? <>
      <AdaptiveList full plan={plan} data={bundle.data} onAdd={title => {
        void writes.addDaily(title).catch(() => toast.show({ message: 'Couldn’t add task.', tone: 'error' }))
      }} />
      <PlanCalendar plan={plan} data={bundle.data} />
      <Link to="/tasks?view=today" className="dp-link">All tasks and completed items</Link>
    </> : bundle.error ? <Button onClick={() => void bundle.refetch()}>Retry</Button> : <Skeleton height={160} />}
  </div>
}
