import { Link } from 'react-router-dom'
import { useNowMinutes } from '../../hooks'
import { fmtMinutes } from '../../lib'
import { useTodayBundle } from '../../todayData'
import { Button, SectionHead } from '../../ui'
import type { WorkBrief } from '../../workBrief'
import { agendaRows } from '../today/agenda'
import { dublinTime, visibleWorkMeetings } from './briefDates'

export function BriefSchedule({ brief }: { brief?: WorkBrief | null }) {
  const now = useNowMinutes()
  const bundle = useTodayBundle()
  const schedule = bundle.data?.schedule
  const agenda = schedule ? agendaRows(schedule.blocks, schedule.events, now) : []
  const work = brief && visibleWorkMeetings(brief.workCalendar, brief.day, new Date())
  return <section className="wb-schedule" aria-labelledby="wb-schedule-title">
    <SectionHead title="Calendar" id="wb-schedule-title" aside={<Link className="wb-link" to="/tasks?view=day-plan">Full day →</Link>}/>
    <div className="wb-card wb-list">
      {bundle.error && <div className="wb-actions">
        <p className="wb-error" role="alert">Couldn’t load the latest calendar.</p>
        <Button size="sm" variant="quiet" onClick={() => void bundle.refetch()}>Retry</Button>
      </div>}
      {bundle.isPending && <p className="wb-hint wb-empty" role="status">Loading today’s calendar…</p>}
      {schedule && (agenda.length ? <ul>
        {agenda.map(row => <li key={row.key} className={row.current ? 'wb-current' : undefined}>
          <span>{row.meta === 'All day' ? 'All day' : fmtMinutes(row.start)}</span>
          <b>{row.title}</b><small>{row.meta === 'Protected' ? 'Protected' : row.current ? 'Now' : 'Personal'}</small>
        </li>)}
      </ul> : <p className="wb-hint wb-empty">No more personal commitments today.</p>)}
      {work && <div className="wb-work-calendar">
        <h3>Upcoming work meetings <small>Dublin time</small></h3>
        {work.meetings.length > 0 && <ul>
          {work.meetings.map((meeting, index) => <li key={index}>
            <time dateTime={meeting.startsAt}>{dublinTime(meeting.startsAt)}</time>
            <b>{meeting.title}</b>{meeting.tentative && <small>Tentative</small>}
          </li>)}
        </ul>}
        {work.notice && <p className="wb-hint">{work.notice}</p>}
      </div>}
    </div>
  </section>
}
