import { useRef, useState, type FormEvent } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Button, Sheet } from '../../ui'
import { useToast } from '../../ui/hooks'
import { workBriefApi, workFeedbackKey, type FeedbackContext, type WorkFeedback } from '../../workBrief'
import { feedbackDraft } from './feedbackDraft'
import './workBrief.css'

const audiences = [
  { target: 'brief', scope: 'once', label: 'This brief only' },
  { target: 'brief', scope: 'ongoing', label: 'This and future work briefs' },
  { target: 'assistant', scope: 'ongoing', label: 'Chat and future work briefs' },
  { target: 'item', scope: 'once', label: 'This work item in this brief' },
  { target: 'item', scope: 'ongoing', label: 'This work item in future briefs' },
] as const
const targetNames = { brief: 'Work briefs', assistant: 'Chat and work briefs', item: 'Work item' }

export function WorkFeedbackSheet({ context, onChange, onClose, inline = false }: { inline?: boolean; context: FeedbackContext; onChange: () => void; onClose: () => void }) {
  const [draft, setDraft] = useState(() => feedbackDraft(context))
  const [editing, setEditing] = useState<WorkFeedback | null>(null)
  const [manage, setManage] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const inputRef = useRef<HTMLTextAreaElement>(null)
  const qc = useQueryClient(), toast = useToast()
  const notes = useQuery({ queryKey: workFeedbackKey, queryFn: workBriefApi.feedback, enabled: manage,
    gcTime: 0, staleTime: 0, retry: false, networkMode: 'always' })
  const itemKey = editing?.itemKey ?? context.item?.key
  const choices = audiences.filter(choice => choice.target !== 'item' || itemKey)
  const audience = audiences.find(a => a.target === draft.target && a.scope === draft.scope)!

  function edit(record: WorkFeedback | null) {
    setEditing(record)
    setDraft(feedbackDraft(context, record))
    setError('')
    setManage(record === null)
    if (record) inputRef.current?.focus()
  }
  async function save(e: FormEvent) {
    e.preventDefault()
    if (busy || !draft.text.trim() || (draft.target === 'item' && !draft.itemKey)) return
    setBusy(true)
    setError('')
    try {
      await workBriefApi.saveFeedback(editing?.id ?? null, { ...draft, text: draft.text.trim() })
      onChange()
      await qc.invalidateQueries({ queryKey: workFeedbackKey })
      toast.show({ message: audience.scope === 'ongoing' ? 'Preference saved.' : 'Feedback saved. Refresh the brief to apply it.' })
      onClose()
    } catch (e) { setError(e instanceof Error ? e.message : 'Couldn’t save your feedback.') }
    finally { setBusy(false) }
  }
  async function forget(record: WorkFeedback) {
    if (busy) return
    setBusy(true)
    setError('')
    try {
      await workBriefApi.forgetFeedback(record.id)
      onChange()
      if (editing?.id === record.id) edit(null)
      await qc.invalidateQueries({ queryKey: workFeedbackKey })
      toast.show({ message: 'Feedback forgotten.' })
    } catch (e) { setError(e instanceof Error ? e.message : 'Couldn’t forget that feedback.') }
    finally { setBusy(false) }
  }
  const audienceInput = <select aria-label="Apply feedback to" value={audience.label} disabled={busy} onChange={e => {
    const next = choices.find(choice => choice.label === e.target.value)
    if (next) setDraft({ ...draft, target: next.target, scope: next.scope,
      itemKey: next.target === 'item' ? itemKey ?? null : null })
  }}>
    {choices.map(choice => <option key={choice.label}>{choice.label}</option>)}
  </select>
  const managementId = inline ? 'feedback-page-management' : 'feedback-management'
  const management = manage && <div className="wb-saved" id={managementId}>
    <strong>Saved feedback</strong>
    {notes.isPending ? <p className="wb-hint" role="status">Loading feedback…</p> :
      notes.isError ? <><p className="wb-error" role="alert">{notes.error.message}</p><Button size="sm" onClick={() => void notes.refetch()}>Retry</Button></> :
      !notes.data.length ? <p className="wb-hint">No saved feedback yet.</p> :
      <ul>{notes.data.map(record => <li key={record.id}>
        <p>{record.text}</p>
        <small>{record.scope === 'ongoing' ? 'Remembered preference' : 'Brief for ' + record.day} · {targetNames[record.target]}</small>
        <div className="wb-actions"><Button size="sm" variant="quiet" disabled={busy} onClick={() => edit(record)}>Edit</Button>
          <Button size="sm" variant="quiet" disabled={busy} onClick={() => void forget(record)}>Forget</Button></div>
      </li>)}</ul>}
  </div>
  if (inline) return <div data-page="feedback" className="settings-view settings-narrow">
    <div className="heading"><h1>{editing ? 'Edit feedback' : 'Give feedback'}</h1></div>
    <form className="stack sep" onSubmit={save}>
      <label>What should change?
        <textarea required rows={5} maxLength={500} ref={inputRef} value={draft.text} disabled={busy}
          onChange={e => setDraft({ ...draft, text:e.target.value })} /></label>
      <div className="meta feedback-options">
        {audienceInput}
        <button type="button" className="link" disabled={busy} aria-expanded={manage} aria-controls={managementId}
          onClick={() => setManage(open => !open)}>Saved feedback</button>
      </div>
      {error && <p className="warn" role="alert">{error}</p>}
      <button type="submit" className="primary block" disabled={busy || (draft.text.length > 0 && !draft.text.trim())}>
        {busy ? 'Saving…' : editing ? 'Save changes' : 'Save feedback'}
      </button>
      {editing && <button className="quiet" type="button" disabled={busy} onClick={() => edit(null)}>Cancel edit</button>}
    </form>
    {management}
  </div>
  return <Sheet open title={editing ? 'Edit feedback' : 'Give feedback'} labelledBy="work-feedback-title" onClose={onClose}>
    <div className="wb-form">
      <form className="wb-form" onSubmit={save}>
        <label className="wb-field">What should change?
          <textarea ref={inputRef} value={draft.text} onChange={e => setDraft({ ...draft, text: e.target.value })} rows={3}
            maxLength={500} required disabled={busy} /></label>
        <label className="wb-field">Apply feedback to
          {audienceInput}
        </label>
        <div className="wb-actions">
          <Button type="submit" variant="primary" disabled={!draft.text.trim() || busy}>{busy ? 'Saving…' : editing ? 'Save changes' : 'Save feedback'}</Button>
          {editing && <Button variant="quiet" disabled={busy} onClick={() => edit(null)}>Cancel edit</Button>}
        </div>
      </form>
      <div>
        <Button size="sm" variant="quiet" aria-expanded={manage} aria-controls={managementId}
          onClick={() => setManage(open => !open)}>Saved feedback</Button>
        {management}
      </div>
      {error && <p className="wb-error" role="alert">{error}</p>}
    </div>
  </Sheet>
}
