import test from 'node:test'
import assert from 'node:assert/strict'
import { visibleWorkMeetings } from '../src/pages/work/briefDates.ts'

const day = '2026-07-14'
const agenda = {
  checkedAt: '2026-07-14T07:00:00Z', isPartial: false, isStale: false,
  meetings: [
    { title: 'Review', startsAt: '2026-07-14T12:15:00+01:00', tentative: true },
    { title: 'Stand-up', startsAt: '2026-07-14T12:45:00+01:00', tentative: false },
  ],
}

test('a saved morning agenda removes meetings as their real start times pass', () => {
  const view = (time) => visibleWorkMeetings(agenda, day, new Date(time))
  assert.equal(view('2026-07-14T11:14:59Z').meetings.length, 2)
  assert.deepEqual(view('2026-07-14T11:15:00Z').meetings.map(m => m.title), ['Stand-up'])
  assert.match(view('2026-07-14T11:45:00Z').notice, /No upcoming/)
})

test('partial, unavailable and stale calendars never report an authoritative empty day', () => {
  const now = new Date('2026-07-14T14:00:00Z')
  const partial = { ...agenda, isPartial: true }
  assert.match(visibleWorkMeetings(partial, day, now).notice, /Only part/)
  assert.match(visibleWorkMeetings({ ...partial, isStale: true }, day, now).notice, /Last checked.*Only part/)
  assert.match(visibleWorkMeetings({ ...agenda, checkedAt: null, meetings: [] }, day, now).notice, /could not be read/)
  assert.match(visibleWorkMeetings(null, day, now).notice, /load work meeting times/)
  assert.match(visibleWorkMeetings(agenda, day, new Date('2026-07-14T23:00:00Z')).notice, /today’s work meetings/)
})
