import { useState } from 'react'
import { useMutation, useMutationState, useQueryClient } from '@tanstack/react-query'
import { useOutletContext } from 'react-router-dom'
import type { ApiError } from '../../api'
import { Button, Icon, Tabs } from '../../ui'
import { useToast } from '../../ui/hooks'
import { oweDetailKey, workBriefApi, workResultKey, type BriefItem, type WorkBrief } from '../../workBrief'
import { briefTimestamp } from './briefDates'
import { withoutDoneItem, youOwe } from './briefQuestions'
import { AgentHandoff, FinishedAgentWork } from './BriefSyncDetails'
import { tickMutationKey } from './useWorkBrief'
import { WorkPromiseList } from './WorkPromiseList'
import { TrackedLinks } from './TrackedLinks'

const emptyListText = {
  owe: 'No outstanding follow-ups found.',
  inProgress: 'No work in progress in this brief.',
  waiting: 'No waiting items in this brief.',
}
type BriefList = keyof typeof emptyListText
type TickAction = { item: BriefItem; followingUp: boolean; owe?: boolean }

function Sources({ item }: { item: BriefItem }) {
  return <div className="wb-actions">{item.sources.map(source =>
    <a key={source.url} className="wb-link" href={source.url} target="_blank" rel="noopener noreferrer">{source.label} ↗</a>)}</div>
}

function CompletionTick({ title, followingUp, pending, disabled, onTick }: {
  title: string; followingUp?: boolean; pending: boolean; disabled: boolean; onTick: () => void
}) {
  const action = followingUp ? 'Mark as followed up' : 'Mark as done'
  return <label className="wb-tick" title={action}>
    <input type="checkbox" aria-label={`${action}: ${title}`} checked={pending}
      disabled={disabled || pending} onChange={onTick} />
  </label>
}

function requesterLabel(name: string) {
  if (name === 'You') return 'Your commitment'
  return name === 'Jira assignment' ? 'Assigned to you in Jira' : `From ${name}`
}

function FollowUp({ item, onTick, openItem, followingUp, pending, disabled }: {
  item: BriefItem; onTick?: () => void; openItem?: (key: string) => void; followingUp: boolean; pending: boolean; disabled: boolean
}) {
  const labels = item.requestedBy ? [requesterLabel(item.requestedBy)] : item.sources.slice(0, 1).map(s => s.label)
  if (item.askedAt) labels.push('Asked ' + briefTimestamp(item.askedAt))
  if (item.sources.length > 1) labels.push(`${item.sources.length} sources`)
  if (item.agentLog) {
    labels.unshift(item.agentLog.agent)
    if (item.agentLog.ticket) labels.push(item.agentLog.ticket)
    labels.push(briefTimestamp(item.agentLog.at))
  }
  return <div className={onTick ? 'wb-row wb-row--action' : 'wb-row'}>
    {onTick && <CompletionTick title={item.title} followingUp={followingUp} pending={pending} disabled={disabled} onTick={onTick}/>}
    {openItem ? <button type="button" className="wb-item-chat" aria-haspopup="dialog"
      aria-label={`Open item chat: ${item.title}`} onClick={() => openItem(item.key)}>
      <span><b>{item.title}</b><small>{labels.join(' · ')}</small></span><Icon name="chat" size={17} />
    </button> : <details className="wb-item">
      <summary>{!onTick && <Icon name="review" size={17} />}<span><b>{item.title}</b><small>{labels.join(' · ')}</small></span><Icon name="chevron" size={16}/></summary>
      <div className="wb-item-body"><p>{item.reason}</p><AgentHandoff item={item}/>{item.sources.length > 0 && <Sources item={item}/>}</div>
    </details>}
  </div>
}

export function WorkBriefSection({ data, refreshing }: { data: WorkBrief; refreshing: boolean }) {
  const { openOweChat } = useOutletContext<{ openOweChat: (key: string) => void }>()
  const cache = useQueryClient()
  const toast = useToast()
  const [list, setList] = useState<BriefList>('owe')
  const undo = useMutation({
    mutationKey: [...tickMutationKey, 'undo'],
    mutationFn: workBriefApi.undoItemDone,
    retry: false, networkMode: 'always',
    onSuccess: (_result, key) => Promise.all([
      cache.invalidateQueries({ queryKey: workResultKey }),
      cache.invalidateQueries({ queryKey: oweDetailKey(key) }),
    ]),
    onError: () => toast.show({ message: 'Couldn’t undo that tick. Refresh the brief to check its status.', tone: 'error' }),
  })
  const completion = useMutation({
    mutationKey: tickMutationKey,
    mutationFn: ({ item, owe }: TickAction) => owe ? workBriefApi.markHandled(item.key) : workBriefApi.markItemDone(item.key),
    retry: false, networkMode: 'always',
    onSuccess: async (_result, { item, followingUp }) => {
      await cache.cancelQueries({ queryKey: workResultKey })
      cache.setQueryData<WorkBrief | null>(workResultKey, old => withoutDoneItem(old, item.key))
      void cache.invalidateQueries({ queryKey: oweDetailKey(item.key) })
      toast.show({ message: `${followingUp ? 'Followed up' : 'Done'} · ${item.title}`,
        action: { label: 'Undo', onClick: () => undo.mutate(item.key) } })
    },
    onError: error => {
      if ((error as Partial<ApiError>).status === 404) void cache.invalidateQueries({ queryKey: workResultKey })
      toast.show({ message: error.message || 'Couldn’t save that tick. Try again.', tone: 'error' })
    },
  })
  const pending = useMutationState({ filters: { mutationKey: tickMutationKey, exact: true, status: 'pending' },
    select: mutation => (mutation.state.variables as TickAction).item.key })
  const owed = youOwe(data)
  const first = data.first
  const firstOwed = owed.some(item => item.key === first?.key)
  const visibleItems = list === 'owe' ? owed : data[list] ?? []
  return <section className="wb-followups" aria-label="Work follow-ups">
    <Tabs<BriefList> label="Work brief list" value={list} onChange={setList}
      options={[
        { value: 'owe', label: <>You owe <span>{owed.length}</span></> },
        { value: 'waiting', label: <>Waiting on <span>{data.waiting.length}</span></> },
        { value: 'inProgress', label: <>In progress <span>{data.inProgress?.length ?? 0}</span></> },
      ]}/>
    <div className="wb-card wb-list">
      {visibleItems.length ? visibleItems.map(item => <FollowUp key={item.key} item={item}
        openItem={list === 'owe' ? openOweChat : undefined}
        followingUp={list === 'waiting'} pending={pending.includes(item.key)} disabled={refreshing}
        onTick={list !== 'inProgress' && !item.agentLog ? () => completion.mutate({ item, followingUp: list === 'waiting', owe: list === 'owe' }) : undefined}/>) :
        <p className="wb-hint wb-empty">{emptyListText[list]}</p>}
      {list === 'inProgress' && <FinishedAgentWork items={data.agentFinished}/>}
    </div>
    {first && <details className="wb-fold wb-lead" key={first.key} open={!firstOwed}>
      <summary>First work block <Icon name="chevron" size={17}/></summary>
      <div className="wb-lead-title">
        <CompletionTick title={first.title} pending={pending.includes(first.key)} disabled={refreshing}
          onTick={() => completion.mutate({ item: first, followingUp: false, owe: firstOwed })}/>
        <h3>{first.title}</h3>
      </div>
      {first.requestedBy && <p className="wb-hint wb-requester">{requesterLabel(first.requestedBy)}</p>}
      <p className="wb-note">{first.reason}</p>
      <div className="wb-actions">
        <Sources item={first}/>
        {firstOwed && <Button size="sm" variant="quiet" aria-haspopup="dialog"
          onClick={() => openOweChat(first.key)}><Icon name="chat" size={15} />Ask about this</Button>}
      </div>
    </details>}
    {(!!data.promises?.length || !!data.trackedLinks?.length) && <div className="wb-card">
      <WorkPromiseList promises={data.promises ?? []} openItem={openOweChat} />
      <TrackedLinks links={data.trackedLinks ?? []} />
    </div>}
  </section>
}
