import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Link, useOutletContext } from 'react-router-dom'
import { dateKey } from '../../dailyPlanning'
import { Button, Card, Icon, SectionHead, Tabs } from '../../ui'
import { useWorkSetup, workBriefApi, workResultKey, workSourceNames, workSources, workTrackers, type BriefItem, type OpenFeedback } from '../../workBrief'
import './workBrief.css'

const emptyListText = {
  owe: 'No other follow-ups in this brief.',
  inProgress: 'No work in progress in this brief.',
  waiting: 'No waiting items in this brief.',
}
type BriefList = keyof typeof emptyListText

function Sources({ item }: { item: BriefItem }) {
  return <div className="wb-actions">{item.sources.map(source =>
    <a key={source.url} className="wb-link" href={source.url} target="_blank" rel="noopener noreferrer">{source.label} ↗</a>)}</div>
}

function FollowUp({ item, onFeedback }: { item: BriefItem; onFeedback: () => void }) {
  return <details className="wb-item">
    <summary><Icon name="review" size={17} /><span><b>{item.title}</b><small>{item.sources.map(s => s.label).join(' · ')}</small></span><Icon name="chevron" size={16}/></summary>
    <div className="wb-item-body"><p>{item.reason}</p><Sources item={item}/><Button size="sm" variant="quiet" onClick={onFeedback}>Feedback</Button></div>
  </details>
}

export function WorkBriefSection() {
  const { openFeedback, feedbackRevision } = useOutletContext<{ openFeedback: OpenFeedback; feedbackRevision: number }>()
  const setup = useWorkSetup()
  const [expanded, setExpanded] = useState(true)
  const [selectedList, setList] = useState<BriefList | null>(null)
  const readySources = [
    ...workSources.filter(s => setup.data?.connections[s]?.connected && setup.data.connections[s].configured),
    ...workTrackers.filter(tracker => setup.data?.trackerSetup?.[tracker]),
  ]
  const canGenerate = !!setup.data?.assistantConfigured && readySources.length > 0 && !setup.isError
  // This read is billable. Only the user's Generate / Refresh action may start it.
  // Results live in memory and never enter the offline Today bundle.
  const brief = useQuery({ queryKey: [...workResultKey, dateKey(), ...readySources],
    queryFn: async () => ({ ...await workBriefApi.generate(), feedbackRevision }),
    enabled: false, retry: false, gcTime: 30 * 60_000, networkMode: 'always' })
  const data = canGenerate ? brief.data : undefined
  const progressCount = data?.inProgress?.length ?? 0
  const list = selectedList ?? (!data?.owe.length && progressCount > 0 ? 'inProgress' : 'owe')
  const visibleItems = data?.[list] ?? []
  const generate = () => { setExpanded(true); void brief.refetch({ cancelRefetch: false }) }
  const connectLink = <Link className="wb-link" to="/settings/connect#work-brief">Work connections →</Link>
  return <section className="wb-section" aria-labelledby="wb-title">
    <SectionHead id="wb-title" title={<button type="button" className="wb-heading" aria-expanded={expanded} aria-controls="wb-body"
      onClick={() => setExpanded(!expanded)}>Work brief <Icon name="chevron" size={15}/></button>} aside={<div className="wb-actions"><span className="td-hint">{readySources.map(s => workSourceNames[s]).join(' · ')}</span>
        <button type="button" className="wb-mobile-feedback" aria-label="Give assistant feedback" aria-haspopup="dialog" onClick={() => openFeedback()}><Icon name="feedback" size={17}/></button></div>}/>
    {!expanded && <button className="wb-compact" onClick={() => setExpanded(true)}>{data?.first?.title ?? 'Open work brief'}
      {data && <small>{data.owe.length} follow-ups · {data.waiting.length} waiting{progressCount > 0 && ` · ${progressCount} in progress`}</small>}</button>}
    <div id="wb-body" hidden={!expanded}>
      {setup.isPending ? <p className="td-hint" role="status">Checking work connections…</p> :
        setup.isError ? <div className="wb-actions"><p className="td-error" role="alert">{setup.error.message}</p><Button size="sm" onClick={() => void setup.refetch()}>Retry</Button></div> :
        !canGenerate ? <Card as="div"><p className="wb-note">{!readySources.length ? 'Set up a work source in Settings to generate a brief.' : 'Your work sources are configured. Check the OpenAI setup to generate a brief.'}</p>{connectLink}</Card> :
        <>
          {readySources.length < workSources.length + (setup.data.trackerSetup ? workTrackers.length : 0) && <div className="wb-actions">{connectLink}</div>}
          {brief.error && <p className="td-error" role="alert">{brief.error.message}{data && ' Showing the previous brief.'}</p>}
          {!data ? <Card as="div"><p className="wb-note">Plan your next work block around your meetings and follow-ups from connected sources.</p>
            <div><Button size="sm" variant="primary" icon="review" disabled={brief.isFetching} onClick={generate}>{brief.isFetching ? 'Generating…' : 'Generate work brief'}</Button></div></Card> :
            <div className="wb-card">
              <div className="wb-lead" key={data.first?.key ?? 'empty'}>
                <span className="wb-kicker"><Icon name="plan" size={15}/>First work block</span>
                <h3>{data.first?.title ?? 'No new work block suggested'}</h3>
                {data.first && <><p className="wb-note">{data.first.reason}</p><div className="wb-actions">
                  <details className="wb-evidence"><summary>View sources</summary><Sources item={data.first}/></details>
                  <Button size="sm" variant="quiet" onClick={() => openFeedback({ item: data.first!, day: data.day })}>Feedback</Button>
                </div></>}
              </div>
              {data.calendarEventCount != null && <p className="td-hint">Read {data.calendarEventCount} work calendar {data.calendarEventCount === 1 ? 'event' : 'events'} for today.</p>}
              <div className="wb-followups"><Tabs<BriefList> label="Work brief list" value={list} onChange={setList}
                options={[
                  { value: 'owe', label: 'You owe · ' + data.owe.length },
                  { value: 'inProgress', label: 'In progress · ' + progressCount },
                  { value: 'waiting', label: 'Waiting on · ' + data.waiting.length },
                ]}/>
                {visibleItems.length ? visibleItems.map(item => <FollowUp key={item.key} item={item} onFeedback={() => openFeedback({item, day: data.day})}/>) :
                  <p className="td-hint wb-empty">{emptyListText[list]}</p>}
              </div>
              {data.warnings.length > 0 && <div className="wb-warnings" role="status">{data.warnings.map(note => <p key={note}>{note}</p>)}</div>}
              {data.feedbackRevision !== feedbackRevision && <p className="wb-revision" role="status">Feedback changed. Refresh this brief to apply it.</p>}
              <div className="wb-toolbar"><Button size="sm" variant="quiet" disabled={brief.isFetching} onClick={generate}>{brief.isFetching ? 'Refreshing…' : 'Refresh brief'}</Button>
                <Button size="sm" variant="quiet" onClick={() => openFeedback({day:data.day})}>Give feedback</Button></div>
            </div>}
        </>}
    </div>
  </section>
}
