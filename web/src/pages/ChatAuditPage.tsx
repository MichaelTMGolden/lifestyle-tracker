import { useEffect, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { get } from '../api'
import { Button, Card, Icon, Pill } from '../ui'
import { auditMatches, expires, outcomes, scopes, type AuditItem } from './chatAudit'
import './SettingsPage.css'
import './ChatAuditPage.css'

type AuditPage = { items: AuditItem[]; next: string | null }
const timestamp = new Intl.DateTimeFormat('en-IE', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit', hour12: false })

// This page owns its data only while mounted. No transcript goes into the dashboard query cache.
export default function ChatAuditPage() {
  const [page, setPage] = useState<AuditPage>({ items: [], next: null })
  const [load, setLoad] = useState<{ before: string | null } | null>({ before: null })
  const [error, setError] = useState(false)
  const [query, setQuery] = useState('')
  const [outcome, setOutcome] = useState('')
  const [conversation, setConversation] = useState<string | null>(null)
  const header = useRef<HTMLHeadingElement>(null)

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
  return <div className="st-page audit-page">
    <div className="audit-nav">
      <Link to="/settings"><Icon name="chevron" size={16}/>Settings</Link>
      <Button size="sm" icon="refresh" variant="quiet" disabled={!!load} onClick={() => fetchPage(null)}>Refresh</Button>
    </div>
    <header className="st-head">
      <h1 ref={header} tabIndex={-1}>Chat audit</h1>
      <p className="st-head__sub">Your private record of requests and replies. Each entry expires after 7 days.</p>
    </header>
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
