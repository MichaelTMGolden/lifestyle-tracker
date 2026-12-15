import { useState } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router-dom'
import { Button, Icon, Pill } from '../../ui'
import { useToast } from '../../ui/hooks'
import {
  attentionLabel,
  filterOpenQuestions,
  flagKindLabel,
  formatQuestionAge,
  kindLabel,
  nextMondayIso,
  openQuestionsApi,
  openQuestionsKey,
  providerLabel,
  tomorrowIso,
  useOpenQuestions,
  type FlagFeedbackKind,
  type OpenQuestionItem,
  type QuestionFocusFilter,
  type QuestionProviderFilter,
} from '../../openQuestions'
import { dublinDay, dublinTime } from './briefDates'
import './openQuestions.css'

export function OpenQuestionsSection({ onAskGhostie }: { onAskGhostie?: (prompt: string) => void }) {
  const qc = useQueryClient()
  const toast = useToast()
  const query = useOpenQuestions()
  const [providerFilter, setProviderFilter] = useState<QuestionProviderFilter>('all')
  const [focusFilter, setFocusFilter] = useState<QuestionFocusFilter>('all')
  const [busyId, setBusyId] = useState<number | null>(null)
  const [flagOpenId, setFlagOpenId] = useState<number | null>(null)
  const [customRuleText, setCustomRuleText] = useState('')

  const syncMutation = useMutation({
    mutationFn: (fullSweep: boolean) => openQuestionsApi.sync(fullSweep),
    onSuccess: data => {
      qc.setQueryData(openQuestionsKey, data)
      void qc.invalidateQueries({ queryKey: ['day-plan'] })
      toast.show({ message: `Checked connected channels · ${data.counts.totalActive} active open ${data.counts.totalActive === 1 ? 'item' : 'items'}.` })
    },
    onError: e => {
      toast.show({ message: e instanceof Error ? e.message : String(e), tone: 'error' })
    },
  })

  async function triage(
    item: OpenQuestionItem,
    action: 'resolve' | 'dismiss' | 'snooze' | 'promised' | 'reopen' | 'todo',
    snoozeUntil?: string,
  ) {
    setBusyId(item.id)
    try {
      await openQuestionsApi.triage(item.id, { action, snoozeUntil })
      await qc.invalidateQueries({ queryKey: openQuestionsKey })
      void qc.invalidateQueries({ queryKey: ['day-plan'] })
      if (action === 'todo') {
        void qc.invalidateQueries({ queryKey: ['todos'] })
        void qc.invalidateQueries({ queryKey: ['today-bundle'] })
      }
      const msg =
        action === 'resolve' ? 'Marked handled.' :
        action === 'dismiss' ? 'Dismissed.' :
        action === 'snooze' ? `Snoozed until ${snoozeUntil}.` :
        action === 'reopen' ? 'Reopened.' :
        action === 'todo' ? 'Added to your Plan tasks.' :
        'Marked as promised follow-up.'
      toast.show({ message: msg })
    } catch (e) {
      toast.show({ message: e instanceof Error ? e.message : String(e), tone: 'error' })
    } finally {
      setBusyId(null)
    }
  }

  async function flagQuestion(
    item: OpenQuestionItem,
    kind: FlagFeedbackKind,
    resolutionChannel?: string,
    customRule?: string,
  ) {
    setBusyId(item.id)
    try {
      await openQuestionsApi.flag(item.id, { kind, resolutionChannel, customRule })
      setFlagOpenId(null)
      setCustomRuleText('')
      await qc.invalidateQueries({ queryKey: openQuestionsKey })
      void qc.invalidateQueries({ queryKey: ['day-plan'] })
      toast.show({
        message: kind === 'answered_elsewhere'
          ? `Marked answered via ${resolutionChannel ?? 'another channel'}.`
          : 'Flagged — the Stage-2 Judge will use this to filter similar non-important noise.',
      })
    } catch (e) {
      toast.show({ message: e instanceof Error ? e.message : String(e), tone: 'error' })
    } finally {
      setBusyId(null)
    }
  }

  async function removeRule(ruleId: number) {
    try {
      await openQuestionsApi.deleteFeedback(ruleId)
      await qc.invalidateQueries({ queryKey: openQuestionsKey })
      toast.show({ message: 'Removed learned rule.' })
    } catch (e) {
      toast.show({ message: e instanceof Error ? e.message : String(e), tone: 'error' })
    }
  }

  const bundle = query.data
  const today = dublinDay()
  const items = bundle?.items ?? []
  const filtered = filterOpenQuestions(items, providerFilter, focusFilter)
  const counts = bundle?.counts
  const lastChecked = bundle?.providers
    .map(p => p.lastCheckedAt)
    .filter((v): v is string => !!v)
    .sort()
    .at(-1)

  const whatsAppProvider = bundle?.providers.find(p => p.provider === 'whatsapp')

  const providerTabs: { key: QuestionProviderFilter; label: string; count: number }[] = [
    { key: 'all', label: 'All', count: counts?.totalActive ?? 0 },
    { key: 'slack', label: 'Slack', count: counts?.byProvider?.slack ?? 0 },
    { key: 'work_gmail', label: 'Work Email', count: counts?.byProvider?.work_gmail ?? 0 },
    { key: 'personal_gmail', label: 'Personal Email', count: counts?.byProvider?.personal_gmail ?? 0 },
    { key: 'whatsapp', label: 'WhatsApp', count: counts?.byProvider?.whatsapp ?? 0 },
  ]

  return (
    <section className="oq-section" aria-labelledby="oq-heading">
      <div className="oq-header">
        <div className="oq-header__title">
          <h2 id="oq-heading">
            Open questions &amp; follow-ups
            {counts && <Pill tone={counts.totalActive > 0 ? 'warn' : 'good'}>{counts.totalActive}</Pill>}
          </h2>
          <p className="oq-header__sub">
            {bundle?.schedule
              ? `${bundle.schedule.morningSweepLocal} morning sweep · ${bundle.schedule.deltaCheckpointsLocal.join(', ')} delta checks`
              : 'Slack, Work & Personal Gmail, and WhatsApp'}
            {lastChecked && <> · Checked {dublinTime(lastChecked)}</>}
          </p>
        </div>
        <div className="oq-header__actions">
          <Button
            size="sm"
            variant="primary"
            disabled={syncMutation.isPending}
            onClick={() => syncMutation.mutate(false)}
          >
            <Icon name="refresh" size={15} /> {syncMutation.isPending ? 'Checking…' : 'Check new'}
          </Button>
          <Button
            size="sm"
            variant="quiet"
            disabled={syncMutation.isPending}
            onClick={() => syncMutation.mutate(true)}
            title="Re-scan the last 7 days across all connected channels"
          >
            7-day sweep
          </Button>
        </div>
      </div>

      <div className="oq-filters" role="group" aria-label="Filter open questions by channel">
        {providerTabs.map(tab => (
          <button
            key={tab.key}
            type="button"
            className="oq-pill"
            aria-pressed={providerFilter === tab.key}
            onClick={() => setProviderFilter(tab.key)}
          >
            {tab.label} <span>{tab.count}</span>
          </button>
        ))}
      </div>

      {(items.length > 0 || focusFilter !== 'all') && (
        <div className="oq-subfilters" role="group" aria-label="Filter open questions by state">
          <button type="button" className="oq-subpill" aria-pressed={focusFilter === 'all'} onClick={() => setFocusFilter('all')}>
            All active ({items.length})
          </button>
          <button type="button" className="oq-subpill" aria-pressed={focusFilter === 'promised'} onClick={() => setFocusFilter('promised')}>
            Promised follow-up ({counts?.promisedFollowup ?? 0})
          </button>
          <button type="button" className="oq-subpill" aria-pressed={focusFilter === 'reviews_alerts'} onClick={() => setFocusFilter('reviews_alerts')}>
            Reviews &amp; Alerts ({counts?.reviewsAndAlerts ?? 0})
          </button>
          <button type="button" className="oq-subpill" aria-pressed={focusFilter === 'aging'} onClick={() => setFocusFilter('aging')}>
            Aging &gt; 24h ({items.filter(i => i.ageHours >= 24).length})
          </button>
        </div>
      )}

      {providerFilter === 'whatsapp' && whatsAppProvider && !whatsAppProvider.connected && (
        <div className="wb-card" style={{ padding: '12px 14px' }}>
          <p className="wb-note">
            WhatsApp isn’t paired yet.{' '}
            <Link className="wb-link" to="/settings/connect#whatsapp">Pair your WhatsApp Linked Device in Connect ↗</Link>
          </p>
        </div>
      )}

      <div className="wb-card wb-list">
        {query.isPending ? (
          <p className="wb-hint wb-empty" role="status">Loading open questions…</p>
        ) : filtered.length === 0 ? (
          <p className="wb-hint wb-empty">
            {items.length === 0
              ? 'No unanswered questions right now. Choose “Check new” or “7-day sweep” to scan connected channels.'
              : 'No open questions match this filter.'}
          </p>
        ) : (
          filtered.map(item => {
            const isBusy = busyId === item.id
            const ageText = formatQuestionAge(item.ageHours)
            return (
              <div key={item.id} className="wb-row wb-row--action">
                <label className="wb-tick" title="Mark as handled">
                  <input
                    type="checkbox"
                    aria-label={`Mark handled: ${item.title}`}
                    checked={false}
                    disabled={isBusy}
                    onChange={() => void triage(item, 'resolve')}
                  />
                </label>
                <details className="wb-item">
                  <summary>
                    <div>
                      <b>{item.title}</b>
                      <div className="oq-meta">
                        <span className="oq-badge">{providerLabel(item.provider)}</span>
                        {item.importance === 'critical' && <span className="oq-badge oq-badge--aging">Critical</span>}
                        {item.importance === 'high' && <span className="oq-badge oq-badge--priority">High</span>}
                        {item.attentionType === 'investigate' && <span className="oq-badge">{attentionLabel(item.attentionType)}</span>}
                        {item.channelName && <span>{item.channelName}</span>}
                        <span>From {item.senderName}</span>
                        <span className={item.ageHours >= 24 ? 'oq-badge oq-badge--aging' : ''}>{ageText}</span>
                        {item.kind !== 'question' && item.attentionType !== 'investigate' && (
                          <span className={item.priorityChannel ? 'oq-badge oq-badge--priority' : 'oq-badge'}>
                            {kindLabel(item.kind)}
                          </span>
                        )}
                        {item.status === 'promised_followup' && (
                          <span className="oq-badge oq-badge--promised">Promised follow-up</span>
                        )}
                      </div>
                      {item.whyMine && <small style={{ display: 'block', marginTop: 4, color: 'var(--rite-muted)' }}>{item.whyMine}</small>}
                      {item.status === 'promised_followup' && item.ownerAckNote && (
                        <p className="oq-ack">Still owed · {item.ownerAckNote}</p>
                      )}
                    </div>
                    <Icon name="chevron" size={16} />
                  </summary>
                  <div className="wb-item-body">
                    <p>{item.summary}</p>
                    {item.quote && <blockquote className="oq-quote">{item.quote}</blockquote>}
                    <div className="oq-triage-bar">
                      {item.sourceUrl && (
                        <a className="wb-link" href={item.sourceUrl} target="_blank" rel="noopener noreferrer">
                          Open in {providerLabel(item.provider)} ↗
                        </a>
                      )}
                      {onAskGhostie && (
                        <Button
                          size="sm"
                          variant="quiet"
                          onClick={() =>
                            onAskGhostie(
                              `Help me draft a concise reply to ${item.senderName}'s ${providerLabel(item.provider)} ${item.kind}: "${item.title}"`
                            )
                          }
                        >
                          <Icon name="ghost" size={15} /> Draft reply
                        </Button>
                      )}
                      <Button size="sm" variant="quiet" disabled={isBusy} onClick={() => void triage(item, 'snooze', tomorrowIso(today))}>
                        Snooze tomorrow
                      </Button>
                      <Button size="sm" variant="quiet" disabled={isBusy} onClick={() => void triage(item, 'snooze', nextMondayIso(today))}>
                        Snooze Monday
                      </Button>
                      <Button size="sm" variant="quiet" disabled={isBusy} onClick={() => void triage(item, 'todo')}>
                        + Plan task
                      </Button>
                      <Button
                        size="sm"
                        variant="quiet"
                        disabled={isBusy}
                        aria-expanded={flagOpenId === item.id}
                        onClick={() => {
                          setFlagOpenId(prev => (prev === item.id ? null : item.id))
                          setCustomRuleText('')
                        }}
                      >
                        Flag / Teach ▾
                      </Button>
                      <Button size="sm" variant="quiet" disabled={isBusy} onClick={() => void triage(item, 'dismiss')}>
                        Dismiss
                      </Button>
                    </div>
                    {flagOpenId === item.id && (
                      <div className="oq-flag-panel" role="region" aria-label="Teach AI about this suggestion">
                        <p className="oq-flag-panel__title">
                          Why shouldn’t this be open? (Important direct asks from {item.senderName} will never be blanket-muted.)
                        </p>
                        <div className="oq-flag-chips">
                          <Button size="sm" variant="quiet" disabled={isBusy}
                            onClick={() => void flagQuestion(item, 'answered_elsewhere', item.provider === 'slack' ? 'Email' : 'Slack')}>
                            Answered in {item.provider === 'slack' ? 'Email' : 'Slack'}
                          </Button>
                          <Button size="sm" variant="quiet" disabled={isBusy}
                            onClick={() => void flagQuestion(item, 'answered_elsewhere', 'call / in person')}>
                            Answered on call / live
                          </Button>
                          <Button size="sm" variant="quiet" disabled={isBusy}
                            onClick={() => void flagQuestion(item, 'not_for_me')}>
                            Not directed at me
                          </Button>
                          <Button size="sm" variant="quiet" disabled={isBusy}
                            onClick={() => void flagQuestion(item, 'fyi_or_forward')}>
                            Just FYI / Forwarded
                          </Button>
                          <Button size="sm" variant="quiet" disabled={isBusy}
                            onClick={() => void flagQuestion(item, 'handled_by_other')}>
                            Teammate / Agent owns
                          </Button>
                        </div>
                        <form
                          className="oq-rule-form"
                          onSubmit={e => {
                            e.preventDefault()
                            if (!customRuleText.trim()) return
                            void flagQuestion(item, 'custom_rule', undefined, customRuleText.trim())
                          }}
                        >
                          <input
                            type="text"
                            placeholder="Optional standing rule (e.g. Ignore automated digests unless critical)…"
                            maxLength={350}
                            value={customRuleText}
                            onChange={e => setCustomRuleText(e.target.value)}
                          />
                          <Button type="submit" size="sm" variant="primary" disabled={isBusy || !customRuleText.trim()}>
                            Save rule &amp; dismiss
                          </Button>
                        </form>
                      </div>
                    )}
                  </div>
                </details>
              </div>
            )
          })
        )}
      </div>

      {!!bundle?.snoozedItems.length && (
        <details className="wb-card oq-drawer">
          <summary>Snoozed ({bundle.snoozedItems.length})</summary>
          {bundle.snoozedItems.map(item => (
            <div key={item.id} className="oq-drawer-row">
              <div>
                <b>{item.title}</b>
                <small>{providerLabel(item.provider)} · {item.senderName} · Until {item.snoozedUntil}</small>
              </div>
              <Button size="sm" variant="quiet" disabled={busyId === item.id} onClick={() => void triage(item, 'reopen')}>
                Wake now
              </Button>
            </div>
          ))}
        </details>
      )}

      {!!bundle?.recentlyResolved.length && (
        <details className="wb-card oq-drawer">
          <summary>Recently resolved ({bundle.recentlyResolved.length})</summary>
          {bundle.recentlyResolved.map(item => (
            <div key={item.id} className="oq-drawer-row">
              <div>
                <span>{item.title}</span>
                <small>{providerLabel(item.provider)} · {item.senderName} · {item.resolutionReason ?? item.status}</small>
              </div>
              <Button size="sm" variant="quiet" disabled={busyId === item.id} onClick={() => void triage(item, 'reopen')}>
                Reopen
              </Button>
            </div>
          ))}
        </details>
      )}

      {!!bundle?.learnedRules?.length && (
        <details className="wb-card oq-drawer">
          <summary>AI learning &amp; false-positive memory ({bundle.learnedRules.length})</summary>
          <p className="wb-hint" style={{ padding: '6px 0 8px' }}>
            Used by the Stage-2 GPT-5.4 Judge to filter recurring non-actionable noise without ever muting genuine high-importance asks.
          </p>
          {bundle.learnedRules.map(rule => (
            <div key={rule.id} className="oq-drawer-row">
              <div>
                <span><b>{flagKindLabel(rule.kind)}</b> · {rule.patternSummary}</span>
                <small>{providerLabel(rule.provider)}{rule.channelName ? ` (${rule.channelName})` : ''} · {rule.senderName}</small>
              </div>
              <Button size="sm" variant="quiet" onClick={() => void removeRule(rule.id)}>
                Forget
              </Button>
            </div>
          ))}
        </details>
      )}
    </section>
  )
}
