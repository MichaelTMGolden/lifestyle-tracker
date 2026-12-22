import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { Ico, type IconName } from './icons'

type Page = [path: string, title: string, icon: IconName, detail?: string, keywords?: string]
const groups: [string, string, Page[]][] = [
  ['plan', 'Day planner', [
    ['/', 'Today', 'home', '', 'tasks pins habits check-in'],
    ['/tasks', 'Plan', 'cal', '', 'tasks inbox daily schedule'],
    ['/brief', 'Daily brief', 'list', 'Follow-ups, meetings and personal plans', 'slack email'],
    ['/schedule', 'Routine', 'cal', 'Weekly template and protected time'],
  ]],
  ['goals', 'Goals & practice', [
    ['/goals', 'Goals', 'target', 'Hour targets, milestones and your goal library', 'skill'],
    ['/focus', 'Focus', 'clock', 'Start a work or habit timer'],
    ['/challenges', 'Challenges', 'chain'],
    ['/writing', 'Ghostie Writing', 'music', 'Exercises, challenges and captures', 'songs practise'],
  ]],
  ['habits', 'Habits & health', [
    ['/habits', 'Habits', 'habit', '', 'season log'],
    ['/stats', 'Stats', 'stats', 'Practice, streaks and badges', 'achievements xp statistics levels'],
    ['/health', 'Health', 'heart', 'Readiness and trends', 'sleep'],
  ]],
  ['brief', 'Settings & feedback', [
    ['/settings', 'Settings', 'settings', 'Targets, connections and routine', 'export'],
    ['/settings/connect', 'Connect', 'chain', 'Accounts and data sources', 'garmin gmail slack practise hub'],
    ['/settings/chat-audit', 'Chat audit', 'chat', 'Weekly review and recent requests'],
    ['/settings?feedback=1', 'Give feedback', 'pen'],
  ]],
]

export default function ContrastMore() {
  const [query, setQuery] = useState('')
  const navigate = useNavigate()
  const q = query.trim().toLocaleLowerCase()
  const match = (row: Page) => row.join(' ').toLocaleLowerCase().includes(q)
  const results = groups.flatMap(([, , pages]) => pages.filter(match))
  return <div data-page="more">
    <div className="heading"><h1>More</h1></div>
    <div className="sep">
      <input type="search" aria-label="Find a page" placeholder="Find a page" value={query}
        onChange={event => setQuery(event.target.value)}
        onKeyDown={event => {
          if (event.key === 'Enter' && results.length) navigate(results[0][0])
        }} />
    </div>
    <div className="directory sep">
      {!results.length && <span className="meta" role="status">No matching pages.</span>}
      {groups.map(([zone, name, pages]) => {
        const rows = pages.filter(match)
        return rows.length > 0 && <section key={zone} data-zone={zone} aria-label={name}>
          <div className="heading"><h2>{name}</h2></div>
          {rows.map(([path, title, icon, detail]) =>
            <Link key={path} to={path} className="dest">
              <Ico name={icon} size={19} /><span className="grow">{title}{detail && <small>{detail}</small>}</span><Ico name="right" />
            </Link>)}
        </section>
      })}
    </div>
  </div>
}
