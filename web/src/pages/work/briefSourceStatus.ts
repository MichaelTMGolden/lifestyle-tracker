// Saved briefs contain plain-text warnings, including snapshots from older releases.
// Only known search limits and routine continuation notices belong behind a quiet label.
const routineNotices = [
  /^GitHub shows up to \d+ recently updated items per search\.$/,
  /^Showing the \d+ most recently updated assigned Jira tickets in .+\. More matched this search\.$/,
  /^(?:GitHub|Jira) discovery covered the first \d+ configured (?:repositories|projects)\.$/,
  /^Only the first \d+ referenced GitHub and Jira items were checked\.$/,
  /^More saved (?:Slack|Gmail) questions will be checked for replies on the next refresh\.$/,
  'The brief will continue checking older Slack replies on the next refresh.',
  'Slack limited a page of older messages. The brief will retry that part of the search.',
  'A free-standing Slack response could not be tied to a specific question.',
]

export function briefSourceStatus(warnings: string[]) {
  const issues = warnings.filter(message => !routineNotices.some(notice =>
    typeof notice === 'string' ? notice === message : notice.test(message)))
  const reconnect = issues.map(issue => issue.match(/\bReconnect (Gmail|Slack|Work calendar) in Connect\b/i)?.[1]).find(Boolean)
  const connectionLink = Boolean(reconnect) || issues.some(issue => /check the connection and try again/i.test(issue))
  const label = reconnect ? `Reconnect ${reconnect}` : issues.length ? 'Brief refresh incomplete' : 'Source details'
  return { label, hasIssue: issues.length > 0, connectionLink }
}
