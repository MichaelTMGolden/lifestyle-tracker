import { useEffect, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link, useOutletContext } from 'react-router-dom'
import type { ApiError } from '../../api'
import { Button, Card, Icon, SectionHead, Tabs } from '../../ui'
import { workBriefApi, workResultKey, type BriefItem, type OpenFeedback, type WorkBrief } from '../../workBrief'
import { briefDate, briefTimestamp, dublinDay, nextBriefRead } from './briefDates'
import { questionCoverage, withoutDoneQuestion, youOwe } from './briefQuestions'
import { PersonalBriefSection } from './PersonalBriefSection'
import { UpcomingWorkMeetings } from './UpcomingWorkMeetings'
import './workBrief.css'

const emptyListText = {
  owe: 'No outstanding follow-ups found.',
  inProgress: 'No work in progress in this brief.',
  waiting: 'No waiting items in this brief.',
}
type BriefList = keyof typeof emptyListText

function Sources({ item }: { item: BriefItem }) {
  return <div className="wb-actions">{item.sources.map(source =>
    <a key={source.url} className="wb-link" href={source.url} target="_blank" rel="noopener noreferrer">{source.label} ↗</a>)}</div>
}

function AgentHandoff({ item }: { item: BriefItem }) {
  const log = item.agentLog
  if (!log?.note) return null
  return <p className="wb-handoff"><small>Handoff from {log.actor || log.agent}</small>{log.note}</p>
}

function requesterLabel(name: string) {
  if (name === 'You') return 'Your commitment'
  return name === 'Jira assignment' ? 'Assigned to you in Jira' : `From ${name}`
}

function FollowUp({ item, onFeedback, onDone, saving }: { item: BriefItem; onFeedback: () => void; onDone?: () => void; saving: boolean }) {
  const labels = item.requestedBy ? [requesterLabel(item.requestedBy)] : item.sources.slice(0, 1).map(s => s.label)
  if (item.askedAt) labels.push('Asked ' + briefTimestamp(item.askedAt))
  if (item.sources.length > 1) labels.push(`${item.sources.length} sources`)
  if (item.agentLog) {
    labels.unshift(item.agentLog.agent)
    if (item.agentLog.ticket) labels.push(item.agentLog.ticket)
    labels.push(briefTimestamp(item.agentLog.at))
  }
  return <details className="wb-item">
    <summary><Icon name="review" size={17} /><span><b>{item.title}</b><small>{labels.join(' · ')}</small></span><Icon name="chevron" size={16}/></summary>
    <div className="wb-item-body"><p>{item.reason}</p><AgentHandoff item={item}/>{item.sources.length > 0 && <><Sources item={item}/>
      <div className="wb-actions">{onDone && <Button size="sm" disabled={saving} onClick={onDone}>Mark done</Button>}
        <Button size="sm" variant="quiet" onClick={onFeedback}>Feedback</Button></div></>}</div>
  </details>
}

export function WorkBriefSection() {
  const { openFeedback, feedbackRevision } = useOutletContext<{ openFeedback: OpenFeedback; feedbackRevision: number }>()
  const cache = useQueryClient()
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
  const completion = useMutation({
    mutationFn: workBriefApi.markQuestionDone,
    retry: false, networkMode: 'always',
    onSuccess: async (_result, key) => {
      await cache.cancelQueries({ queryKey: workResultKey })
      cache.setQueryData<WorkBrief | null>(workResultKey, old => withoutDoneQuestion(old, key))
    },
    onError: error => {
      if ((error as Partial<ApiError>).status === 404) void cache.invalidateQueries({ queryKey: workResultKey })
    },
  })
  const data = brief.data
  const progressCount = data?.inProgress?.length ?? 0
  const owed = youOwe(data)
  const coverage = questionCoverage(data?.questionScan)
  const visibleItems = list === 'owe' ? owed : data?.[list] ?? []
  const saving = completion.isPending || refresh.isPending
  const stale = data && data.day !== dublinDay()
  const generate = () => { setExpanded(true); refresh.mutate() }
  return <section className="wb-section" aria-labelledby="wb-title">
    <SectionHead id="wb-title" title={<button type="button" className="wb-heading" aria-expanded={expanded} aria-controls="wb-body"
      onClick={() => setExpanded(!expanded)}>Daily brief <Icon name="chevron" size={15}/></button>} aside={<div className="wb-actions">
        <Button size="sm" variant="ghost" disabled={saving} onClick={generate}>{refresh.isPending ? 'Refreshing…' : 'Refresh brief'}</Button>
        <button type="button" className="wb-mobile-feedback" aria-label="Give assistant feedback" aria-haspopup="dialog" onClick={() => openFeedback()}><Icon name="feedback" size={17}/></button></div>}/>
    {!expanded && <button className="wb-compact" onClick={() => setExpanded(true)}>{data?.first?.title ?? 'Open daily brief'}
      {data?.refreshedAt && <small>Last saved {briefTimestamp(data.refreshedAt)}</small>}</button>}
    <div id="wb-body" hidden={!expanded}>
      {brief.error && <div className="wb-actions"><p className="td-error" role="alert">{brief.error.message}{data && ' Showing the last saved brief.'}</p><Button size="sm" variant="quiet" onClick={() => void brief.refetch()}>Retry loading</Button></div>}
      {refresh.error && <p className="td-error" role="alert">{refresh.error.message}{data && ' Showing the last saved brief.'}</p>}
      {completion.error && <p className="td-error" role="alert">Couldn’t mark the question done. {completion.error.message}</p>}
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
                <h3>{data.first?.title ?? 'No new work block suggested'}</h3>
                {data.first?.requestedBy && <p className="wb-hint wb-requester">{requesterLabel(data.first.requestedBy)}</p>}
                {data.first && <><p className="wb-note">{data.first.reason}</p><div className="wb-actions">
                  <details className="wb-evidence"><summary>View sources</summary><Sources item={data.first}/></details>
                  {data.first.isTrackedQuestion && <Button size="sm" disabled={saving} onClick={() => completion.mutate(data.first!.key)}>Mark done</Button>}
                  <Button size="sm" variant="quiet" onClick={() => openFeedback({ item: data.first!, day: data.day })}>Feedback</Button>
                </div></>}
              </div>
              <UpcomingWorkMeetings calendar={data.workCalendar} day={data.day}/>
              <div className="wb-followups"><Tabs<BriefList> label="Work brief list" value={list} onChange={setList}
                options={[
                  { value: 'owe', label: 'You owe · ' + owed.length },
                  { value: 'inProgress', label: 'In progress · ' + progressCount },
                  { value: 'waiting', label: 'Waiting on · ' + data.waiting.length },
                ]}/>
                {list === 'owe' && <p className="wb-hint">Questions stay here until a refresh finds your reply or you mark them done. Older messages are checked in batches, starting with the past 90 days.</p>}
                {list === 'owe' && coverage && <p className="wb-hint">{coverage}</p>}
                {visibleItems.length ? visibleItems.map(item => <FollowUp key={item.key} item={item} saving={saving}
                  onDone={list === 'owe' && item.isTrackedQuestion ? () => completion.mutate(item.key) : undefined}
                  onFeedback={() => openFeedback({item, day: data.day})}/>) :
                  <p className="td-hint wb-empty">{emptyListText[list]}</p>}
              </div>
              {data.personal && <PersonalBriefSection data={data.personal} day={data.day}/>}
              {!!data.agentFinished?.length && <details className="wb-agent-finished">
                <summary>Finished by agents · {data.agentFinished.length}</summary>
                <p className="wb-hint">Past seven days</p>
                <ul>{data.agentFinished.map(item => <li key={item.key}><b>{item.title}</b>
                  {item.agentLog && <small>{[item.agentLog.agent, item.agentLog.ticket, briefTimestamp(item.agentLog.at)].filter(Boolean).join(' · ')}</small>}
                  <AgentHandoff item={item}/></li>)}</ul>
              </details>}
              {data.warnings.length > 0 && <div className="wb-warnings" role="status">{data.warnings.map(note => <p key={note}>{note}</p>)}</div>}
              {appliedFeedback !== feedbackRevision && <p className="wb-revision" role="status">Feedback changed. Refresh this brief to apply it.</p>}
              <div className="wb-toolbar"><Button size="sm" variant="quiet" onClick={() => openFeedback({day:data.day})}>Give feedback</Button>
                <Link className="wb-link" to="/settings/connect#work-brief">Work connections →</Link></div>
            </div>}
    </div>
  </section>
}
