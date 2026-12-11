import { useState, type FormEvent } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Button, Sheet, Tabs } from '../../ui'
import { useToast } from '../../ui/hooks'
import { workBriefApi, workFeedbackKey, type FeedbackContext, type FeedbackInput, type WorkFeedback } from '../../workBrief'
import './workBrief.css'

const targetNames = { brief: 'Work briefs', assistant: 'All assistant suggestions', item: 'Work item' }

export function WorkFeedbackSheet({ context, onChange, onClose }: { context: FeedbackContext; onChange: () => void; onClose: () => void }) {
  const [page, setPage] = useState<'write'|'saved'>('write')
  const [editing, setEditing] = useState<WorkFeedback | null>(null)
  const [target, setTarget] = useState<FeedbackInput['target']>(context.item ? 'item' : 'brief')
  const [scope, setScope] = useState<FeedbackInput['scope']>('once')
  const [text, setText] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const qc = useQueryClient(), toast = useToast()
  const notes = useQuery({ queryKey: workFeedbackKey, queryFn: workBriefApi.feedback, gcTime: 0, staleTime: 0, retry: false, networkMode: 'always' })
  const itemKey = editing?.itemKey ?? context.item?.key
  const itemLabel = context.item?.key === itemKey ? context.item?.title : undefined
  function chooseTarget(next: FeedbackInput['target']) {
    setTarget(next)
    if (next === 'assistant') setScope('ongoing')
  }
  function fill(record: WorkFeedback | null) {
    setEditing(record)
    setTarget(record?.target ?? (context.item ? 'item' : 'brief'))
    setScope(record?.scope ?? 'once')
    setText(record?.text ?? '')
    setError('')
    setPage('write')
  }
  async function save(e: FormEvent) {
    e.preventDefault()
    if (busy || !text.trim() || (target === 'item' && !itemKey)) return
    setBusy(true); setError('')
    try {
      await workBriefApi.saveFeedback(editing?.id ?? null, {
        target, scope, text: text.trim(), itemKey: target === 'item' ? itemKey! : null,
        day: editing?.day ?? context.day,
      })
      onChange()
      await qc.invalidateQueries({queryKey: workFeedbackKey})
      toast.show({message: scope === 'ongoing' ? 'Preference saved.' : 'Feedback saved. Refresh this brief to apply it.'})
      onClose()
    } catch (e) { setError(e instanceof Error ? e.message : 'Couldn’t save your feedback.') }
    finally { setBusy(false) }
  }
  async function forget(record: WorkFeedback) {
    if (busy) return
    setBusy(true); setError('')
    try {
      await workBriefApi.forgetFeedback(record.id)
      onChange()
      if (editing?.id === record.id) { setEditing(null); setText(''); chooseTarget(context.item ? 'item' : 'brief'); setScope('once') }
      await qc.invalidateQueries({queryKey: workFeedbackKey})
      toast.show({message:'Feedback forgotten.'})
    } catch (e) { setError(e instanceof Error ? e.message : 'Couldn’t forget that feedback.') }
    finally { setBusy(false) }
  }
  return <Sheet open title="Assistant feedback" labelledBy="work-feedback-title" onClose={onClose}>
    <Tabs label="Feedback views" value={page} onChange={next => { setPage(next); setError('') }}
      options={[{value:'write', label:'Give feedback'}, {value:'saved', label:'Saved feedback' + (notes.data ? ' · ' + notes.data.length : '')}]}/>
    {page === 'write' ? <form className="wb-form" onSubmit={save}>
      <label className="wb-field">About<select value={target} onChange={e => chooseTarget(e.target.value as FeedbackInput['target'])}>
        {itemKey && <option value="item">{itemLabel ?? 'This work item'}</option>}
        <option value="brief">Work briefs</option><option value="assistant">All assistant suggestions</option>
      </select></label>
      <label className="wb-field">What should the assistant change or keep doing?
        <textarea value={text} onChange={e => setText(e.target.value)} rows={3} maxLength={500} required
          placeholder="e.g. Bring deadlines forward when I’m preparing for a meeting."/></label>
      <div className="wb-examples">
        {target === 'item' && <Button size="sm" onClick={() => { setText('Already handled'); setScope('once') }}>Already handled</Button>}
        <Button size="sm" onClick={() => { setText('Put time-sensitive replies ahead of other work in my brief.'); setScope('ongoing'); chooseTarget('brief') }}>Put deadlines first</Button>
      </div>
      <fieldset className="wb-scope"><legend>Apply to</legend>
        <label><input type="radio" name="wb-scope" checked={scope === 'once'} disabled={target === 'assistant'} onChange={() => setScope('once')}/>This brief only</label>
        <label><input type="radio" name="wb-scope" checked={scope === 'ongoing'} onChange={() => setScope('ongoing')}/>Remember for future suggestions</label>
      </fieldset>
      <p className="wb-hint">{target === 'assistant' ? 'The assistant uses this preference in chat and future work briefs.' : 'The assistant uses your feedback the next time you generate a brief.'}</p>
      <div className="wb-actions"><Button type="submit" variant="primary" disabled={!text.trim() || busy}>{busy ? 'Saving…' : editing ? 'Save changes' : 'Save feedback'}</Button>
        {editing && <Button disabled={busy} onClick={() => { fill(null); setPage('saved') }}>Cancel edit</Button>}</div>
    </form> : <div className="wb-saved">
      {notes.isPending ? <p className="wb-hint" role="status">Loading feedback…</p> :
        notes.isError ? <><p className="wb-error" role="alert">{notes.error.message}</p><Button size="sm" onClick={() => void notes.refetch()}>Retry</Button></> :
        !notes.data.length ? <p className="wb-hint">Your saved feedback will appear here.</p> :
        <ul>{notes.data.map(record => <li key={record.id}>
          <p>{record.text}</p>
          <small>{record.scope === 'ongoing' ? 'Remembered preference' : 'Brief for ' + record.day} · {record.target === 'item' && context.item?.key === record.itemKey ? context.item.title : targetNames[record.target]}</small>
          <div className="wb-actions"><Button size="sm" variant="quiet" disabled={busy} onClick={() => fill(record)}>Edit</Button>
            <Button size="sm" variant="quiet" disabled={busy} onClick={() => void forget(record)}>Forget</Button></div>
        </li>)}</ul>}
    </div>}
    {error && <p className="wb-error" role="alert">{error}</p>}
  </Sheet>
}
