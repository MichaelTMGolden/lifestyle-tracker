import { useState } from 'react'
import { useIsMutating, useMutation, useQueryClient } from '@tanstack/react-query'
import { Link, useOutletContext, useSearchParams } from 'react-router-dom'
import { useContrast } from '../contrast/release'
import ContrastBrief from './work/ContrastBrief'
import { Button, Card, Icon } from '../ui'
import { openQuestionsKey } from '../openQuestions'
import { workBriefApi, workResultKey, type FeedbackContext } from '../workBrief'
import { briefTimestamp, dublinDay, dublinTime } from './work/briefDates'
import { BriefSyncDetails } from './work/BriefSyncDetails'
import { OpenQuestionsSection } from './work/OpenQuestionsSection'
import { PersonalBriefSection } from './work/PersonalBriefSection'
import { BriefSchedule } from './work/BriefSchedule'
import { WorkBriefSection } from './work/WorkBriefSection'
import { tickMutationKey, useWorkBrief } from './work/useWorkBrief'
import { useWeeklyChatReview } from './useWeeklyChatReview'
import { reviewLink } from './weeklyChatReview'
import './work/workBrief.css'

const longDate = new Intl.DateTimeFormat('en-IE', {
  weekday: 'long', day: 'numeric', month: 'long', timeZone: 'Europe/Dublin',
})

export default function BriefPage() {
  const contrast = useContrast()
  const [params] = useSearchParams()
  return contrast && params.get('view') !== 'full' ? <ContrastBrief /> : <FullBrief />
}

function FullBrief() {
  const { feedbackRevision, openFeedback, openChat } = useOutletContext<{
    feedbackRevision: number
    openFeedback?: (context?: FeedbackContext) => void
    openChat?: () => void
  }>()
  const [appliedFeedback, setAppliedFeedback] = useState(feedbackRevision)
  const brief = useWorkBrief()
  const review = useWeeklyChatReview('summary')
  const reviewLabel = reviewLink(review.data)
  const cache = useQueryClient()
  const ticking = useIsMutating({ mutationKey: tickMutationKey })
  const refresh = useMutation({
    mutationFn: workBriefApi.generate,
    onMutate: () => feedbackRevision,
    retry: false, networkMode: 'always',
    onSuccess: async (result, _variables, revision) => {
      await cache.cancelQueries({ queryKey: workResultKey })
      cache.setQueryData(workResultKey, result)
      setAppliedFeedback(revision)
      void cache.invalidateQueries({ queryKey: ['today-bundle'] })
      void cache.invalidateQueries({ queryKey: openQuestionsKey })
      void review.refetch()
    },
  })
  const data = brief.data
  const today = dublinDay()
  const day = data?.day ?? today
  const updated = data?.refreshedAt
  return <div className="wb-section">
    <header className="wb-heading">
      <div>
        <Link to="/"><Icon name="today" size={17}/> Today</Link>
        <div style={{ display: 'inline-flex', gap: 12, alignItems: 'center' }}>
          {openFeedback && <button type="button" onClick={() => openFeedback()} aria-label="Give feedback on brief"><Icon name="feedback" size={16}/> Feedback</button>}
          <button type="button" disabled={!!ticking || refresh.isPending} onClick={() => refresh.mutate()}
            aria-label="Refresh brief"><Icon name="refresh" size={16}/> {refresh.isPending ? 'Refreshing…' : 'Refresh'}</button>
        </div>
      </div>
      <h1>Daily brief</h1>
      <p>{day !== today && 'Last saved · '}<time dateTime={day}>{longDate.format(new Date(day + 'T12:00:00Z'))}</time>
        {updated ? <> · Updated <time dateTime={updated} title={briefTimestamp(updated)}>{dublinTime(updated)}</time></> :
          data && ' · Agent activity'}
      </p>
      {reviewLabel && <Link to="/settings/chat-audit#weekly-review">
        <Icon name="chat" size={16}/> {reviewLabel} <Icon name="chevron" size={16}/>
      </Link>}
    </header>
    {brief.error && <div className="wb-actions">
      <p className="wb-error" role="alert">{brief.error.message}{data && ' Showing the last saved brief.'}</p>
      <Button size="sm" variant="quiet" onClick={() => void brief.refetch()}>Retry loading</Button>
    </div>}
    {refresh.error && <p className="wb-error" role="alert">{refresh.error.message}{data && ' Showing the last saved brief.'}</p>}
    <OpenQuestionsSection onAskGhostie={openChat ? prompt => {
      openChat()
      window.setTimeout(() => window.dispatchEvent(new CustomEvent('ghostie-prefill', { detail: prompt })), 30)
    } : undefined} />
    {!data && brief.isPending && <p className="wb-hint" role="status">Loading the daily brief…</p>}
    {!data && brief.isSuccess && <Card as="div"><p className="wb-note">Your morning sweep runs at 7:30 am Dublin time with 3-hour delta checks until 22:00. Choose Refresh to prepare the full brief now.</p></Card>}
    {data && appliedFeedback !== feedbackRevision && <p className="wb-revision" role="status">Feedback changed. Refresh this brief to apply it.</p>}
    {data && <WorkBriefSection data={data} refreshing={refresh.isPending}/>}
    <BriefSchedule brief={data}/>
    {data?.personal && <PersonalBriefSection data={data.personal} day={day}/>}
    {data && <BriefSyncDetails warnings={data.warnings} questionScan={data.questionScan}/>}
    {data && <p className="wb-hint">07:30 morning sweep · 3-hour delta checks through 22:00 Dublin time</p>}
  </div>
}
