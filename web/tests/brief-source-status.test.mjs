import test from 'node:test'
import assert from 'node:assert/strict'
import { briefSourceStatus } from '../src/pages/work/briefSourceStatus.ts'

const originalNotices = [
  'GitHub shows up to 20 recently updated items per search.',
  'Showing the 20 most recently updated assigned Jira tickets in To Do. More matched this search.',
  'The brief will continue checking older Slack replies on the next refresh.',
  'A free-standing Slack response could not be tied to a specific question.',
]

test('ordinary limits and ambiguous Slack answers keep a quiet disclosure', () => {
  assert.deepEqual(briefSourceStatus(originalNotices), {
    label: 'Source details', hasIssue: false, connectionLink: false,
  })
})

test('an expired grant names the connection that needs attention', () => {
  assert.deepEqual(briefSourceStatus([...originalNotices, 'Gmail: Reconnect Gmail in Connect to continue.']), {
    label: 'Reconnect Gmail', hasIssue: true, connectionLink: true,
  })
})

test('failed and unrecognized source checks stay visible without an irrelevant settings link', () => {
  for (const warning of ['Some saved Gmail questions could not be rechecked and remain open.', 'Unexpected refresh problem.']) {
    assert.deepEqual(briefSourceStatus([...originalNotices, warning]), {
      label: 'Brief refresh incomplete', hasIssue: true, connectionLink: false,
    })
  }
})
