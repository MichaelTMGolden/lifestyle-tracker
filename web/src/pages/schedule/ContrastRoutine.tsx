import { Fragment, useState, type FormEvent } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { api, send, type ScheduleBlock, type ScheduleDay } from '../../api'
import { Ico } from '../../contrast/icons'
import { useToast } from '../../ui/hooks'
import '../plan/contrastPlan.css'

const weekdays = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']
const time = (minutes: number) => String(Math.floor(minutes / 60) % 24).padStart(2, '0') + ':' + String(minutes % 60).padStart(2, '0')
const toMinutes = (value: string) => Number(value.slice(0, 2)) * 60 + Number(value.slice(3))
const blockName = (block: ScheduleBlock) => block.restWeek ? 'Recovery time' : block.activity
type Props = {
  day: string; setDay: (day: string) => void; view: 'week' | 'day'; setView: (view: 'week' | 'day') => void
  week: ScheduleDay[] | null; error: string | null; busy: boolean; status: { revertOn: string | null }
  setSelected: (choice: { day: string; block: ScheduleBlock }) => void
  refresh: () => Promise<void>; saveNote: (id: number, text: string) => Promise<void>
  restoreDefault: () => Promise<void>; upload: () => void
}

export default function ContrastRoutine(p: Props) {
  const toast = useToast()
  const [params, setParams] = useSearchParams()
  const [working, setWorking] = useState(false)
  const [notes, setNotes] = useState<Record<number, string>>({})
  const now = new Date()
  const days = weekdays.map((name, i) => {
    const date = new Date(now.getFullYear(), now.getMonth(), now.getDate() - ((now.getDay() + 6) % 7) + i, 12)
    return {
      name, date, label: date.toLocaleDateString('en-GB', { weekday: 'short', day: 'numeric', month: 'short' }).replace(',', ''),
      blocks: p.week?.find(item => item.day === name)?.blocks ?? [],
    }
  })
  const current = days.find(day => day.name === p.day) ?? days[0]
  const target = params.get('block')
  if (target && p.week) {
    const sourceDay = days.find(day => day.blocks.some(block => block.id === Number(target)))
    const block = sourceDay?.blocks.find(item => item.id === Number(target))
    if (target !== 'new' && !block) return <p role="alert">This block is no longer available.</p>
    return <BlockEditor key={target} block={block} day={sourceDay?.name ?? current.name} refresh={p.refresh} setDay={p.setDay} revertOn={p.status.revertOn} />
  }

  const run = async (action: () => Promise<unknown>, message: string) => {
    if (working) return
    setWorking(true)
    try { await action(); toast.show({ message }) }
    catch (e) { toast.show({ message: e instanceof Error ? e.message : 'Could not save your routine.', tone: 'error' }) }
    finally { setWorking(false) }
  }
  const busy = working || p.busy
  const edit = (value: string) => { const next = new URLSearchParams(params); next.set('block', value); setParams(next) }
  const dayRows = <div data-zone={p.view === 'week' ? 'brief' : undefined}>
    <div className="heading section"><h2>{current.label}</h2><button className="link" onClick={() => edit('new')}><Ico name="plus" size={14} />Block</button></div>
    {!current.blocks.length && <div className="meta">No blocks on this day.</div>}
    {current.blocks.map(block => {
      const note = notes[block.id] ?? block.weekOverride ?? ''
      const details = () => p.setSelected({ day: current.name, block })
      const rest = !!block.restWeek || block.activity === 'Recovery time'
      return <div key={block.id} className="entry stack sep">
        <div className="space">
          <button type="button" className="left" onClick={details}><b>{blockName(block)}</b></button>
          <button className="link" onClick={() => rest ? details() : edit(String(block.id))}><Ico name="pen" size={14} />{rest ? 'Details' : 'Edit'}</button>
        </div>
        <div className="space"><span>{time(block.startMinutes)}{block.durationMinutes != null ? ' – ' + time(block.startMinutes + block.durationMinutes) : ' onward'}</span>
          <button className={block.ghostProtected ? 'subtle' : 'outline'} aria-pressed={!!block.ghostProtected} disabled={busy}
            onClick={() => rest ? details() : void run(async () => { await api.setGhostProtection(block.id, !block.ghostProtected); await p.refresh() }, 'Protection updated.')}>
            {block.ghostProtected ? <><Ico name="check" size={14} />Protected</> : 'Protect time'}
          </button>
        </div>
        <label>Note for this week<input value={note} onChange={e => setNotes({ ...notes, [block.id]: e.target.value })} /></label>
        <div className="wrap">
          <button className="link" disabled={busy} onClick={() => void run(() => p.saveNote(block.id, note), 'Note saved.')}>Save note</button>
          {(block.weekOverride || note) && <button className="quiet" disabled={busy} onClick={() => void run(async () => {
            await p.saveNote(block.id, '')
            setNotes(n => ({ ...n, [block.id]: '' }))
          }, 'Note cleared.')}>Clear</button>}
        </div>
      </div>
    })}
  </div>
  return <>
    <div className="heading"><h1>Routine</h1>
      <div className="pick" role="group" aria-label="Show">{(['day', 'week'] as const).map(view =>
        <button key={view} aria-pressed={p.view === view} onClick={() => p.setView(view)}>{view === 'day' ? 'Day' : 'Week'}</button>)}</div>
    </div>
    {p.error && <p role="alert">Couldn’t load your latest routine. <button className="link" onClick={() => void p.refresh()}>Retry</button></p>}
    {p.status.revertOn && <p>Temporary routine until {p.status.revertOn}. <button className="link" disabled={busy} onClick={() => void p.restoreDefault()}>Restore now</button></p>}
    {!p.week ? !p.error && <p role="status">Loading routine…</p> : p.view === 'week' ? <div className="cols sep routine-days">
      <div className="split" data-zone="plan">
        <div className="heading section"><h2><Ico name="cal" size={20} /><button className="plan-label" onClick={p.upload} disabled={busy} title="Upload timetable" aria-label="Weekly template, upload timetable">Weekly template</button></h2></div>
        {days.map(day => <button key={day.name} className="dest" aria-pressed={p.day === day.name} onClick={() => p.setDay(day.name)}>
          {p.day === day.name && <Ico name="cal" size={19} />}
          <span className="grow">{day.label}<small>{day.blocks.length ? day.blocks.map((block, i) =>
            <Fragment key={block.id}>{i !== 0 && <br />}{time(block.startMinutes) + ' · ' + blockName(block) + (block.ghostProtected ? ' · Protected' : '')}</Fragment>) : 'No blocks'}</small></span>
          <Ico name="right" />
        </button>)}
      </div>
      {dayRows}
    </div> : <div className="pageWidth">
      <div className="week plan-days sep">{days.map(day => <button key={day.name} aria-pressed={day.name === p.day} onClick={() => p.setDay(day.name)}>
        {day.name.slice(0, 3)}<b>{day.date.getDate()}</b></button>)}</div>
      {dayRows}
    </div>}
    {p.view === 'day' && <button className="quiet sep" disabled={busy} onClick={p.upload}><Ico name="plus" size={15} />Upload timetable</button>}
  </>
}

function BlockEditor({ block, day, refresh, setDay, revertOn }: Pick<Props, 'day' | 'refresh' | 'setDay'> & { block?: ScheduleBlock; revertOn: string | null }) {
  const navigate = useNavigate()
  const [initial] = useState(() => ({ block, day, revertOn }))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const start = initial.block?.startMinutes ?? 1080
  const end = initial.block ? initial.block.durationMinutes == null ? null : start + initial.block.durationMinutes : 1140
  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault()
    if (busy) return
    const form = new FormData(e.currentTarget)
    const value = (name: string) => String(form.get(name) || '')
    const from = toMinutes(value('from'))
    const until = value('until') ? toMinutes(value('until')) : null
    if (from === until) { setError('Choose a different end time.'); return }
    const slot = {
      activity: value('name').trim(), day: value('day'), startMinutes: from, ghostProtected: form.has('protected'),
      durationMinutes: until == null ? null : (until - from + 1440) % 1440,
    }
    const expected = initial.block && { ...initial.block, day: initial.day }
    setBusy(true)
    try {
      await send(block ? 'PUT' : 'POST', '/api/schedule/blocks' + (block ? '/' + block.id : ''), { slot, expected, revertOn: initial.revertOn })
      await refresh()
      setDay(slot.day)
      if (window.history.state?.idx > 0) navigate(-1)
      else navigate('/schedule', { replace: true })
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not save this block.') }
    finally { setBusy(false) }
  }
  return <div className="pageWidth plan-width">
    <div className="heading"><h1>{block ? 'Edit block' : 'New block'}</h1></div>
    {error && <p role="alert">{error}</p>}
    <form className="stack sep" onSubmit={submit}>
      <label>Name<input name="name" required maxLength={300} defaultValue={initial.block?.activity ?? ''} /></label>
      <label>Every<select name="day" defaultValue={initial.day}>{weekdays.map(name => <option key={name}>{name}</option>)}</select></label>
      <div className="pair">
        <label>Starts<input name="from" type="time" required defaultValue={time(start)} /></label>
        <label>Ends<input name="until" type="time" defaultValue={end == null ? '' : time(end)} /></label>
      </div>
      <label className="line"><input type="checkbox" name="protected" defaultChecked={initial.block?.ghostProtected} />Protect this time each week</label>
      <button type="submit" className="primary block" disabled={busy}>Save block</button>
    </form>
  </div>
}
