import test from 'node:test'
import assert from 'node:assert/strict'
import { reportHeadline, reviewHeadline, reviewLink, reviewTarget, nextReviewRead } from '../src/pages/weeklyChatReview.ts'
import { briefTimestamp } from '../src/pages/work/briefDates.ts'

const waiting = { status: 'waiting', enabled: true, nextRun: '2026-12-14T09:00:00Z', report: null }
const ready = { ...waiting, status: 'ready', report: { total: 4, analyzed: 4, findings: [{ title: 'Find my pinned tasks' }] } }

test('a manual review has its own link without replacing the Monday status or appearing in the brief', () => {
  const preview = { ...waiting, manualReport: ready.report }
  assert.equal(reportHeadline(preview.manualReport), 'Find my pinned tasks')
  assert.match(reviewHeadline(preview), /first report/)
  assert.equal(reviewLink(preview), null)
  assert.equal(reviewTarget('#manual-review', preview), 'manual-review')
  assert.equal(reviewTarget('#weekly-review', preview), 'weekly-review')
  assert.equal(reviewTarget('', preview), null)
  assert.equal(reviewTarget('#manual-review', ready), 'weekly-review')
})

test('a report leads with the highest-ranked suggestion and distinguishes empty weeks and missing data', () => {
  assert.match(reviewHeadline(waiting), /first report/)
  assert.equal(reviewHeadline(ready), 'Find my pinned tasks')
  assert.match(reviewHeadline({ ...ready, report: { total: 0, analyzed: 0, findings: [] } }), /No requests to review/)
  assert.match(reviewHeadline({ ...ready, report: { total: 2, analyzed: 0, findings: [] } }), /could be analysed/)
  assert.match(reviewHeadline({ ...ready, report: { total: 2, analyzed: 2, findings: [] } }), /No changes suggested/)
})

test('older results never appear as a fresh review when generation is delayed or failed', () => {
  assert.match(reviewHeadline({ ...ready, status: 'retrying' }), /retry/)
  assert.match(reviewHeadline({ ...ready, status: 'failed' }), /couldn’t finish/)
  assert.match(reviewHeadline({ ...ready, enabled: false }), /off/)
  assert.equal(reviewLink({ ...ready, status: 'failed' }), null)
  assert.equal(reviewLink(waiting), null)
  assert.equal(reviewLink({ ...ready, report: { count: 0 } }), 'Weekly chat review')
  assert.equal(reviewLink({ ...ready, report: { count: 1 } }), 'Weekly chat review · 1 suggestion')
  assert.equal(reviewLink({ ...ready, report: { count: 3 } }), 'Weekly chat review · 3 suggestions')
})

test('server schedule displays Dublin time in summer and winter and an open page checks for updates after the run', () => {
  assert.match(briefTimestamp(waiting.nextRun), /09:00 Dublin time/)
  assert.match(briefTimestamp('2026-06-08T08:00:00Z'), /09:00 Dublin time/)
  const run = Date.parse(waiting.nextRun)
  assert.equal(nextReviewRead(waiting, run - 60_000), 120_000)
  assert.equal(nextReviewRead(waiting, run + 60_000), 60_000)
  assert.equal(nextReviewRead({ ...waiting, status: 'retrying' }, run), 300_000)
  assert.equal(nextReviewRead({ ...waiting, enabled: false }, run), false)
})
