import { useState } from 'react'
import { Link } from 'react-router-dom'
import { Ico } from '../../contrast/icons'
import { useTodayBundle, useTodayWrites } from '../../todayData'
import { useWorkBrief } from '../work/useWorkBrief'
import { PlanSheets } from '../today/AdaptivePlan'
import { useDayPlan } from '../today/useDayPlan'

const clock = (iso: string) => new Date(iso).toLocaleTimeString('en-IE', { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })

export default function FlexiblePlan() {
  const bundle = useTodayBundle()
  const brief = useWorkBrief()
  const plan = useDayPlan(bundle.data, brief.data)
  const writes = useTodayWrites()
  const [draft, setDraft] = useState('')
  const [pending, setPending] = useState(false)
  const [options, setOptions] = useState(false)
  const [error, setError] = useState('')
  const p = plan.data
  const suggestions = p?.current ? [p.current, ...p.later] : p?.later ?? []
  const events = p?.events ?? bundle.data?.schedule.events.filter(e => !e.allDay && Date.parse(e.endsAt) > plan.asOf)
    .map(e => ({ ...e, source: 'personal' })) ?? []
  return <>
    <div className="heading"><h1>Today’s flexible plan</h1></div>
    {(bundle.error || plan.error) && <p role="alert">{p ? 'Showing your last plan.' : 'Couldn’t load your plan.'} <button className="link" onClick={() => bundle.error ? void bundle.refetch() : void plan.retry()}>Retry</button></p>}
    <div className="heading section"><h2><button className="plan-label" aria-expanded={options} title="Adjust suggestions, replan and add tasks" onClick={() => setOptions(!options)}>Today’s suggestions</button></h2></div>
    {p && options && <div className="wrap">
      <button className="link" disabled={plan.busy} onClick={() => plan.show('adjust')}>{plan.generating ? 'Planning…' :
        p.busyUntil ? 'In a call' : p.lightDayMode || p.lighter ? 'Light day' : p.short ? '10 minutes free' : 'Adjust today’s plan'}</button>
      <button className="quiet" disabled={plan.busy} onClick={() => plan.show('swap')}>Something else</button>
      <Link to="/tasks" className="link">Manage tasks</Link>
    </div>}
    {p && options && <form className="line sep" onSubmit={async e => {
      e.preventDefault()
      const title = draft.trim()
      if (!title || pending) return
      setPending(true)
      setError('')
      try { await writes.addDaily(title); setDraft(text => text.trim() === title ? '' : text) }
      catch { setError('Couldn’t add task. Try again.') }
      finally { setPending(false) }
    }}>
      <input value={draft} onChange={e => setDraft(e.target.value)} placeholder="Add to today…" aria-label="Add to today" maxLength={180} />
      {draft.trim() && <button type="submit" className="link" disabled={pending}>Add</button>}
    </form>}
    {error && <p role="alert">{error}</p>}
    {!p && !bundle.error && !plan.error && <p role="status">Loading suggestions…</p>}
    {p && !suggestions.length && <div className="meta">No more suggestions.</div>}
    {suggestions.map(item => {
      const busy = plan.busy || plan.pending.includes(item.sourceId)
      const details = () => plan.show({ id: item.id })
      const focus = item.kind === 'habit' && item.tracksTime && item.fits
      return <div key={item.id} className="rule row">
        <div className="space">
          <button type="button" className="grow left plan-label" onClick={details}><b>{item.title}</b></button>
          <button type="button" className="link" disabled={busy} onClick={focus ? () => plan.begin(item) : details}>
            {focus ? <><Ico name="play" size={12} />Focus</> : 'Details'}
          </button>
        </div>
        <div className="wrap">
          <button className="quiet" aria-pressed={item.pinned} disabled={busy} onClick={() => plan.command(item.pinned ? 'unpin' : 'pin', item.id)}>
            <Ico name="pin" size={14} />{item.pinned ? 'Unpin' : 'Pin'}
          </button>
          {!item.pinned && !item.urgent && <button className="quiet" disabled={busy} onClick={() => plan.command('defer', item.id)}>Set aside</button>}
        </div>
      </div>
    })}
    {p && p.aside.length > 0 && <>
      <div className="heading section"><h2>Set aside</h2></div>
      {p.aside.map(item => <div key={item.id} className="rule line">
        <button className="text grow" onClick={() => plan.show({ id: item.id })}>{item.title}<small>{item.pauseUntil ? 'Paused until ' + item.pauseUntil : item.detail}</small></button>
        {!(p.lighter || p.lightDayMode) && <button className="link" disabled={plan.busy} onClick={() => plan.command('restore', item.id)}>Restore</button>}
      </div>)}
    </>}
    <div className="heading section"><h2>On the calendar</h2></div>
    {p?.calendarNotice && <p className="meta" role="status">{p.calendarNotice}</p>}
    {events.map((event, index) => <button key={event.startsAt + index} className="calendar left" onClick={() => plan.show({ event })}>
      <Ico name="cal" size={15} /><b>{clock(event.startsAt)}</b> {event.title} · until {clock(event.endsAt)}
    </button>)}
    {bundle.data && <PlanSheets data={bundle.data} plan={plan} />}
  </>
}
