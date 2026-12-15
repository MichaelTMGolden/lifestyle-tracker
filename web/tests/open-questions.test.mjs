import test from 'node:test'
import assert from 'node:assert/strict'
import {
  attentionLabel,
  filterOpenQuestions,
  flagKindLabel,
  formatQuestionAge,
  kindLabel,
  nextMondayIso,
  providerLabel,
  tomorrowIso,
} from '../src/openQuestionHelpers.ts'

test('providerLabel, kindLabel, attentionLabel, and flagKindLabel map channels and labels cleanly', () => {
  assert.equal(providerLabel('slack'), 'Slack')
  assert.equal(providerLabel('work_gmail'), 'Work Email')
  assert.equal(providerLabel('personal_gmail'), 'Personal Email')
  assert.equal(providerLabel('whatsapp'), 'WhatsApp')
  assert.equal(kindLabel('review'), 'PR Review')
  assert.equal(kindLabel('alert'), 'Alert / Stability')
  assert.equal(kindLabel('decision'), 'Decision')
  assert.equal(attentionLabel('investigate'), 'Needs investigation')
  assert.equal(attentionLabel('decision'), 'Decision needed')
  assert.equal(attentionLabel('reply'), 'Needs reply')
  assert.equal(flagKindLabel('answered_elsewhere'), 'Answered elsewhere')
  assert.equal(flagKindLabel('not_for_me'), 'Not directed at me')
  assert.equal(flagKindLabel('fyi_or_forward'), 'FYI / Forwarded')
})

test('formatQuestionAge formats recent, hourly, and multi-day ages', () => {
  assert.equal(formatQuestionAge(0.3), 'just now')
  assert.equal(formatQuestionAge(4.8), '5h')
  assert.equal(formatQuestionAge(26), '1d')
  assert.equal(formatQuestionAge(75), '3d')
})

test('tomorrowIso and nextMondayIso compute snooze dates deterministically', () => {
  assert.equal(tomorrowIso('2026-12-15'), '2026-12-16') // Tuesday -> Wednesday
  assert.equal(nextMondayIso('2026-12-15'), '2026-12-21') // Tuesday -> next Monday
  assert.equal(nextMondayIso('2026-12-20'), '2026-12-21') // Sunday -> Monday
})

test('filterOpenQuestions slices by provider, promised follow-ups, reviews/alerts, and aging', () => {
  const sample = [
    { id: 1, provider: 'slack', kind: 'review', status: 'open', ageHours: 5 },
    { id: 2, provider: 'work_gmail', kind: 'question', status: 'promised_followup', ageHours: 30 },
    { id: 3, provider: 'whatsapp', kind: 'question', status: 'open', ageHours: 2 },
    { id: 4, provider: 'slack', kind: 'alert', status: 'open', ageHours: 48 },
  ]
  assert.deepEqual(filterOpenQuestions(sample, 'slack', 'all').map(x => x.id), [1, 4])
  assert.deepEqual(filterOpenQuestions(sample, 'all', 'promised').map(x => x.id), [2])
  assert.deepEqual(filterOpenQuestions(sample, 'all', 'reviews_alerts').map(x => x.id), [1, 4])
  assert.deepEqual(filterOpenQuestions(sample, 'all', 'aging').map(x => x.id), [2, 4])
})
