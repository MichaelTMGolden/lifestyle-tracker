import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useQuery } from '@tanstack/react-query'
import { get, send } from '../api'
import { Button, Icon, Sheet } from '../ui'
import './DashboardChat.css'

type Message = { role: 'user' | 'assistant'; content: string }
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

export function DashboardChat({ open, onClose }: { open: boolean; onClose: () => void }) {
  const [history, setHistory] = useState<Message[]>([])
  const [draft, setDraft] = useState('')
  const [pending, setPending] = useState<Message | null>(null)
  const [error, setError] = useState('')
  const activeRequest = useRef<AbortController | null>(null)
  const log = useRef<HTMLDivElement>(null)
  const input = useRef<HTMLTextAreaElement>(null)
  const status = useQuery({
    queryKey: ['assistant-status'], enabled: open, staleTime: 0, retry: false, networkMode: 'always',
    queryFn: ({ signal }) => get<Status>(endpoint + '/status', { cache: 'no-store', signal }),
  })
  const ready = !status.isError && status.data?.configured && status.data.capabilities.includes('chat')
  const content = draft.trim()
  const total = history.reduce((length, message) => length + message.content.length, content.length)
  const chatFull = history.length + 1 > messageLimit || total > historyLimit
  const canSend = ready && content.length > 0 && content.length <= userLimit && !chatFull && !pending

  useEffect(() => () => activeRequest.current?.abort(), [])
  useEffect(() => {
    if (open && ready && window.matchMedia('(pointer: fine)').matches) input.current?.focus({ preventScroll: true })
  }, [open, ready])
  useEffect(() => {
    if (open && log.current) log.current.scrollTop = log.current.scrollHeight
  }, [open, history, pending, error])

  async function submit() {
    if (!canSend || activeRequest.current) return
    const request = new AbortController()
    activeRequest.current = request
    const message: Message = { role: 'user', content }
    const messages = [...history, message]
    setPending(message)
    setError('')
    try {
      const { reply } = await send<{ reply: string }>('POST', endpoint + '/chat', { messages }, {
        cache: 'no-store', headers: { 'X-Dashboard-Action': '1' }, signal: request.signal,
      })
      if (typeof reply !== 'string' || !reply.trim()) throw new Error('The assistant returned an empty reply.')
      setHistory([...messages, { role: 'assistant', content: reply }])
      setDraft('')
    } catch (e) {
      if (!request.signal.aborted) setError(e instanceof Error ? e.message : 'Please try again.')
    } finally {
      activeRequest.current = null
      setPending(null)
    }
  }

  function newChat() {
    if (activeRequest.current) return
    setHistory([])
    setError('')
    input.current?.focus()
  }

  // Focus mode makes the app root inert. Its launcher opens this same dialog in the top layer.
  return createPortal(<Sheet open={open} onClose={onClose} title="Dashboard assistant"
    labelledBy="assistant-chat-title" className="assistant-panel">
    <div ref={log} className="assistant-log" role="log" aria-label="Conversation">
      {ready && !history.length && !pending && <p className="assistant-intro">
        Talk through a task or draft a message. Dashboard and connected-app actions are unavailable in chat.
      </p>}
      {history.map((message, index) => <ChatMessage key={index} message={message} />)}
      {pending && <><ChatMessage message={pending} /><p className="assistant-wait">Waiting for a reply…</p></>}
    </div>
    {!ready && <div className="assistant-setup">
      <p role="status">{status.isPending ? 'Checking chat availability…'
        : status.isError ? status.error.message
        : status.data.configured ? 'Chat is currently unavailable.'
        : <>Set <code>ANTHROPIC_API_KEY</code> on the dashboard server to enable chat. Dashboard and connected-app actions are unavailable in chat.</>}</p>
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
        <Button variant="quiet" disabled={!history.length || !!pending} onClick={newChat}>New chat</Button>
        <Button type="submit" variant="primary" disabled={!canSend}>{error ? 'Try again' : 'Send'}</Button>
      </div>
    </form>
  </Sheet>, document.body)
}

function ChatMessage({ message }: { message: Message }) {
  return <div className={'assistant-message assistant-message--' + message.role}>
    <span>{message.role === 'user' ? 'You' : 'Assistant'}</span>
    <p>{message.content}</p>
  </div>
}
