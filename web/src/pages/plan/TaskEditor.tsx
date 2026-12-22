import { useState, type FormEvent } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { api, type Todo } from '../../api'
import { dailyPlanning } from '../../dailyPlanning'
import { taskNotes } from '../../taskViews'
import type { PlanningAction } from '../../components/DailyPlanning'
import { dayLabel, PRIORITIES } from './days'
import { plannedPriority, taskUpdate } from './taskUpdate'

type Props = {
  task?: Todo; days: string[]; selected: string; scope: string; busy: boolean; onAction: PlanningAction
}

export default function TaskEditor({ task, days, selected, scope, busy, onAction }: Props) {
  const navigate = useNavigate()
  const cache = useQueryClient()
  const [params, setParams] = useSearchParams()
  const retryDay = params.get('retryDay')
  const [planned, setPlanned] = useState(retryDay && task ? retryDay === 'inbox' ? '' : retryDay : task ? task.plannedFor ?? '' : selected)
  const [pin, setPin] = useState(task?.isPriority ?? false)
  const [initial] = useState(task)
  const [error, setError] = useState('')
  function close() {
    if (window.history.state?.idx > 0) navigate(-1)
    else navigate('/tasks', { replace: true })
  }
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const form = new FormData(e.currentTarget)
    const input = taskUpdate(initial, form)
    if (!input.title) { setError('Enter a task title.'); return }
    if (task && JSON.stringify(initial) !== JSON.stringify(task)) {
      setError('This task changed. Reopen it to review the latest details before saving.')
      return
    }
    const dailyPriority = plannedPriority(task, planned, days[0], pin)
    setError('')
    void onAction(async () => {
      const saved = task ? await api.updateTodo(task.id, input) : await api.createTodo(input)
      const id = saved.id
      if (planned !== (task?.plannedFor ?? '') || dailyPriority !== (task?.isPriority ?? false)) {
        try { await dailyPlanning.plan(id, planned || null, dailyPriority) }
        catch (cause) {
          // A retry must target the already saved ID, including after reload.
          cache.setQueryData<Todo[]>(['todos'], old => [...(old ?? []).filter(t => t.id !== id), saved])
          const next = new URLSearchParams(params)
          next.delete('new')
          next.set('edit', String(id))
          next.set('retryDay', planned || 'inbox')
          setParams(next, { replace: true })
          throw new Error('Task saved. Check the planned day and try again. ' + (cause instanceof Error ? cause.message : ''), { cause })
        }
      }
      close()
    }, task ? 'Task updated.' : 'Task added.')
  }
  function remove() {
    if (task && confirm(`Delete "${task.title}"? This can't be undone.`)) {
      void onAction(async () => { await api.deleteTodo(task.id); close() }, 'Task deleted.')
    }
  }
  const [custom, setCustom] = useState(!!planned && !days.includes(planned))
  return <div className="pageWidth plan-width">
    <div className="heading"><h1>{task ? 'Edit task' : 'New task'}</h1></div>
    {retryDay && <p role="alert">Task saved. Planning for {retryDay === 'inbox' ? 'Inbox' : retryDay} failed. Select a day and save to retry.</p>}
    {error && <p role="alert">{error}</p>}
    <form className="stack sep" onSubmit={submit}>
      <label>What needs doing?<input name="name" type="text" defaultValue={initial?.title} maxLength={Math.max(300, initial?.title.length ?? 0)} required /></label>
      <label>Scope<select name="scope" defaultValue={initial?.scope ?? (scope === 'work' ? 'work' : 'personal')}>
        <option value="personal">Personal</option><option value="work">Work</option>
      </select></label>
      <label>Plan for<select name="day" disabled={!!task?.completedAt} value={custom ? 'other' : planned} onChange={e => {
        setCustom(e.target.value === 'other')
        if (e.target.value !== 'other') setPlanned(e.target.value)
      }}>
        <option value="">Inbox</option>
        {days.map((day, i) => <option key={day} value={day}>{i < 2 ? dayLabel(day).short : dayLabel(day).long}</option>)}
        <option value="other">Other date…</option>
      </select></label>
      {custom && <label>Planned date<input type="date" disabled={!!task?.completedAt} required min={initial?.plannedFor === planned && planned < days[0] ? planned : days[0]}
        value={planned} onChange={e => setPlanned(e.target.value)} /></label>}
      <div className="pair">
        <label>Due date<input name="due" type="date" defaultValue={initial?.dueAt?.slice(0, 10) ?? ''} /></label>
        <label>Priority<select name="priority" defaultValue={initial?.priority ?? 2}>
          {PRIORITIES.map(item => <option key={item.v} value={item.v}>{item.label}</option>)}
          {initial && !PRIORITIES.some(item => item.v === initial.priority) && <option value={initial.priority}>{initial.priority}</option>}
        </select></label>
      </div>
      <label>Notes<textarea name="notes" rows={1} defaultValue={taskNotes(initial?.notes)} /></label>
      {initial && !initial.completedAt && planned === days[0] && <label className="line"><input type="checkbox" checked={pin} onChange={e => setPin(e.target.checked)} />Pin to today’s priorities</label>}
      <button type="submit" className="primary block" disabled={busy}>{task ? 'Save changes' : 'Add task'}</button>
    </form>
    {task && <button className="quiet block" disabled={busy} onClick={remove}>Delete task</button>}
  </div>
}
