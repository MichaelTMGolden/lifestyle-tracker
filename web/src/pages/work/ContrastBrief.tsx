import { useRef, useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { useNavigate, useOutletContext, useSearchParams } from 'react-router-dom'
import { GhostMark, GmailMark, Ico, SlackMark, type IconName } from '../../contrast/icons'
import { eligibleFollowUps, providerMark, todayTaskRows } from '../../contrast/present'
import { dateKey } from '../../dailyPlanning'
import { openQuestionsApi, openQuestionsKey, providerLabel, tomorrowIso, useOpenQuestions, type OpenQuestionItem } from '../../openQuestions'
import { useTodayBundle } from '../../todayData'
import { useToast } from '../../ui/hooks'
import { workResultKey, type BriefItem } from '../../workBrief'
import { Appointment } from '../plan/ContrastPlan'
import { briefTimestamp, dublinDay, dublinTime, visibleWorkMeetings } from './briefDates'
import { useWorkBrief } from './useWorkBrief'
import '../plan/contrastPlan.css'

type Item = OpenQuestionItem
type Action = 'resolve' | 'dismiss' | 'snooze' | 'reopen' | 'promote' | 'undo'
type Channel = 'All' | 'Gmail' | 'Slack'
type WorkTab = 'You owe' | 'Waiting on' | 'In progress'

function Mark({ item }: { item: Item }) {
  const logo = providerMark(item.provider)
  const mark = logo === 'gmail' ? <GmailMark /> : logo === 'slack' ? <SlackMark /> : <Ico name="chat" />
  return item.sourceUrl && /^https:\/\//i.test(item.sourceUrl) ?
    <a href={item.sourceUrl} target="_blank" rel="noopener noreferrer" aria-label={'Open source for ' + item.title}>{mark}</a> : mark
}

function channel(item: Item) {
  return providerMark(item.provider) === 'gmail' ? 'Gmail' : item.provider === 'slack' ? 'Slack' : providerLabel(item.provider)
}

function when(item: Item) {
  const asked = dublinDay(new Date(item.askedAt))
  return asked === dublinDay() ? dublinTime(item.askedAt) : tomorrowIso(asked) === dublinDay() ? 'Yesterday' : briefTimestamp(item.askedAt)
}

function Destination({ title, note, icon, go }: { title: string; note?: string | null; icon?: IconName; go: () => void }) {
  return <button className="dest" onClick={go}>{icon && <Ico name={icon} size={19} />}<span className="grow">
    {title}{note && <small>{note}</small>}</span><Ico name="right" /></button>
}

export default function ContrastBrief() {
  const { openChat, openOweChat } = useOutletContext<{ openChat: () => void; openOweChat: (key: string) => void }>()
  const toast = useToast()
  const cache = useQueryClient()
  const navigate = useNavigate()
  const [params] = useSearchParams()
  const provider = useOpenQuestions()
  const brief = useWorkBrief()
  const today = useTodayBundle()
  const [filter, setFilter] = useState<Channel>('All')
  const [tab, setTab] = useState<WorkTab>('You owe')
  const [showReviewed, setReviewed] = useState(false)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  const [links, setLinks] = useState<Record<number, number | undefined>>({})
  const ids = useRef(new Map<number, string>())
  const working = useRef(false)
  const data = brief.data
  const bundle = provider.data
  const completeBrief = () => navigate('/brief?view=full')
  const detail = (item: Item) => navigate('/brief?question=' + item.id)
  const link = (item: Item) => item.promotedTodoId !== undefined ? item.promotedTodoId : links[item.id]
  const active = eligibleFollowUps(bundle?.items ?? [], dateKey()).filter(item => !link(item))
  const visible = active.filter(item => filter === 'All' || channel(item) === filter)
  const all = [...(bundle?.items ?? []), ...(bundle?.snoozedItems ?? []), ...(bundle?.recentlyResolved ?? [])]
  const reviewed = all.filter(item => item.status !== 'open' || link(item))
  const current = all.find(item => item.id === Number(params.get('question')))
  const day = data?.day ?? dublinDay()
  const latest = bundle?.providers.filter(p => p.lastCheckedAt && providerMark(p.provider) !== 'other').map(p => p.lastCheckedAt!).sort().at(-1)
  const calendar = data && visibleWorkMeetings(data.workCalendar, day, new Date())
  const tasks = today.data && todayTaskRows(today.data.todos, today.data.dailyTodos, dateKey()).filter(task => !task.done)
  const work = tab === 'You owe' ? data?.owe.filter(item => item.key !== data.first?.key) : tab === 'Waiting on' ? data?.waiting : data?.inProgress

  async function act(item: Item, action: Action) {
    if (working.current) return
    working.current = true
    setPending(true)
    setError('')
    try {
      if (action === 'promote') {
        const requestId = ids.current.get(item.id) ?? crypto.randomUUID()
        ids.current.set(item.id, requestId)
        const result = await openQuestionsApi.promoteToday(item.id, { requestId, expectedUpdatedAt: item.updatedAt })
        ids.current.delete(item.id)
        if (result.outcome === 'reversed') throw new Error('Already undone. Review the refreshed follow-up.')
        setLinks(state => ({ ...state, [item.id]: result.todoId ?? undefined }))
        toast.show({ message: result.outcome === 'existing' ? 'Already in Plan.' : 'Added to today.' })
      } else if (action === 'undo') {
        await openQuestionsApi.undoPromote(item.id, link(item))
        setLinks(state => ({ ...state, [item.id]: undefined }))
        toast.show({ message: 'Task promotion undone.' })
      } else {
        await openQuestionsApi.triage(item.id, { action, snoozeUntil: action === 'snooze' ? tomorrowIso(dublinDay()) : undefined })
        toast.show({ message: { snooze: 'Snoozed until tomorrow.', resolve: 'Marked handled.', dismiss: 'Dismissed.', reopen: 'Reopened.' }[action] })
      }
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not update this follow-up.') }
    finally {
      await Promise.all([openQuestionsKey, workResultKey, ['day-plan'], ['todos'], ['today-bundle']]
        .map(queryKey => cache.invalidateQueries({ queryKey })))
      setPending(false)
      working.current = false
    }
  }

  const questionError = provider.error && <p role="alert">Couldn’t load the latest questions. <button className="link" onClick={() => void provider.refetch()}>Retry</button></p>
  if (params.has('question')) {
    if (!current) return provider.isPending ? <p role="status">Loading follow-up…</p> :
      <>{questionError}<p>This follow-up is unavailable. <button className="link" onClick={completeBrief}>Open full brief</button></p></>
    const taskId = link(current)
    const draft = () => {
      openChat()
      const prompt = `Help me draft a concise reply to ${current.senderName}'s ${providerLabel(current.provider)} ${current.kind}: "${current.title}"`
      window.setTimeout(() => window.dispatchEvent(new CustomEvent('ghostie-prefill', { detail: prompt })), 30)
    }
    return <div className="pageWidth plan-width">
      <div className="heading"><h1>Follow-up</h1></div>
      {questionError}
      <div className="stack sep">
        <div className="line"><Mark item={current} /><div><b>{current.senderName}</b>
          <div className="meta">{[channel(current), current.channelName, when(current)].filter(Boolean).join(' · ')}</div>
        </div></div>
        <h2>{current.title}</h2>
        <p className="message-quote">{current.quote ? '“' + current.quote + '”' : current.summary}</p>
        <div className="meta">{current.whyMine || (current.quote && current.summary)}</div>
        {error && <p role="alert">{error}</p>}
        {taskId ? <>
          <button className="primary" onClick={() => navigate('/tasks?edit=' + taskId)}>View task</button>
          <button className="quiet" disabled={pending} onClick={() => void act(current, 'undo')}>Undo adding task</button>
        </> : current.status === 'open' ? <>
          <button className="primary" disabled={pending} onClick={() => void act(current, 'promote')}><Ico name="plus" />Add to today</button>
          <button className="outline" onClick={draft}><GhostMark />Draft reply with Ghostie</button>
          <div className="wrap">
            <button className="subtle" disabled={pending} onClick={() => void act(current, 'resolve')}>Handled</button>
            <button className="outline" disabled={pending} onClick={() => void act(current, 'snooze')}>Snooze tomorrow</button>
            <button className="quiet" disabled={pending} onClick={() => void act(current, 'dismiss')}>Not mine</button>
          </div>
        </> : <button className="primary" disabled={pending} onClick={() => void act(current, 'reopen')}>Reopen question</button>}
      </div>
    </div>
  }

  const workRow = (item: BriefItem, first = false) => <Destination key={item.key}
    title={first ? 'First work block' : item.title} note={first ? item.title : item.requestedBy || item.reason} icon={first ? 'flag' : undefined}
    go={() => tab === 'You owe' ? openOweChat(item.key) : completeBrief()} />
  const date = new Date(day + 'T12:00:00Z').toLocaleDateString('en-IE', { weekday: 'long', month: 'long', day: 'numeric', timeZone: 'Europe/Dublin' })
  const checked = latest && (dublinDay(new Date(latest)) === dublinDay() ? dublinTime(latest) : briefTimestamp(latest))
  return <>
    <div className="heading"><h1>Daily brief</h1></div>
    <div className="meta"><button className="brief-time" onClick={completeBrief} title="Open the full brief, feedback and sync details" aria-label="Full brief and sync details">
      {[(day !== dublinDay() && 'Last saved'), date, checked && 'Checked at ' + checked].filter(Boolean).join(' · ')}
    </button></div>
    {questionError}
    {brief.error && <p role="alert">{brief.error.message} <button className="link" onClick={() => void brief.refetch()}>Retry</button></p>}
    {error && <p role="alert">{error}</p>}
    <div className="cols paneGrid sep">
      <section data-zone="brief" aria-label="Open questions">
        <div className="heading section"><h2><Ico name="chat" size={20} />Open questions</h2>{bundle && <span className="badge">{active.length}</span>}</div>
        <div className="pick" role="group" aria-label="Source">{(['All', 'Slack', 'Gmail'] as const).map(c =>
          <button key={c} aria-pressed={c === filter} onClick={() => setFilter(c)}>{c}</button>)}</div>
        {bundle?.warnings.map((msg, i) => <p role="status" key={i}>{msg}</p>)}
        {provider.isPending && <p role="status">Checking open questions…</p>}
        <div className="sep">{visible.map(item => <div key={item.id} className="line rule follow">
          <Mark item={item} />
          <button className="grow text" onClick={() => detail(item)}>{item.title}<small>{[item.senderName, channel(item), when(item)].filter(Boolean).join(' · ') + ' '}<Ico name="right" size={11} /></small></button>
          <button className="link" aria-label={'Add to today · ' + item.title} disabled={pending} onClick={() => void act(item, 'promote')}><Ico name="plus" size={14} />Today</button>
        </div>)}
        {bundle && !visible.length && <div className="meta">No open questions here.</div>}</div>
        {!!reviewed.length && <button className="link" aria-expanded={showReviewed} onClick={() => setReviewed(!showReviewed)}>{showReviewed ? 'Hide' : 'Show'} reviewed · {reviewed.length}</button>}
        {showReviewed && reviewed.map(item => <Destination key={item.id} title={item.title} icon="chat" go={() => detail(item)}
          note={link(item) ? 'Added to Plan' : item.status === 'promised_followup' ? 'Promised' : item.status === 'answered' ? 'Handled' : item.status === 'snoozed' ? 'Snoozed' : 'Dismissed'} />)}
      </section>
      <section data-zone="plan" aria-label="Work brief">
        <div className="heading section"><h2><Ico name="list" size={20} />Work brief</h2></div>
        <div className="pick" role="group" aria-label="Work brief list">{(['You owe', 'Waiting on', 'In progress'] as const).map(name =>
          <button key={name} aria-pressed={name === tab} onClick={() => setTab(name)}>{name}</button>)}</div>
        <div className="sep">
          {brief.isPending && <p role="status">Loading work brief…</p>}
          {tab === 'You owe' && data?.first && workRow(data.first, true)}
          {work?.map(item => workRow(item))}
          {brief.isSuccess && (!work?.length && (tab !== 'You owe' || !data?.first)) && <div className="meta">{data ? 'Nothing outstanding.' : 'No saved work brief.'}</div>}
        </div>
        <div className="heading section"><h2>Meetings</h2></div>
        {today.data?.schedule.events.map(event => <Appointment key={event.id} event={event} />)}
        {calendar?.meetings.map((m, i) => <div key={i} className="calendar"><Ico name="cal" size={15} /><b>{dublinTime(m.startsAt)}</b>{m.title}{m.tentative && ' · Tentative'}</div>)}
        {calendar?.notice && (data?.workCalendar || !today.data?.schedule.events.length) && <div className="meta">{calendar.notice}</div>}
        {today.error && <p role="alert">Couldn’t load today’s schedule. <button className="link" onClick={() => void today.refetch()}>Retry</button></p>}
        <div className="heading section"><h2>Personal</h2></div>
        <Destination icon="cal" title="Today’s plan" note={tasks && tasks.length + (tasks.length === 1 ? ' task left' : ' tasks left')} go={() => navigate('/tasks')} />
        <Destination icon="target" title="Goals" note="Hour targets, milestones and your goal library" go={() => navigate('/goals')} />
        <Destination icon="habit" title="Habits" go={() => navigate('/habits')} />
      </section>
    </div>
  </>
}
