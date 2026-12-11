import { useEffect, useState } from 'react'
import { useMutation, useMutationState, useQuery, useQueryClient } from '@tanstack/react-query'
import { useOutletContext } from 'react-router-dom'
import type { ApiError } from '../../api'
import { Button, Card, Icon, SectionHead, Tabs } from '../../ui'
import { useToast } from '../../ui/hooks'
import { oweDetailKey, workBriefApi, workResultKey, type BriefItem, type WorkBrief } from '../../workBrief'
import { briefDate, briefTimestamp, dublinDay, nextBriefRead } from './briefDates'
import { withoutDoneItem, youOwe } from './briefQuestions'
import { AgentHandoff, BriefSyncDetails, FinishedAgentWork } from './BriefSyncDetails'
import { PersonalBriefSection } from './PersonalBriefSection'
import { UpcomingWorkMeetings } from './UpcomingWorkMeetings'
import { WorkPromiseList } from './WorkPromiseList'
import { TrackedLinks } from './TrackedLinks'
import './workBrief.css'

const emptyListText = {
  owe: 'No outstanding follow-ups found.',
  inProgress: 'No work in progress in this brief.',
  waiting: 'No waiting items in this brief.',
}
type BriefList = keyof typeof emptyListText
type TickAction = { item: BriefItem; followingUp: boolean; owe?: boolean }
const tickMutationKey = ['work-brief-completion']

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

export function WorkBriefSection() {
  const { feedbackRevision, openOweChat } = useOutletContext<{ feedbackRevision: number; openOweChat: (key: string) => void }>()
  const cache = useQueryClient()
  const toast = useToast()
  const [expanded, setExpanded] = useState(true)
  const [list, setList] = useState<BriefList>('owe')
  const [appliedFeedback, setAppliedFeedback] = useState(feedbackRevision)
  const brief = useQuery({ queryKey: workResultKey, queryFn: ({ signal }) => workBriefApi.latest(signal),
    refetchOnMount: 'always', refetchOnWindowFocus: 'always', refetchInterval: query => nextBriefRead(query.state.data?.refreshedAt),
    retry: false, gcTime: 30 * 60_000, networkMode: 'always' })
  const revision = useQuery({ queryKey: ['work-brief-agent-log-revision'], queryFn: ({ signal }) => workBriefApi.agentLogRevision(signal),
    refetchInterval: 60_000, refetchIntervalInBackground: false, refetchOnWindowFocus: false, retry: false })
  const savedRevision = brief.data?.agentLogRevision ?? 0
  const { isFetched, refetch } = brief
  useEffect(() => {
    if (isFetched && (revision.data ?? 0) > savedRevision) void refetch({ cancelRefetch: false })
  }, [isFetched, revision.data, revision.dataUpdatedAt, savedRevision, refetch])
  const refresh = useMutation({
    mutationFn: workBriefApi.generate,
    onMutate: () => feedbackRevision,
    retry: false, networkMode: 'always',
    onSuccess: async (result, _variables, revision) => {
      await cache.cancelQueries({ queryKey: workResultKey })
      cache.setQueryData(workResultKey, result)
      setAppliedFeedback(revision)
    },
  })
  const undo = useMutation({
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
  const pending = useMutationState({ filters: { mutationKey: tickMutationKey, status: 'pending' },
    select: mutation => (mutation.state.variables as TickAction).item.key })
  const data = brief.data
  const first = data?.first
  const progressCount = data?.inProgress?.length ?? 0
  const owed = youOwe(data)
  const visibleItems = list === 'owe' ? owed : data?.[list] ?? []
  const saving = pending.length > 0 || undo.isPending || refresh.isPending
  const stale = data && data.day !== dublinDay()
  const generate = () => { setExpanded(true); refresh.mutate() }
  return <section className="wb-section" aria-labelledby="wb-title">
    <SectionHead id="wb-title" title={<button type="button" className="wb-heading" aria-expanded={expanded} aria-controls="wb-body"
      onClick={() => setExpanded(!expanded)}>Daily brief <Icon name="chevron" size={15}/></button>} aside={<div className="wb-actions">
        <Button size="sm" variant="ghost" disabled={saving} onClick={generate}>{refresh.isPending ? 'Refreshing…' : 'Refresh brief'}</Button></div>}/>
    {!expanded && <button className="wb-compact" onClick={() => setExpanded(true)}>{data?.first?.title ?? 'Open daily brief'}
      {data?.refreshedAt && <small>Last saved {briefTimestamp(data.refreshedAt)}</small>}</button>}
    <div id="wb-body" hidden={!expanded}>
      {brief.error && <div className="wb-actions"><p className="td-error" role="alert">{brief.error.message}{data && ' Showing the last saved brief.'}</p><Button size="sm" variant="quiet" onClick={() => void brief.refetch()}>Retry loading</Button></div>}
      {refresh.error && <p className="td-error" role="alert">{refresh.error.message}{data && ' Showing the last saved brief.'}</p>}
      {!data && brief.isPending && <p className="td-hint" role="status">Loading the daily brief…</p>}
      {!data && brief.isSuccess && <Card as="div"><p className="wb-note">Your daily brief runs at 8 am Dublin time, including weekends. Choose Refresh brief to prepare it now.</p></Card>}
      {data &&
            <div className="wb-card">
              <p className="wb-saved-time">{!data.refreshedAt ? 'Agent activity' : stale ? `Last saved brief · ${briefDate(data.day)}` : 'Today’s brief'}
                <span>Daily at 8 am Dublin time</span>
                {data.refreshedAt && <span>Updated <time dateTime={data.refreshedAt}>{briefTimestamp(data.refreshedAt)}</time></span>}
              </p>
              <div className="wb-lead" key={data.first?.key ?? 'empty'}>
                <span className="wb-kicker"><Icon name="plan" size={15}/>First work block</span>
                <div className="wb-lead-title">
                  {first && <CompletionTick title={first.title} pending={pending.includes(first.key)} disabled={refresh.isPending}
                    onTick={() => completion.mutate({ item: first, followingUp: false, owe: owed.some(o => o.key === first.key) })}/>}
                  <h3>{first?.title ?? 'No new work block suggested'}</h3>
                </div>
                {data.first?.requestedBy && <p className="wb-hint wb-requester">{requesterLabel(data.first.requestedBy)}</p>}
                {data.first && <><p className="wb-note">{data.first.reason}</p><div className="wb-actions">
                  <details className="wb-evidence"><summary>View sources</summary><Sources item={data.first}/></details>
                  {first && owed.some(item => item.key === first.key) && <Button size="sm" variant="quiet" aria-haspopup="dialog"
                    onClick={() => openOweChat(first.key)}><Icon name="chat" size={15} />Ask about this</Button>}
                </div></>}
              </div>
              <UpcomingWorkMeetings calendar={data.workCalendar} day={data.day}/>
              <div className="wb-followups"><Tabs<BriefList> label="Work brief list" value={list} onChange={setList}
                options={[
                  { value: 'owe', label: 'You owe · ' + owed.length },
                  { value: 'inProgress', label: 'In progress · ' + progressCount },
                  { value: 'waiting', label: 'Waiting on · ' + data.waiting.length },
                ]}/>
                {visibleItems.length ? visibleItems.map(item => <FollowUp key={item.key} item={item}
                  openItem={list === 'owe' ? openOweChat : undefined}
                  followingUp={list === 'waiting'} pending={pending.includes(item.key)} disabled={refresh.isPending}
                  onTick={list !== 'inProgress' && !item.agentLog ? () => completion.mutate({ item, followingUp: list === 'waiting', owe: list === 'owe' }) : undefined}/>) :
                  <p className="td-hint wb-empty">{emptyListText[list]}</p>}
                {list === 'inProgress' && <FinishedAgentWork items={data.agentFinished}/>}
              </div>
              <WorkPromiseList promises={data.promises ?? []} openItem={openOweChat} />
              <TrackedLinks links={data.trackedLinks ?? []} />
              {data.personal && <PersonalBriefSection data={data.personal} day={data.day}/>}
              <BriefSyncDetails warnings={data.warnings} questionScan={data.questionScan}/>
              {appliedFeedback !== feedbackRevision && <p className="wb-revision" role="status">Feedback changed. Refresh this brief to apply it.</p>}
            </div>}
    </div>
  </section>
}
