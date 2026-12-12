export type AuditItem = {
  id: string
  at: string
  request: string
  reply: string
  scope: 'chat' | 'focus' | 'you-owe'
  outcome: 'replied' | 'applied' | 'preview' | 'unsupported' | 'failed'
  conversationId?: string | null
  action?: string | null
  confirmation?: 'applied' | 'failed' | null
  confirmedAt?: string | null
}

export const outcomes = {
  unsupported: 'Unsupported', failed: 'Failed', preview: 'Proposed', applied: 'Applied', replied: 'Replied',
}
export const scopes = { chat: 'Chat', focus: 'Focus', 'you-owe': 'You owe' }

export const expires = (item: AuditItem) => Date.parse(item.at) + 7 * 24 * 60 * 60_000

// Keep the newest-first order from the server. Never put search terms or chat IDs in the URL.
export function auditMatches(items: AuditItem[], search: string, outcome: string, conversation: string | null) {
  const term = search.trim().toLocaleLowerCase()
  return items.filter(item => (!outcome || item.outcome === outcome) &&
    (!conversation || item.conversationId === conversation) &&
    (!term || [item.request, item.reply, item.action, scopes[item.scope]].some(text => text?.toLocaleLowerCase().includes(term))))
}
