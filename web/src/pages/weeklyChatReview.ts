type Finding = {
  title: string; category: string; requests: number; example: string; issue: string; suggestion: string
}
type Coverage = {
  scheduledFor: string; createdAt: string; total: number; analyzed: number; partial: boolean
}
export type Report = Coverage & { from: string; to: string; findings: Finding[] }
export type ReviewState<T = Report> = {
  nextRun: string; enabled: boolean; status: 'waiting' | 'retrying' | 'failed' | 'ready'
  report: T | null
  manualReport?: T | null
}
export type Summary = ReviewState<Coverage & { count: number }>

export function reportHeadline(report: Report) {
  if (!report.total) return 'No requests to review this week'
  if (!report.analyzed) return 'No requests could be analysed'
  return report.findings[0]?.title ?? 'No changes suggested this week'
}

export function reviewHeadline(review: ReviewState) {
  const { enabled, status, report } = review
  if (!enabled) return 'Weekly reviews are off'
  if (status === 'retrying') return 'This week’s review will retry automatically'
  if (status === 'failed') return 'This week’s review couldn’t finish'
  return report ? reportHeadline(report) : 'Your first report will appear here'
}

// Monday's report replaces the on-demand preview. A link from an older chat still
// opens the latest report after that happens.
export function reviewTarget(hash: string, review: ReviewState) {
  if (hash === '#manual-review' && review.manualReport) return 'manual-review'
  if (hash === '#weekly-review' || hash === '#manual-review') return 'weekly-review'
  return null
}

export function reviewLink(review?: Summary) {
  if (review?.status !== 'ready' || !review.report) return null
  const { count } = review.report
  return count ? `Weekly chat review · ${count} ${count === 1 ? 'suggestion' : 'suggestions'}` : 'Weekly chat review'
}

// An open tab can pick up the report after the scheduled job, without starting a model call.
export function nextReviewRead(review?: Pick<ReviewState, 'enabled' | 'status' | 'nextRun'>, now = Date.now()) {
  if (!review?.enabled) return false
  if (review.status === 'retrying') return 5 * 60_000
  return Math.max(60_000, Date.parse(review.nextRun) - now + 60_000)
}
