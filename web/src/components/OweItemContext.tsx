import { useRef, useState } from 'react'
import { useMutation, useQueryClient, type UseQueryResult } from '@tanstack/react-query'
import { Button, Icon } from '../ui'
import { workBriefApi, workResultKey, oweDetailKey, type FeedbackContext, type OweDetail } from '../workBrief'
import { briefTimestamp } from '../pages/work/briefDates'
import { WorkPromiseList } from '../pages/work/WorkPromiseList'
import { trackedSuggestion } from './promiseSuggestion'

function useTrackPromise(itemKey: string) {
  const cache = useQueryClient()
  const submitted = useRef<{ title: string; id: string } | null>(null)
  return useMutation({
    mutationFn: (text: string) => {
      if (submitted.current?.title !== text) submitted.current = { title: text, id: crypto.randomUUID() }
      return workBriefApi.trackPromise(itemKey, text, submitted.current.id)
    },
    retry: false, networkMode: 'always',
    onSuccess: async promise => {
      submitted.current = null
      cache.setQueryData<OweDetail>(oweDetailKey(itemKey), old => old
        ? { ...old, promises: [...old.promises.filter(p => p.id !== promise.id), promise] } : old)
      await Promise.all([cache.invalidateQueries({ queryKey: oweDetailKey(itemKey) }), cache.invalidateQueries({ queryKey: workResultKey })])
    },
  })
}

export function SuggestedPromise({ item, title }: { item: OweDetail; title: string }) {
  const track = useTrackPromise(item.key)
  const saved = trackedSuggestion(title, item.promises) ?? track.data
  return <section className="assistant-preview" aria-label="Suggested promise">
    <strong>{title}</strong>
    {saved ? <p role="status">{saved.completedAt ? 'Promise completed' : 'Promise tracked'}</p> :
      <div><Button size="sm" variant="ghost" disabled={track.isPending} onClick={() => track.mutate(title)}>
        {track.isPending ? 'Saving…' : 'Track this promise'}</Button></div>}
    {track.isError && <p className="assistant-error" role="alert">{track.error.message}</p>}
  </section>
}

export function OweItemContext({ itemKey, detail, onOpenFeedback }: {
  itemKey: string
  detail: UseQueryResult<OweDetail>
  onOpenFeedback?: (context: FeedbackContext) => void
}) {
  const cache = useQueryClient()
  const [adding, setAdding] = useState(false)
  const [title, setTitle] = useState('')
  const update = () => Promise.all([
    cache.invalidateQueries({ queryKey: oweDetailKey(itemKey) }),
    cache.invalidateQueries({ queryKey: workResultKey }),
  ])
  const handle = useMutation({ mutationFn: () => workBriefApi.markHandled(itemKey),
    retry: false, networkMode: 'always', onSuccess: update })
  const track = useTrackPromise(itemKey)
  const item = detail.data
  if (detail.isError) return <div className="owe-context"><p className="assistant-error" role="alert">{detail.error.message}</p>
    <Button size="sm" variant="quiet" onClick={() => void detail.refetch()}>Check again</Button></div>
  if (!item) return <p className="assistant-intro" role="status">Loading this item…</p>
  const status = { open: 'You owe', handled: 'Marked handled', answered: 'Answered', off_brief: 'No longer in You owe' }[item.status]
  return <section className="owe-context" aria-label="Selected You owe item">
    <div className="owe-context__heading"><small role="status">{status}</small><h3>{item.title}</h3></div>
    {(item.requestedBy || item.askedAt) && <p className="owe-context__meta">
      {[item.requestedBy && (item.requestedBy === 'You' ? 'Your commitment' : 'From ' + item.requestedBy), item.askedAt && 'Asked ' + briefTimestamp(item.askedAt)].filter(Boolean).join(' · ')}</p>}
    <p>{item.reason}</p>
    <div className="owe-context__sources">
      {item.sources.filter(source => source.url.startsWith('https://')).map(source => <a key={source.url} href={source.url}
        target="_blank" rel="noopener noreferrer">{source.label} ↗</a>)}
      {item.reply?.url.startsWith('https://') && <a href={item.reply.url} target="_blank" rel="noopener noreferrer">Your reply · {briefTimestamp(item.reply.at)} ↗</a>}
    </div>
    {item.briefCheckedAt && <p className="owe-context__meta">Brief refreshed {briefTimestamp(item.briefCheckedAt)}</p>}
    {item.checkNote && <p className="owe-context__meta">{item.checkNote}</p>}
    <WorkPromiseList promises={item.promises} />
    <div className="owe-context__actions">
      {item.status === 'open' && <Button size="sm" variant="ghost" disabled={handle.isPending}
        onClick={() => handle.mutate()}><Icon name="check" size={14} />{handle.isPending ? 'Saving…' : 'Mark handled'}</Button>}
      {!adding && <Button size="sm" variant="quiet" onClick={() => { track.reset(); setAdding(true) }}>Track a promise</Button>}
      {onOpenFeedback && <Button size="sm" variant="quiet" icon="feedback"
        onClick={() => onOpenFeedback({ item: { key: itemKey, title: item.title, reason: item.reason, sources: item.sources } })}>Feedback on this item</Button>}
    </div>
    {handle.isError && <p className="assistant-error" role="alert">{handle.error.message}</p>}
    {adding && <form className="owe-promise-form" onSubmit={event => {
      event.preventDefault()
      const text = title.trim()
      if (!text || track.isPending) return
      track.mutate(text, { onSuccess: () => { setAdding(false); setTitle('') } })
    }}>
      <label>What did you promise?<input autoFocus value={title} maxLength={300} disabled={track.isPending}
        onChange={event => setTitle(event.target.value)} /></label>
      <div className="owe-context__actions"><Button size="sm" variant="primary" type="submit"
        disabled={!title.trim() || track.isPending}>{track.isPending ? 'Saving…' : 'Save promise'}</Button>
        <Button size="sm" variant="quiet" disabled={track.isPending} onClick={() => setAdding(false)}>Cancel</Button></div>
      {track.isError && <p className="assistant-error" role="alert">{track.error.message}</p>}
    </form>}
  </section>
}
