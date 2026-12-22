import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { Link } from 'react-router-dom'
import { useIsMutating, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, get, send, type ApiError } from '../api'
import { useTimer } from '../timer/useTimer'
import { openQuestionsKey } from '../openQuestions'
import { oweDetailKey, workBriefApi, workFeedbackKey, workResultKey, type BriefItem } from '../workBrief'
import { Button, Icon, Sheet } from '../ui'
import { workCitations } from './workCitations'
import type { FeedbackContext } from '../workBrief'
import { OweItemContext, SuggestedPromise } from './OweItemContext'
import { acceptsSuggestedPromise, trackedSuggestion } from './promiseSuggestion'
import { FocusGoalContext } from './FocusGoalContext'
import { ArchiveSelection, InboxResults, type PersonalInbox } from './PersonalInbox'
import { focusGoalKey, focusGoalScope, getFocusGoals, refreshFocusGoals, type FocusGoalScope } from './focusGoalChat'
import './DashboardChat.css'

type Preview = { kind: string; token: string; title: string; details: string[]; confirmLabel: string }
type ReplyExtras = { action?: Preview; suggestedPromise?: string; personalInbox?: PersonalInbox; reviewReady?: boolean }
type Message = ReplyExtras & { role: 'user' | 'assistant'; content: string; outcome?: string; requestId?: string; writing?: boolean }
// Writing challenge replies link straight to the current exercise in Ghostie Writing.
const WRITING_STEP = 'propose_complete_challenge_step'
function historyText(message: Message) {
  // Keep the private analysis out of subsequent model requests.
  if (message.reviewReady) return 'The chat review is available in Chat audit.'
  return message.outcome ? `${message.content}\n${message.outcome}` : message.content
}
type Status = { configured: boolean; capabilities: string[] }

const endpoint = '/api/assistant'
const userLimit = 4000
const historyLimit = 48000
const messageLimit = 41

export function AssistantLauncher({ onOpen }: { onOpen: () => void }) {
  return <button type="button" className="assistant-launcher" onClick={onOpen}
    aria-haspopup="dialog" aria-label="Open assistant chat" title="Open assistant chat">
    <Icon name="ghost" size={24} />
  </button>
}

import { GhostMark } from '../contrast/icons'
import { ghostieDraftScope, readGhostieDraft, suggestionChoice, writeGhostieDraft } from './ghostieDraft'

export function DashboardChat({ open, oweItemKey, goalHabitId, onClose, onFeedbackSaved, onOpenFeedback, inline }: {
  inline?: boolean
  open: boolean; oweItemKey?: string; goalHabitId?: number; onClose: () => void; onFeedbackSaved: () => void
  onOpenFeedback?: (context: FeedbackContext) => void
}) {
  const queryClient = useQueryClient()
  const { notifyChange } = useTimer()
  const [history, setHistory] = useState<Message[]>([])
  const conversation = useRef<string | null>(null)
  const draftScopeKey = ghostieDraftScope(oweItemKey, goalHabitId)
  const [draft, setDraft] = useState(() => readGhostieDraft(draftScopeKey))
  const [pending, setPending] = useState<Message | null>(null)
  const [error, setError] = useState('')
  const [savingAction, setSavingAction] = useState(false)
  const [actionError, setActionError] = useState('')
  const actionInFlight = useRef(false)
  const activeRequest = useRef<AbortController | null>(null)
  const submitted = useRef<{ content: string; id: string; previousRequestId?: string; focusGoal?: FocusGoalScope } | null>(null)
  const draftScope = useRef<FocusGoalScope | undefined>(undefined)
  const log = useRef<HTMLDivElement>(null)
  const latest = useRef<HTMLDivElement>(null)
  const inboxRevision = useRef(0)
  const input = useRef<HTMLTextAreaElement>(null)
  const status = useQuery({
    queryKey: ['assistant-status'], enabled: open, staleTime: 0, retry: false, networkMode: 'always',
    queryFn: ({ signal }) => get<Status>(endpoint + '/status', { cache: 'no-store', signal }),
  })
  const ready = !status.isError && status.data?.configured && status.data.capabilities.includes('chat')
  const habits = useQuery({ queryKey: ['habits'], queryFn: api.habits, enabled: !!inline && open && !!ready, staleTime: 60_000 })
  const practice = habits.data?.find(h => h.tracksTime && h.showInQuickActions)?.name.trim()
  const detail = useQuery({ queryKey: oweDetailKey(oweItemKey ?? ''), enabled: !!oweItemKey && open, staleTime: 0, retry: false,
    networkMode: 'always', queryFn: ({ signal }) => workBriefApi.oweDetail(oweItemKey!, signal) })
  const goalDetail = useQuery({ queryKey: focusGoalKey(goalHabitId ?? 0), enabled: goalHabitId != null && open,
    staleTime: 0, retry: false, networkMode: 'always', queryFn: ({ signal }) => getFocusGoals(goalHabitId!, signal) })
  const canChat = ready && (goalHabitId == null || goalDetail.isSuccess)
  const changingGoal = useIsMutating({ mutationKey: focusGoalKey(goalHabitId ?? 0) }) > 0
  const content = draft.trim()
  const total = history.reduce((length, message) => length + historyText(message).length, content.length)
  const chatFull = history.length + 1 > messageLimit || total > historyLimit
  const canCompose = canChat && !changingGoal && content.length <= userLimit && !chatFull && !pending && !savingAction
  const canSend = canCompose && content.length > 0

  useEffect(() => () => activeRequest.current?.abort(), [])
  useEffect(() => { writeGhostieDraft(draftScopeKey, draft) }, [draft, draftScopeKey])
  useEffect(() => {
    function clearMail() {
      inboxRevision.current++
      setHistory(previous => previous.map(m => m.personalInbox
        ? { role: 'assistant', content: 'Personal Gmail disconnected.' } : m))
    }
    window.addEventListener('personal-gmail-disconnected', clearMail)
    return () => window.removeEventListener('personal-gmail-disconnected', clearMail)
  }, [])
  useEffect(() => {
    function onPrefill(e: Event) {
      const detail = (e as CustomEvent<string>).detail
      if (typeof detail === 'string' && detail.trim()) {
        setDraft(detail)
        setError('')
        input.current?.focus({ preventScroll: true })
      }
    }
    window.addEventListener('ghostie-prefill', onPrefill)
    return () => window.removeEventListener('ghostie-prefill', onPrefill)
  }, [])
  useEffect(() => {
    if (!inline && open && ready && window.matchMedia('(pointer: fine)').matches) input.current?.focus({ preventScroll: true })
  }, [inline, open, ready])
  useEffect(() => {
    if (!open || !log.current) return
    const last = history.at(-1)
    if (last?.personalInbox?.rows.length && !last.outcome && !pending && latest.current) {
      // Start a long preview at its explanation, with the approval button after the messages.
      log.current.scrollTop += latest.current.getBoundingClientRect().top - log.current.getBoundingClientRect().top - 12
    } else log.current.scrollTop = (oweItemKey || goalHabitId) && history.length === 0 && !pending ? 0 : log.current.scrollHeight
  }, [open, history, pending, error, oweItemKey, goalHabitId])

  function reflectChange(kind: string) {
    void queryClient.invalidateQueries({ queryKey: ['work-brief-agent-log-revision'] })
    if (kind === 'propose_log_minutes') notifyChange()
    if (kind === 'propose_remember_feedback') {
      onFeedbackSaved()
      void queryClient.invalidateQueries({ queryKey: workFeedbackKey })
    }
    if (kind === 'propose_lighten_today') window.dispatchEvent(new Event('dashboard-routine-changed'))
    if (kind === 'tracked_link' || kind === 'propose_lighten_today') void queryClient.invalidateQueries({ queryKey: workResultKey })
    if (kind === 'propose_add_todo' || kind === 'propose_lighten_today')
      for (const key of ['todos', 'today-bundle']) void queryClient.invalidateQueries({ queryKey: [key] })
    if (kind === 'propose_triage_open_question') {
      void queryClient.invalidateQueries({ queryKey: openQuestionsKey })
      void queryClient.invalidateQueries({ queryKey: ['day-plan'] })
      void queryClient.invalidateQueries({ queryKey: ['todos'] })
      void queryClient.invalidateQueries({ queryKey: ['today-bundle'] })
    }
    if (kind === 'owe_handled' || kind === 'owe_promise') {
      void queryClient.invalidateQueries({ queryKey: workResultKey })
      if (oweItemKey) void queryClient.invalidateQueries({ queryKey: oweDetailKey(oweItemKey) })
    }
    if (goalHabitId && ['step_done', 'backlog_add', 'switch_focus', 'focus_goal'].includes(kind)) void refreshFocusGoals(queryClient, goalHabitId, true)
  }

  async function submit(asked?: string) {
    const text = (asked ?? draft).trim()
    if (!canChat || changingGoal || text.length > userLimit || chatFull || !!pending || savingAction || !text || activeRequest.current || actionInFlight.current) return
    if (asked != null) setDraft(asked)
    const message: Message = { role: 'user', content: text }
    const suggestion = oweItemKey && detail.isSuccess && acceptsSuggestedPromise(text) ? history.at(-1)?.suggestedPromise : null
    const saved = suggestion && detail.data ? trackedSuggestion(suggestion, detail.data.promises) : null
    if (saved) {
      const state = saved.completedAt ? 'complete' : 'tracked'
      setHistory(previous => [...previous, message, { role: 'assistant', content: `“${saved.title}” is already ${state}.` }])
      setDraft(''); setError(''); submitted.current = null
      return
    }
    const request = new AbortController()
    const inboxAtStart = inboxRevision.current
    activeRequest.current = request
    const messages = [...history.map(m => ({ role: m.role, content: historyText(m) })),
      { role: message.role, content: suggestion ? 'Track my promise to ' + suggestion : text }]
    setPending(message)
    setError('')
    setActionError('')
    try {
      if (submitted.current?.content !== text) {
        // Never skip over a local reply to reach an older action. Retries keep the same target.
        const last = history.at(-1)
        submitted.current = { content: text, id: crypto.randomUUID(),
          previousRequestId: last?.role === 'assistant' ? last.requestId : undefined,
          focusGoal: draftScope.current ?? (goalDetail.data ? focusGoalScope(goalDetail.data) : undefined) }
      }
      const { id: requestId, previousRequestId, focusGoal } = submitted.current
      conversation.current ??= crypto.randomUUID()
      const { reply, action, appliedKind, suggestedPromise, personalInbox, reviewReady } = await send<
        ReplyExtras & { reply: string; appliedKind?: string }
      >(
        'POST', endpoint + '/chat', { messages, requestId, previousRequestId, conversationId: conversation.current,
          oweItemKey, focusGoal }, {
        cache: 'no-store', headers: { 'X-Dashboard-Action': '1' }, signal: request.signal,
      })
      if (typeof reply !== 'string' || !reply.trim()) throw new Error('The assistant returned an empty reply.')
      submitted.current = null
      draftScope.current = undefined
      if (personalInbox && inboxAtStart !== inboxRevision.current) {
        setError('Personal Gmail disconnected. Reconnect in Settings to review mail.')
        return
      }
      if (reviewReady) void queryClient.invalidateQueries({ queryKey: ['chat-review'] })
      if (appliedKind) reflectChange(appliedKind)
      else if (goalHabitId) void goalDetail.refetch()
      setHistory(previous => [...previous.map(m => m.action && !m.outcome ? { ...m, outcome: 'Superseded.' } : m),
        message, { role: 'assistant', requestId, content: reply, action, suggestedPromise, personalInbox, reviewReady, writing: appliedKind === WRITING_STEP || action?.kind === WRITING_STEP || /writing challenge|ghostie writing/i.test(reply) }])
      setDraft('')
    } catch (e) {
      if (!request.signal.aborted) setError(e instanceof Error ? e.message : 'Please try again.')
      if (goalHabitId && [404, 409].includes((e as ApiError).status)) {
        submitted.current = null; draftScope.current = undefined
        void refreshFocusGoals(queryClient, goalHabitId)
      }
    } finally {
      activeRequest.current = null
      setPending(null)
    }
  }

  function resolveAction(token: string, outcome: string) {
    setHistory(previous => previous.map(m => m.action?.token === token ? { ...m, outcome } : m))
  }

  async function confirmAction(action: Preview, selected?: number[]) {
    if (actionInFlight.current || activeRequest.current) return
    actionInFlight.current = true
    setSavingAction(true)
    setActionError('')
    try {
      const saved = await send<{ message: string }>('POST', endpoint + '/actions/confirm', { token: action.token, selected }, {
        cache: 'no-store', headers: { 'X-Dashboard-Action': '1' },
      })
      resolveAction(action.token, saved.message)
      reflectChange(action.kind)
    } catch (e) {
      setActionError(e instanceof Error ? e.message : 'Couldn’t save. Try again.')
    } finally {
      actionInFlight.current = false
      setSavingAction(false)
    }
  }

  function newChat() {
    if (activeRequest.current || actionInFlight.current) return
    conversation.current = null
    submitted.current = null
    draftScope.current = undefined
    setHistory([])
    setError('')
    setActionError('')
    input.current?.focus()
  }

  // Focus mode makes the app root inert. Its launcher opens this same dialog in the top layer.
  if (inline && !open) return null
  const body = <>
    {!inline && <div className="assistant-audit">
      <span>Requests and replies kept privately for 7 days</span>
      <Link to="/settings/chat-audit" onClick={onClose}>Chat audit</Link>
    </div>}
    <div ref={log} className="assistant-log" role="log" aria-label="Conversation">
      {oweItemKey && <OweItemContext itemKey={oweItemKey} detail={detail} onOpenFeedback={onOpenFeedback} />}
      {goalHabitId != null && <FocusGoalContext details={goalDetail} chatBusy={!!pending || savingAction} />}
      {!inline && !oweItemKey && !goalHabitId && ready && !history.length && !pending && <div className="assistant-intro">
        <p style={{ margin: '0 0 8px' }}>
          Ask about open questions across Slack, email &amp; WhatsApp, check what’s next, lighten your day, or log habits (“Add 15 to guitar”).
        </p>
        <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6 }}>
          {[
            'What open questions am I owing?',
            'Check for new open questions now',
            'What should I do next?',
          ].map(chip => (
            <Button key={chip} size="sm" variant="quiet" onClick={() => {
              if (suggestionChoice(draft, !!pending || !!activeRequest.current) === 'keep') { input.current?.focus(); return }
              setDraft(chip); input.current?.focus()
            }}>
              {chip}
            </Button>
          ))}
        </div>
      </div>}
      {history.map((message, index) => <div key={index} ref={index === history.length - 1 ? latest : undefined}>
        <ChatMessage message={message} sources={detail.data?.sources} onClose={onClose} />
        {message.writing && <Link className="assistant-writing-link" to="/ghostie/writing?open=card" onClick={onClose}>Open in Ghostie Writing</Link>}
        {message.personalInbox && !message.action && <InboxResults inbox={message.personalInbox} onClose={onClose} />}
        {oweItemKey && detail.isSuccess && message.suggestedPromise &&
          <SuggestedPromise item={detail.data} title={message.suggestedPromise} />}
        {message.action && <section className="assistant-preview" aria-label="Proposed change">
          <strong>{message.action.title}</strong>
          {!!message.action.details.length && <ul>{message.action.details.map((detail, i) => <li key={i}>{detail}</li>)}</ul>}
          {message.action.kind === 'personal_gmail_archive'
            ? <ArchiveSelection rows={message.personalInbox?.rows ?? []} outcome={message.outcome} saving={savingAction} pending={!!pending}
              onArchive={selected => void confirmAction(message.action!, selected)}
              onCancel={() => { resolveAction(message.action!.token, actionError ? 'Dismissed.' : 'Cancelled.'); setActionError('') }} />
            : message.outcome ? <p role="status">{message.outcome}</p> : <>
            <div className="assistant-preview__buttons">
              <Button size="sm" variant="primary" disabled={savingAction || !!pending} onClick={() => void confirmAction(message.action!)}>
                {savingAction ? 'Saving…' : message.action.confirmLabel}
              </Button>
              <Button size="sm" variant="quiet" disabled={savingAction || !!pending} onClick={() => {
                resolveAction(message.action!.token, 'Cancelled.'); setActionError('')
              }}>Cancel</Button>
            </div>
          </>}
          {!message.outcome && actionError && <p className="assistant-error" role="alert">{actionError}</p>}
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
    <form className="assistant-compose" onSubmit={event => {
      event.preventDefault()
      if (inline && !content) { input.current?.focus(); return }
      void submit()
    }}>
      {error && <p role="alert" className="assistant-error">Couldn’t get a reply. {error}</p>}
      {content.length > userLimit ? <p role="status" className="assistant-limit">Shorten your message to 4,000 characters.</p>
        : chatFull && <p role="status" className="assistant-limit">This conversation is full. Start a new chat to continue with your draft.</p>}
      <span className="ui-sr-only" id="assistant-compose-help">Press Enter to send or Shift and Enter for a new line.</span>
      <textarea ref={input} aria-label="Message" aria-describedby="assistant-compose-help" value={pending ? '' : draft} rows={inline ? 1 : 2} placeholder={inline ? 'Ask Ghostie…' : goalHabitId ? 'Ask about this habit’s goals…' : 'Message the assistant…'}
        disabled={!canChat} readOnly={!!pending} onChange={event => {
          if (!event.target.value.trim()) draftScope.current = undefined
          else if (!draftScope.current && goalDetail.data) draftScope.current = focusGoalScope(goalDetail.data)
          setDraft(event.target.value); setError('')
        }}
        onKeyDown={event => {
          if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) {
            event.preventDefault()
            void submit()
          }
        }} />
      {inline ? <>
        <button className="primary block" type="submit" disabled={!canCompose}>{error ? 'Try again' : 'Ask Ghostie'}</button>
        {!!history.length && <button className="link" type="button" disabled={!!pending || savingAction} onClick={newChat}>New chat</button>}
      </> : <div className="assistant-actions">
        <Button variant="quiet" disabled={!history.length || !!pending || savingAction} onClick={newChat}>{oweItemKey || goalHabitId ? 'Clear chat' : 'New chat'}</Button>
        <Button type="submit" variant="primary" disabled={!canSend}>{error ? 'Try again' : 'Send'}</Button>
      </div>}
    </form>
  </>
  if (inline) return <div data-page="ghost" className="pageWidth">
    <div className="heading"><h1>Ghostie</h1></div>
    <p className="meta">Dashboard assistant</p>
    {!history.length && !pending && <div className="line sep"><GhostMark /><span>What can I help with?</span></div>}
    {body}
    {!history.length && !pending && <div className="stack sep">
      {["What’s next?", "How are my pinned goals going?", "Who needs a reply?", `How much ${practice?.toLocaleLowerCase() || 'practice'} today?`].map(chip =>
        <button key={chip} className="outline left" disabled={!canChat} onClick={() => {
          const choice = suggestionChoice(draft, !!pending || !!activeRequest.current)
          if (choice === 'ignore') return
          if (choice === 'keep') { input.current?.focus(); return }
          void submit(chip)
        }}>{chip}</button>)}
    </div>}
    {(!!content || !!history.length || pending) && <Link className="quiet sep" to="/settings/chat-audit">Chat audit · Requests and replies kept privately for 7 days</Link>}
  </div>
  return createPortal(<Sheet open={open} onClose={onClose} title={goalHabitId ? 'Goal chat' : 'Dashboard assistant'}
    labelledBy={goalHabitId ? 'assistant-goal-chat-title' : oweItemKey ? 'assistant-item-chat-title' : 'assistant-chat-title'} className={'assistant-panel' + (oweItemKey || goalHabitId || history.at(-1)?.personalInbox?.rows.length ? ' assistant-panel--item' : '')}>
    {body}
  </Sheet>, document.body)
}

function ChatMessage({ message, sources, onClose }: { message: Message; sources?: BriefItem['sources']; onClose?: () => void }) {
  return <div className={'assistant-message assistant-message--' + message.role}>
    <span>{message.role === 'user' ? 'You' : 'Assistant'}</span>
    <p>{message.role === 'assistant' ? workCitations(message.content, sources).map((part, index) =>
      typeof part === 'string' ? part : <a key={index} href={part.href} target="_blank" rel="noopener noreferrer">{part.label}</a>
    ) : message.content}
      {message.reviewReady && <>{' '}<Link to="/settings/chat-audit#manual-review" onClick={onClose}>View review</Link></>}
    </p>
  </div>
}
