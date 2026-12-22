import { useEffect, useRef, useState } from 'react'
import { Link, useLocation } from 'react-router-dom'
import { get } from '../api'
import { Button, Card, Icon, Pill } from '../ui'
import { useContrast } from '../contrast/release'
import { Ico } from '../contrast/icons'
import { auditMatches, expires, outcomes, scopes, type AuditItem } from './chatAudit'
import { useWeeklyChatReview } from './useWeeklyChatReview'
import { reportHeadline, reviewHeadline, reviewTarget, type Report, type ReviewState } from './weeklyChatReview'
import { briefTimestamp } from './work/briefDates'
import './SettingsPage.css'
import './ChatAuditPage.css'
import './contrastSettings.css'

type AuditPage = { items: AuditItem[]; next: string | null }
const timestamp = new Intl.DateTimeFormat('en-IE', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit', hour12: false })
const dublinDate = new Intl.DateTimeFormat('en-IE', { timeZone: 'Europe/Dublin', day: 'numeric', month: 'short' })

function ReviewFindings({ report, previous }: { report: Report; previous: boolean }) {
  const { findings, total, analyzed, partial } = report
  return <>
    <div className="audit-meta">
      {previous && <b>Previous report</b>}
      <span>{dublinDate.format(new Date(report.from))} – {dublinDate.format(new Date(report.to))}</span>
      <span>· {analyzed} of {total} {total === 1 ? 'entry' : 'entries'} reviewed</span>
      {previous && partial && <Pill tone="warn">Partial</Pill>}
    </div>
    {partial && <small>Only part of the week was available for analysis. Some patterns may be missing.</small>}
    {findings.map((item, index) => <article key={index} className="audit-finding">
      <div className="audit-meta">
        {!index && <Pill tone="accent">Top suggestion</Pill>}
        <span>{item.category}</span>
        <span>· {item.requests} {item.requests === 1 ? 'request' : 'requests'}</span>
      </div>
      <h2>{item.title}</h2>
      <p>{item.issue}</p>
      <small>Example · {item.example}</small>
      <p className="audit-suggestion">{item.suggestion}</p>
    </article>)}
    <small>Prepared <time dateTime={report.createdAt}>{briefTimestamp(report.createdAt)}</time></small>
  </>
}

function ChatReviews({ data }: { data: ReviewState }) {
  const { hash, key } = useLocation()
  const target = reviewTarget(hash, data)
  const manual = data.manualReport
  // Wait for the chat dialog to close and the layout to restore page focus.
  // A new navigation key also covers re-opening a collapsed review at the same URL.
  useEffect(() => {
    if (!target) return
    const frame = requestAnimationFrame(() => {
      const section = document.getElementById(target) as HTMLDetailsElement | null
      if (!section) return
      section.open = true
      section.querySelector('summary')?.focus({ preventScroll: true })
      section.scrollIntoView({ block: 'start' })
    })
    return () => cancelAnimationFrame(frame)
  }, [target, key])
  return <Card flush aria-label="Weekly chat review">
    {manual && <details className="audit-item audit-review" id="manual-review" open={target === 'manual-review'}>
      <summary>
        <span className="audit-meta"><strong>Latest on-demand review</strong>
          <time dateTime={manual.createdAt}>{briefTimestamp(manual.createdAt)}</time>
          {manual.partial && <Pill tone="warn">Partial</Pill>}
        </span>
        <span className="audit-request" data-preview={!!manual.findings.length}>{reportHeadline(manual)}</span>
        <Icon name="chevron" size={18} />
      </summary>
      <div className="audit-reply">
        <ReviewFindings report={manual} previous={false} />
        <small>The next completed weekly review replaces this preview.</small>
      </div>
    </details>}
    <details className="audit-item audit-review" id="weekly-review" open={target === 'weekly-review'}>
      <summary>
        <span className="audit-meta"><strong>Weekly chat review</strong>
          {data.status === 'ready' && !!data.report?.findings.length && <span>· {data.report.findings.length}
            {data.report.findings.length === 1 ? ' suggestion' : ' suggestions'}</span>}
          {data.status === 'ready' && data.report?.partial && <Pill tone="warn">Partial</Pill>}
        </span>
        <span className="audit-request" data-preview={data.enabled && data.status === 'ready' && !!data.report?.findings.length}>
          {reviewHeadline(data)}
        </span>
        {data.enabled && <small>Next · <time dateTime={data.nextRun}>{briefTimestamp(data.nextRun)}</time></small>}
        <Icon name="chevron" size={18} />
      </summary>
      <div className="audit-reply">
        {data.report && <ReviewFindings report={data.report} previous={data.status !== 'ready'} />}
        <small>{data.enabled ? 'Every Monday at 9 am Dublin time, the dashboard reviews up to 150 entries from the past seven days with OpenAI. It masks common credentials and contact details before sending excerpts. Suggestions are for review only. For a preview, ask the assistant “Review my chats”.'
          : 'Automatic analysis with OpenAI is currently off. Your chat audit remains available.'}</small>
      </div>
    </details>
  </Card>
}

// This page owns its data only while mounted. No transcript goes into the dashboard query cache.
export default function ChatAuditPage() {
  const contrast = useContrast()
  const { hash } = useLocation()
  const [page, setPage] = useState<AuditPage>({ items: [], next: null })
  const [load, setLoad] = useState<{ before: string | null } | null>({ before: null })
  const [error, setError] = useState(false)
  const [query, setQuery] = useState('')
  const [outcome, setOutcome] = useState('')
  const [conversation, setConversation] = useState<string | null>(null)
  const header = useRef<HTMLHeadingElement>(null)
  const weekly = useWeeklyChatReview('full')

  useEffect(() => {
    if (!load) return
    const request = new AbortController()
    const params = new URLSearchParams({ limit: '50' })
    if (load.before) params.set('before', load.before)
    get<AuditPage>(`/api/assistant/audit?${params}`, { cache: 'no-store', signal: request.signal })
      .then(result => {
        if (request.signal.aborted) return
        const now = Date.now()
        const fresh = result.items.filter(item => expires(item) > now)
        setPage(previous => ({ items: load.before ? [...previous.items, ...fresh] : fresh, next: result.next }))
        setLoad(null)
      }).catch(() => {
        if (request.signal.aborted) return
        setError(true)
        setLoad(null)
      })
    return () => request.abort()
  }, [load])

  useEffect(() => {
    if (!page.items.length) return
    function prune() {
      const now = Date.now()
      setPage(old => ({ ...old, items: old.items.filter(item => expires(item) > now) }))
    }
    const oldest = page.items[page.items.length - 1]
    const timer = window.setTimeout(prune, Math.max(0, expires(oldest) - Date.now()))
    document.addEventListener('visibilitychange', prune)
    window.addEventListener('pageshow', prune)
    return () => {
      window.clearTimeout(timer)
      document.removeEventListener('visibilitychange', prune)
      window.removeEventListener('pageshow', prune)
    }
  }, [page.items])

  function fetchPage(before: string | null) {
    if (!before) setPage({ items: [], next: null })
    setError(false)
    setLoad({ before })
  }

  function showChat(id: string | null) {
    setQuery('')
    setOutcome('')
    setConversation(id)
    header.current?.focus()
  }

  const matches = auditMatches(page.items, query, outcome, conversation)
  if (contrast) {
    const data = weekly.data
    const hasReview = data && (data.report?.findings.length || data.manualReport || reviewTarget(hash, data))
    return <div data-page="audit" className="settings-view settings-narrow">
      <div className="heading"><h1 ref={header} tabIndex={-1}>Chat audit</h1></div>
      <details className="audit-tools">
        <summary className="meta">{'Last seven days · ' + (conversation ? 'This chat' : outcome ? outcomes[outcome as AuditItem['outcome']] : 'Chat history')}</summary>
        <div className="entry stack sep">
          <div className="meta">Each entry expires after 7 days.</div>
          <label>Filter by outcome<select value={outcome} onChange={event => setOutcome(event.target.value)}>
            <option value="">All outcomes</option>
            {Object.entries(outcomes).map(([v,n]) => <option key={v} value={v}>{n}</option>)}
          </select></label>
          <div className="space">
            <span className="meta" role="status">{matches.length} of {page.items.length} loaded · Newest first</span>
            <button type="button" className="outline" disabled={!!load} onClick={() => { fetchPage(null); void weekly.refetch() }}>Refresh</button>
          </div>
        </div>
      </details>
      <div className="heading section"><h2>Weekly review</h2></div>
      {weekly.isPending && <div className="meta" role="status">Loading weekly review…</div>}
      {weekly.error && <p className="warn" role="alert">Couldn’t load the latest weekly review.
        <button className="link" onClick={() => void weekly.refetch()}>Try again</button></p>}
      {data && (hasReview ? <ChatReviews data={data} /> :
        <details className="audit-tools">
          <summary className="meta">{data.status === 'ready' && data.enabled ? 'No pending suggestions.' : reviewHeadline(data)}</summary>
          <ChatReviews data={data} />
        </details>)}
      <div className="heading section"><h2>Recent requests</h2></div>
      <input type="search" placeholder="Search requests" aria-label="Search requests" autoComplete="off" spellCheck={false}
        value={query} onChange={event => setQuery(event.target.value)} />
      {(query || outcome || conversation) && <div className="space">
        <div className="meta" role="status">{matches.length} of {page.items.length} loaded</div>
        <button className="link" onClick={() => showChat(null)}>{conversation ? 'All chats' : 'Clear filters'}</button>
      </div>}
      {load && <div className="meta" role="status">Loading requests…</div>}
      {matches.map(item => <details className="audit-detail" key={item.id}>
        <summary className="dest">
          <Ico name="chat" size={19} />
          <span className="grow" dir="auto">{item.request}<small>{item.outcome === 'replied' ? 'Answered' : outcomes[item.outcome]}</small></span>
          <Ico name="right" />
        </summary>
        <div className="entry stack">
          <small><time dateTime={item.at}>{timestamp.format(new Date(item.at))}</time> · {scopes[item.scope]}</small>
          <strong>{item.outcome === 'failed' && !item.confirmation ? 'Error' : 'Assistant'}</strong>
          <p dir="auto">{item.reply}</p>
          {item.action && <small>{item.action.replace(/^propose_/, '').replaceAll('_', ' ')}</small>}
          {item.confirmation && <small>
            {item.confirmation === 'applied' ? 'Confirmed' : 'Confirmation failed'}
            {item.confirmedAt && <time dateTime={item.confirmedAt}> · {timestamp.format(new Date(item.confirmedAt))}</time>}
          </small>}
          {!conversation && item.conversationId && <button className="outline" onClick={() => showChat(item.conversationId!)}>Show this chat</button>}
        </div>
      </details>)}
      {!load && !error && !matches.length && <div className="meta sep" role="status">
        {page.items.length || page.next ? 'No matching requests in the entries loaded.' : 'No requests in the last 7 days.'}
      </div>}
      {error && <p className="warn" role="alert">Couldn’t load the audit.
        <button className="link" onClick={() => fetchPage(page.next)}>Try again</button></p>}
      {page.next && !error && <button className="outline block" disabled={!!load} onClick={() => fetchPage(page.next)}>Load older requests</button>}
    </div>
  }
  return <div className="st-page audit-page">
    <div className="audit-nav">
      <Link to="/settings"><Icon name="chevron" size={16}/>Settings</Link>
      <Button size="sm" icon="refresh" variant="quiet" disabled={!!load} onClick={() => {
        fetchPage(null)
        void weekly.refetch()
      }}>Refresh</Button>
    </div>
    <header className="st-head">
      <h1 ref={header} tabIndex={-1}>Chat audit</h1>
      <p className="st-head__sub">Your private record of requests and replies. Each entry expires after 7 days.</p>
    </header>
    {weekly.data && <ChatReviews data={weekly.data} />}
    {weekly.error && <p className="st-error" role="alert">Couldn’t load the latest weekly review.{' '}
      <Button size="sm" variant="quiet" onClick={() => void weekly.refetch()}>Try again</Button></p>}
    {weekly.isPending && <p className="st-muted" role="status">Loading weekly review…</p>}
    <div className="audit-filters">
      <input type="search" className="st-input" placeholder="Search requests and replies" aria-label="Search loaded requests and replies"
        autoComplete="off" spellCheck={false} value={query} onChange={event => setQuery(event.target.value)} />
      <select className="st-input" aria-label="Filter by outcome" value={outcome} onChange={event => setOutcome(event.target.value)}>
        <option value="">All outcomes</option>
        {Object.entries(outcomes).map(([key, text]) => <option key={key} value={key}>{text}</option>)}
      </select>
    </div>
    <div className="audit-status">
      <p className="st-muted" role="status">{load ? 'Loading requests…' : error ? '' :
        `${matches.length} of ${page.items.length} loaded${conversation ? ' · This chat' : ''} · Newest first`}</p>
      {(query || outcome || conversation) &&
        <Button size="sm" variant="quiet" onClick={() => showChat(null)}>{conversation ? 'All chats' : 'Clear filters'}</Button>}
    </div>
    {matches.length > 0 && <Card flush aria-label="Assistant requests">
      {matches.map(item => <details className="audit-item" key={item.id}>
        <summary>
          <span className="audit-meta">
            <time dateTime={item.at}>{timestamp.format(new Date(item.at))}</time>
            <span>{scopes[item.scope]}</span>
            <Pill tone={item.outcome === 'applied' ? 'good' : item.outcome === 'failed' || item.outcome === 'unsupported' ? 'warn' : undefined}>
              {outcomes[item.outcome]}
            </Pill>
          </span>
          <span className="audit-request" dir="auto"><span className="ui-sr-only">You asked </span>{item.request}</span>
          <Icon name="chevron" size={18} />
        </summary>
        <div className="audit-reply">
          <strong>{item.outcome === 'failed' && !item.confirmation ? 'Error' : 'Assistant'}</strong>
          <p dir="auto">{item.reply}</p>
          {item.action && <small>{item.action.replace(/^propose_/, '').replaceAll('_', ' ')}</small>}
          {item.confirmation && <small className={'audit-confirmation audit-confirmation--' + item.confirmation}>
            {item.confirmation === 'applied' ? 'Confirmed' : 'Confirmation failed'}
            {item.confirmedAt && <time dateTime={item.confirmedAt}> · {timestamp.format(new Date(item.confirmedAt))}</time>}
          </small>}
          {!conversation && item.conversationId && <Button variant="quiet" size="sm" icon="chat"
            onClick={() => showChat(item.conversationId!)}>Show this chat</Button>}
        </div>
      </details>)}
    </Card>}
    {!load && !error && !matches.length && <Card as="div">
      <p className="st-muted">{page.items.length || page.next ? 'No matching requests in the entries loaded.' :
        'No requests in the last 7 days. New messages will appear here after you send them.'}</p>
    </Card>}
    {error && <p className="st-error" role="alert">Couldn’t load the audit.{' '}
      <Button size="sm" variant="quiet" onClick={() => fetchPage(page.next)}>Try again</Button></p>}
    {page.next && !error && <Button block disabled={!!load} onClick={() => fetchPage(page.next)}>Load older requests</Button>}
  </div>
}
