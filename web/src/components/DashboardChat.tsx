import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { Link } from 'react-router-dom'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { get, send } from '../api'
import { useTimer } from '../timer/useTimer'
import { workFeedbackKey } from '../workBrief'
import { Button, Icon, Sheet } from '../ui'
import { slackCitations } from './slackCitations'
import './DashboardChat.css'

type Preview = { kind: string; token: string; title: string; details: string[]; confirmLabel: string }
type Message = { role: 'user' | 'assistant'; content: string; action?: Preview; outcome?: string }
const historyText = (message: Message) => message.outcome ? `${message.content}\n${message.outcome}` : message.content
type Status = { configured: boolean; capabilities: string[] }

const endpoint = '/api/assistant'
const userLimit = 4000
const historyLimit = 48000
const messageLimit = 41

export function AssistantLauncher({ onOpen }: { onOpen: () => void }) {
  return <button type="button" className="assistant-launcher" onClick={onOpen}
    aria-haspopup="dialog" aria-label="Open assistant chat" title="Open assistant chat">
    <Icon name="chat" size={22} />
  </button>
}

export function DashboardChat({ open, onClose, onFeedbackSaved }: { open: boolean; onClose: () => void; onFeedbackSaved: () => void }) {
  const queryClient = useQueryClient()
  const { notifyChange } = useTimer()
  const [history, setHistory] = useState<Message[]>([])
  const [draft, setDraft] = useState('')
  const [pending, setPending] = useState<Message | null>(null)
  const [error, setError] = useState('')
  const [savingAction, setSavingAction] = useState(false)
  const [actionError, setActionError] = useState('')
  const actionInFlight = useRef(false)
  const activeRequest = useRef<AbortController | null>(null)
  const log = useRef<HTMLDivElement>(null)
  const input = useRef<HTMLTextAreaElement>(null)
  const status = useQuery({
    queryKey: ['assistant-status'], enabled: open, staleTime: 0, retry: false, networkMode: 'always',
    queryFn: ({ signal }) => get<Status>(endpoint + '/status', { cache: 'no-store', signal }),
  })
  const ready = !status.isError && status.data?.configured && status.data.capabilities.includes('chat')
  const content = draft.trim()
  const total = history.reduce((length, message) => length + historyText(message).length, content.length)
  const chatFull = history.length + 1 > messageLimit || total > historyLimit
  const canSend = ready && content.length > 0 && content.length <= userLimit && !chatFull && !pending && !savingAction

  useEffect(() => () => activeRequest.current?.abort(), [])
  useEffect(() => {
    if (open && ready && window.matchMedia('(pointer: fine)').matches) input.current?.focus({ preventScroll: true })
  }, [open, ready])
  useEffect(() => {
    if (open && log.current) log.current.scrollTop = log.current.scrollHeight
  }, [open, history, pending, error])

  async function submit() {
    if (!canSend || activeRequest.current || actionInFlight.current) return
    const request = new AbortController()
    activeRequest.current = request
    const message: Message = { role: 'user', content }
    const messages = [...history, message].map(m => ({
      role: m.role, content: historyText(m),
    }))
    setPending(message)
    setError('')
    setActionError('')
    try {
      const { reply, action } = await send<{ reply: string; action?: Preview }>('POST', endpoint + '/chat', { messages }, {
        cache: 'no-store', headers: { 'X-Dashboard-Action': '1' }, signal: request.signal,
      })
      if (typeof reply !== 'string' || !reply.trim()) throw new Error('The assistant returned an empty reply.')
      setHistory(previous => [...previous.map(m => m.action && !m.outcome ? { ...m, outcome: 'Superseded.' } : m),
        message, { role: 'assistant', content: reply, action }])
      setDraft('')
    } catch (e) {
      if (!request.signal.aborted) setError(e instanceof Error ? e.message : 'Please try again.')
    } finally {
      activeRequest.current = null
      setPending(null)
    }
  }

  function resolveAction(token: string, outcome: string) {
    setHistory(previous => previous.map(m => m.action?.token === token ? { ...m, outcome } : m))
  }

  async function confirmAction(action: Preview) {
    if (actionInFlight.current || activeRequest.current) return
    actionInFlight.current = true
    setSavingAction(true)
    setActionError('')
    try {
      const saved = await send<{ message: string }>('POST', endpoint + '/actions/confirm', { token: action.token }, {
        cache: 'no-store', headers: { 'X-Dashboard-Action': '1' },
      })
      resolveAction(action.token, saved.message)
      void queryClient.invalidateQueries({ queryKey: ['work-brief-agent-log-revision'] })
      if (action.kind === 'propose_log_minutes') notifyChange()
      if (action.kind === 'propose_remember_feedback') {
        onFeedbackSaved()
        void queryClient.invalidateQueries({ queryKey: workFeedbackKey })
      }
      if (action.kind === 'propose_lighten_today') window.dispatchEvent(new Event('dashboard-routine-changed'))
      if (action.kind === 'propose_add_todo' || action.kind === 'propose_lighten_today')
        for (const key of ['todos', 'today-bundle']) void queryClient.invalidateQueries({ queryKey: [key] })
    } catch (e) {
      setActionError(e instanceof Error ? e.message : 'Couldn’t save. Try again.')
    } finally {
      actionInFlight.current = false
      setSavingAction(false)
    }
  }

  function newChat() {
    if (activeRequest.current || actionInFlight.current) return
    setHistory([])
    setError('')
    setActionError('')
    input.current?.focus()
  }

  // Focus mode makes the app root inert. Its launcher opens this same dialog in the top layer.
  return createPortal(<Sheet open={open} onClose={onClose} title="Dashboard assistant"
    labelledBy="assistant-chat-title" className="assistant-panel">
    <div ref={log} className="assistant-log" role="log" aria-label="Conversation">
      {ready && !history.length && !pending && <p className="assistant-intro">
        Ask “What should I do next?”, check your practice time, or see what your agents are working on.
      </p>}
      {history.map((message, index) => <div key={index}>
        <ChatMessage message={message} />
        {message.action && <section className="assistant-preview" aria-label="Proposed change">
          <strong>{message.action.title}</strong>
          <ul>{message.action.details.map((detail, i) => <li key={i}>{detail}</li>)}</ul>
          {message.outcome ? <p role="status">{message.outcome}</p> : <>
            <div className="assistant-preview__buttons">
              <Button size="sm" variant="primary" disabled={savingAction || !!pending} onClick={() => void confirmAction(message.action!)}>
                {savingAction ? 'Saving…' : message.action.confirmLabel}
              </Button>
              <Button size="sm" variant="quiet" disabled={savingAction || !!pending} onClick={() => {
                resolveAction(message.action!.token, 'Cancelled.'); setActionError('')
              }}>Cancel</Button>
            </div>
            {actionError && <p className="assistant-error" role="alert">{actionError}</p>}
          </>}
        </section>}
      </div>)}
      {pending && <><ChatMessage message={pending} /><p className="assistant-wait">Waiting for a reply…</p></>}
    </div>
    {!ready && <div className="assistant-setup">
      <p role="status">{status.isPending ? 'Checking chat availability…'
        : status.isError ? status.error.message
        : status.data.configured ? 'Chat is currently unavailable.'
        : <>Set <code>OPENAI_API_KEY</code> on the dashboard server to enable chat. <Link to="/settings/connect#work-brief" onClick={onClose}>Connection settings</Link></>}</p>
      {!status.isPending && <Button size="sm" onClick={() => void status.refetch()} disabled={status.isFetching}>
        {status.isFetching ? 'Checking…' : 'Check again'}
      </Button>}
    </div>}
    <form className="assistant-compose" onSubmit={event => { event.preventDefault(); void submit() }}>
      {error && <p role="alert" className="assistant-error">Couldn’t get a reply. {error}</p>}
      {content.length > userLimit ? <p role="status" className="assistant-limit">Shorten your message to 4,000 characters.</p>
        : chatFull && <p role="status" className="assistant-limit">This conversation is full. Start a new chat to continue with your draft.</p>}
      <span className="ui-sr-only" id="assistant-compose-help">Press Enter to send or Shift and Enter for a new line.</span>
      <textarea ref={input} aria-label="Message" aria-describedby="assistant-compose-help" value={pending ? '' : draft} rows={2} placeholder="Message the assistant…"
        disabled={!ready} readOnly={!!pending} onChange={event => { setDraft(event.target.value); setError('') }}
        onKeyDown={event => {
          if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) {
            event.preventDefault()
            void submit()
          }
        }} />
      <div className="assistant-actions">
        <Button variant="quiet" disabled={!history.length || !!pending || savingAction} onClick={newChat}>New chat</Button>
        <Button type="submit" variant="primary" disabled={!canSend}>{error ? 'Try again' : 'Send'}</Button>
      </div>
    </form>
  </Sheet>, document.body)
}

function ChatMessage({ message }: { message: Message }) {
  return <div className={'assistant-message assistant-message--' + message.role}>
    <span>{message.role === 'user' ? 'You' : 'Assistant'}</span>
    <p>{message.role === 'assistant' ? slackCitations(message.content).map((part, index) =>
      typeof part === 'string' ? part : <a key={index} href={part.href} target="_blank" rel="noopener noreferrer">{part.label}</a>
    ) : message.content}</p>
  </div>
}
