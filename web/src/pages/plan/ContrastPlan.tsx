import { useState, type FormEvent } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { api, send, type CalendarEvent, type DailyTodo, type Todo } from '../../api'
import { dailyPlanning, nextDateKey } from '../../dailyPlanning'
import { CarryForwardPanel, type PlanningAction } from '../../components/DailyPlanning'
import { DragGrip, Reorderable, type DragHandleProps } from '../../components/Reorderable'
import { Ico } from '../../contrast/icons'
import { dayLabel, dayNumber, TASK_DRAG_TYPE } from './days'
import { TaskRow, type Swipe } from './parts'
import TaskEditor from './TaskEditor'
import './contrastPlan.css'

type PlanProps = {
  today: string; selected: string; query: string; days: string[]; counts: Record<string, number>
  scope: 'all' | 'work' | 'personal'
  setParam: (name: string, value: string | null) => void; selectDay: (day: string) => void
  onAction: PlanningAction; busy: boolean; loading: boolean; loadError: Error | null; resync: () => Promise<unknown>
  all: Todo[]; planned: Todo[]; slipped: Todo[]; inbox: Todo[]; done: Todo[]; later: Todo[]
  pending: DailyTodo[]; quickItems: DailyTodo[]; dayEvents: CalendarEvent[]
  quickText: string; setQuickText: (text: string) => void; addQuick: (e: FormEvent) => Promise<void>
  reorderInbox: (ids: number[]) => Promise<void>; reorderQuick: (ids: number[]) => Promise<void>
  plan: (task: Todo, date: string) => Promise<void>; toggle: (task: Todo) => Promise<void>; daySwipe: (task: Todo) => Swipe
}

export function Appointment({ event }: { event: Pick<CalendarEvent, 'title' | 'startsAt' | 'endsAt'> & Partial<Pick<CalendarEvent, 'allDay' | 'location'>> }) {
  const format = (iso: string) => new Date(iso).toLocaleTimeString('en-IE', { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
  return <div className="calendar"><Ico name="cal" size={15} /><b>{event.allDay ? 'All day' : format(event.startsAt)}</b>
    <span>{event.title}{!event.allDay && ' · until ' + format(event.endsAt)}{event.location && ' · ' + event.location}</span></div>
}

export default function ContrastPlan(p: PlanProps) {
  const [params] = useSearchParams()
  const navigate = useNavigate()
  const [showDone, setShowDone] = useState(false)
  const [addingQuick, setAddingQuick] = useState(false)
  const [over, setOver] = useState<string>()
  const go = (key: string, value: string) => {
    const next = new URLSearchParams(params)
    next.set(key, value)
    navigate({ search: next.toString() })
  }
  const editingId = params.get('edit')
  if (params.get('new') === '1' || editingId) {
    const task = editingId ? p.all.find(t => t.id === Number(editingId)) : undefined
    if (editingId && !task) return p.loading ? <p role="status">Loading task…</p> :
      <p role="alert">Task unavailable. <button className="link" onClick={() => void p.resync()}>Retry</button></p>
    return <TaskEditor key={(task?.id ?? 'new') + ':' + (params.get('retryDay') ?? '')} task={task} days={p.days} selected={p.selected}
      busy={p.busy} scope={p.scope} onAction={p.onAction} />
  }

  function row(task: Todo, kind: 'inbox' | 'planned' | 'done' | 'later', handle?: DragHandleProps) {
    const next = kind === 'inbox' ? p.selected : kind === 'planned' ? p.days[p.days.indexOf(p.selected) + 1] : null
    const swipe = kind === 'planned' ? p.daySwipe(task) : kind === 'inbox' ? {
      right: { label: 'Today', run: () => void p.plan(task, p.today) },
      left: { label: 'Tomorrow', run: () => void p.plan(task, nextDateKey()) },
    } : undefined
    const open = () => go('edit', String(task.id))
    return <TaskRow key={task.id} task={task} busy={p.busy} swipe={swipe} handle={handle} draggable={kind === 'inbox'}
      onToggle={() => void p.toggle(task)} onOpen={open}
      contrastAction={!task.completedAt && <button className="link" disabled={p.busy} onClick={() => next ? void p.plan(task, next) : open()}>
        {next ? dayLabel(next).short : kind === 'later' ? dayLabel(task.plannedFor!).long : 'Edit'}
      </button>} />
  }
  function quickRow(t: DailyTodo, handle?: DragHandleProps) {
    return <div key={t.id} className={'line task rule' + (t.done ? ' done' : '')}>
      {handle && !p.busy && <DragGrip {...handle} />}
      <button className="tick" role="checkbox" aria-label={t.title} aria-checked={t.done} disabled={p.busy}
        onClick={() => void p.onAction(() => send('POST', `/api/daily-todos/${t.id}/toggle?done=${!t.done}`), t.done ? 'To-do reopened.' : 'To-do done.')}>
        <span>{t.done && <Ico name="check" size={15} />}</span>
      </button>
      <span className="grow text">{t.title}</span>
      {!t.done && p.selected !== p.today && <button className="link" disabled={p.busy}
        onClick={() => void p.onAction(() => dailyPlanning.carry(t.id, p.today), 'Moved to today.')}>Today</button>}
      {!t.done && <button className="quiet" disabled={p.busy} aria-label={'Remove ' + t.title}
        onClick={() => void p.onAction(() => api.deleteDailyTodo(t.id), 'To-do removed.')}><Ico name="cross" size={14} /></button>}
    </div>
  }
  const quickOpen = p.quickItems.filter(item => !item.done)
  const quickDone = p.quickItems.filter(item => item.done)
  return <>
    <div className="heading"><h1>Plan</h1><button className="outline" onClick={() => go('new', '1')}><Ico name="plus" size={15} />New task</button></div>
    <div className="stack sep">
      <div className="pick" role="group" aria-label="Task scope">
        {(['all', 'personal', 'work'] as const).map(s => <button key={s} aria-pressed={p.scope === s}
          onClick={() => p.setParam('scope', s === 'all' ? null : s)}>{s[0].toUpperCase() + s.slice(1)}</button>)}
      </div>
      <div className="week plan-days" role="group" aria-label="Days">
        {p.days.map(day => <button key={day} aria-pressed={p.selected === day} className={over === day ? 'drop-target' : ''}
          aria-label={dayLabel(day).long + ', ' + p.counts[day] + ' items'} onClick={() => p.selectDay(day)}
          onDragOver={e => { if (e.dataTransfer.types.includes(TASK_DRAG_TYPE)) { e.preventDefault(); setOver(day) } }}
          onDragLeave={() => setOver(undefined)} onDrop={e => {
            e.preventDefault()
            setOver(undefined)
            const item = p.all.find(t => t.id === Number(e.dataTransfer.getData(TASK_DRAG_TYPE)))
            if (item && !item.completedAt) void p.plan(item, day)
          }}>
          {new Date(day + 'T12:00:00').toLocaleDateString('en-IE', { weekday: 'short' })}<b>{dayNumber(day)}</b>
        </button>)}
      </div>
    </div>
    {p.loadError && <p role="alert">Couldn't load everything. {p.loadError.message} <button className="link" onClick={() => void p.resync()}>Retry</button></p>}
    <div className="cols paneGrid sep">
      <section data-zone="plan" aria-label={dayLabel(p.selected).long}>
        <div className="heading section"><h2><Ico name="cal" size={20} />{dayLabel(p.selected).short}</h2>
          {p.selected === p.today && <button className="link" onClick={() => go('view', 'day-plan')}>Flexible plan <Ico name="arrow" size={14} /></button>}
        </div>
        {p.dayEvents.map(e => <Appointment key={e.id} event={e} />)}
        {p.planned.map(task => row(task, 'planned'))}
        {p.loading ? <p role="status">Loading tasks…</p> : !p.loadError && !p.planned.length && !p.quickItems.length && <div className="meta">No planned tasks.</div>}
        {quickOpen.length > 0 && <Reorderable items={quickOpen} getId={t => t.id}
          onReorder={ids => void p.reorderQuick([...ids, ...quickDone.map(t => t.id)])}
          renderRow={(t, handle) => quickRow(t, quickOpen.length > 1 ? handle : undefined)} />}
        {quickDone.map(t => quickRow(t))}
        {addingQuick || p.quickText ? <form className="line sep" onSubmit={p.addQuick}>
          <input autoFocus aria-label="Quick to-do" placeholder="Quick to-do" value={p.quickText} onChange={e => p.setQuickText(e.target.value)} />
          <button type="submit" className="link" disabled={p.busy || !p.quickText.trim()}>Add</button>
          <button type="button" className="quiet" onClick={() => { p.setQuickText(''); setAddingQuick(false) }}>Cancel</button>
        </form> : <button className="link" onClick={() => setAddingQuick(true)}><Ico name="plus" size={14} />Quick to-do</button>}
      </section>
      <section data-zone="brief" aria-label="Task inbox">
        {p.slipped.length > 0 && <>
          <div className="heading section"><h2><Ico name="list" size={20} />Needs a new day</h2><span className="badge">{p.slipped.length}</span></div>
          {p.slipped.map(task => row(task, 'inbox'))}
        </>}
        <div className="heading section"><h2>{!p.slipped.length && <Ico name="list" size={20} />}Inbox</h2></div>
        <input type="search" aria-label="Search tasks" placeholder="Search tasks" value={p.query} onChange={e => p.setParam('q', e.target.value || null)} />
        {p.query || p.inbox.length < 2 ? p.inbox.map(task => row(task, 'inbox')) :
          <Reorderable items={p.inbox} getId={t => t.id} onReorder={ids => void p.reorderInbox(ids)} renderRow={(t, handle) => row(t, 'inbox', handle)} />}
        {!p.loadError && !p.loading && !p.inbox.length && <div className="meta">{p.query ? 'No matching inbox tasks.' : 'Inbox clear.'}</div>}
        <CarryForwardPanel items={p.pending} busy={p.busy} onAction={p.onAction} />
        {p.later.length > 0 && <>
          <div className="heading section"><h2>Planned later</h2><span className="badge">{p.later.length}</span></div>
          {p.later.slice().sort((a, b) => a.plannedFor!.localeCompare(b.plannedFor!)).map(task => row(task, 'later'))}
        </>}
        <div className="sep"><button className="quiet" aria-expanded={showDone} onClick={() => setShowDone(!showDone)}>
          <Ico name={showDone ? 'moreUp' : 'down'} size={14} />Completed · {p.done.length}</button>
          {showDone && p.done.map(task => row(task, 'done'))}
        </div>
      </section>
    </div>
  </>
}
