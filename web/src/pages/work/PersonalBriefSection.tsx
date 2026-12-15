import type { ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { Icon } from '../../ui'
import type { IconName } from '../../ui/hooks'
import type { PersonalBrief } from '../../workBrief'
import { briefDate, briefTimestamp, dublinTime } from './briefDates'

type GroupProps = {
  title: string; icon: IconName; rows: ReactNode[]; empty: string
  more: boolean; to: string; destination: string; note?: ReactNode
}

function PersonalGroup({ title, icon, rows, empty, more, to, destination, note }: GroupProps) {
  return <section className="wb-personal-group">
    <h4><Icon name={icon} size={16}/>{title}</h4>
    {rows.length ? <>
      <ul>{rows.slice(0, 2)}</ul>
      {rows.length > 2 && <details className="wb-more"><summary>Show {rows.length - 2} more</summary><ul>{rows.slice(2)}</ul></details>}
    </> : !note && <p className="wb-hint">{empty}</p>}
    {note}
    {more && <Link className="wb-link" to={to}>More in {destination} →</Link>}
  </section>
}

export function PersonalBriefSection({ data, day }: { data: PersonalBrief; day: string }) {
  const overflow = (section: string) => data.truncated.includes(section)
  const calendarNote = <>
    {!data.calendar.length && !data.calendarNotice && <p className="wb-hint">No personal events.</p>}
    {data.calendarNotice && <p className="wb-hint">{data.calendarNotice} <Link className="wb-inline-link" to="/settings/connect">Calendar settings</Link></p>}
    {data.calendarSyncedAt && <p className="wb-hint">Calendar checked {briefTimestamp(data.calendarSyncedAt)}</p>}
  </>
  const todoDate = (date: string, kind: string) => {
    if (kind === 'checklist') return 'Daily checklist'
    const label = kind === 'due' ? 'Due' : 'Planned'
    return date === day ? `${label} today` : `${label} ${briefDate(date)}`
  }
  return <details className="wb-fold wb-personal">
    <summary>Personal plans, goals &amp; habits <Icon name="chevron" size={17}/></summary>
    <div className="wb-personal-grid">
      <PersonalGroup title="Calendar" icon="plan" more={overflow('calendar')} to="/tasks?view=today" destination="Plan" empty="No personal events."
        note={calendarNote}
        rows={data.calendar.map((event, index) => <li key={index}><b>{event.title}</b><small>{event.allDay ? 'All day' : `${dublinTime(event.startsAt)}–${dublinTime(event.endsAt)}`}</small></li>)}/>
      <PersonalGroup title="To-dos" icon="check" more={overflow('todos')} to="/tasks?view=today" destination="Plan" empty="No open to-dos due or planned."
        rows={data.todos.map((todo, index) => <li key={index}><b>{todo.title}</b><small>{todoDate(todo.date, todo.kind)}</small></li>)}/>
      <PersonalGroup title="Focused goals" icon="play" more={overflow('goals')} to="/goals" destination="Goals" empty="No goals in focus."
        rows={data.goals.map(goal => <li key={goal.habitId}><Link to={`/focus/${goal.habitId}`}>{goal.title}</Link><small>{goal.habit}</small></li>)}/>
      <PersonalGroup title="Habits · last 7 days" icon="habits" more={overflow('activity')} to="/habits" destination="Habits" empty="No habit activity logged."
        rows={data.activity.map(item => <li key={item.habitId + ':' + item.date}><Link to={`/habits/${item.habitId}`}>{item.habit}</Link>
          <small>{item.date === day ? 'Today' : briefDate(item.date)} · {[item.minutes > 0 && `${item.minutes} min`, item.completed && 'Completed'].filter(Boolean).join(' · ')}</small></li>)}/>
    </div>
  </details>
}
