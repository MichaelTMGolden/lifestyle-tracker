import { useState } from 'react'
import { usePoll } from '../../hooks'
import type { BriefWorkCalendar } from '../../workBrief'
import { dublinTime, visibleWorkMeetings } from './briefDates'

export function UpcomingWorkMeetings({ calendar, day }: { calendar?: BriefWorkCalendar | null; day: string }) {
  const [now, setNow] = useState(() => new Date())
  usePoll(() => setNow(new Date()), 15_000)
  const { meetings, notice } = visibleWorkMeetings(calendar, day, now)
  const rows = meetings.map((meeting, index) => <li key={index}>
    <time dateTime={meeting.startsAt}>{dublinTime(meeting.startsAt)}</time>
    <span>{meeting.title}{meeting.tentative && <small> · Tentative</small>}</span>
  </li>)
  return <section className="wb-work-calendar" aria-labelledby="wb-meetings-title">
    <h3 id="wb-meetings-title">Upcoming work meetings</h3>
    {rows.length > 0 && <>
      <p className="wb-hint">Dublin time</p>
      <ul>{rows.slice(0, 3)}</ul>
      {rows.length > 3 && <details className="wb-more"><summary>Show {rows.length - 3} more</summary><ul>{rows.slice(3)}</ul></details>}
    </>}
    {notice && <p className="wb-hint">{notice}</p>}
  </section>
}
