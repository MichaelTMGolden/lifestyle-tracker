import test from 'node:test'
import assert from 'node:assert/strict'
import { slackCitations } from '../src/components/slackCitations.ts'

const link = 'https://work-example.slack.com/archives/CR0OM/p1795594808509919'
const thread = link + '?thread_ts=1795594800.123456&cid=CR0OM'

test('links the question and reply while preserving adjacent text and punctuation', () => {
  assert.deepEqual(slackCitations(`See [original question](${thread})\nYour reply: ${link}.`), [
    'See ', { href: thread, label: 'original question' }, '\nYour reply: ', { href: link, label: 'Open Slack message' }, '.',
  ])
})

test('leaves other URLs and lookalike or malformed citations as text', () => {
  for (const text of [
    'Ordinary reply.',
    `[external](https://example.com/?next=${link})`,
    link.replace('slack.com', 'slack.com.example.org'),
    link.replace('https://', 'http://'),
    link + '/extra', link + '?next=https://example.com', thread.replace('cid=CR0OM', 'cid=COTHER'),
    link.replace('work-example.slack.com', 'work-example.slack.com@external.test'),
    `[document](${link.replace('/archives/', '/files/')})`,
  ]) assert.deepEqual(slackCitations(text), [text])
})
