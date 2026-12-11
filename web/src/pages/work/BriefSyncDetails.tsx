import { Link } from 'react-router-dom'
import type { BriefItem, WorkBrief } from '../../workBrief'
import { briefTimestamp } from './briefDates'
import { questionCoverage } from './briefQuestions'
import { briefSourceStatus } from './briefSourceStatus'
import './briefSyncDetails.css'

export function BriefSyncDetails({ warnings, questionScan }: Pick<WorkBrief, 'warnings' | 'questionScan'>) {
  const coverage = questionCoverage(questionScan)
  if (!coverage && !warnings.length) return null
  const { label, hasIssue, connectionLink } = briefSourceStatus(warnings)
  return <details className="wb-sync-details" data-issue={hasIssue || undefined}>
    <summary>{label}</summary>
    <div className="wb-sync-content">
      {coverage && <p>{coverage}</p>}
      {warnings.length > 0 && <ul>{[...new Set(warnings)].map(message => <li key={message}>{message}</li>)}</ul>}
      {connectionLink && <Link className="wb-link" to="/settings/connect#work-brief">Work connections</Link>}
    </div>
  </details>
}

export function AgentHandoff({ item }: { item: BriefItem }) {
  const log = item.agentLog
  if (!log?.note) return null
  return <p className="wb-handoff"><small>Handoff from {log.actor || log.agent}</small>{log.note}</p>
}

export function FinishedAgentWork({ items }: { items?: BriefItem[] }) {
  if (!items?.length) return null
  return <details className="wb-agent-finished">
    <summary>Finished by agents · {items.length}</summary>
    <p className="wb-hint">Past seven days</p>
    <ul>{items.map(item => <li key={item.key}><b>{item.title}</b>
      {item.agentLog && <small>{[item.agentLog.agent, item.agentLog.ticket, briefTimestamp(item.agentLog.at)].filter(Boolean).join(' · ')}</small>}
      <AgentHandoff item={item}/>
    </li>)}</ul>
  </details>
}
