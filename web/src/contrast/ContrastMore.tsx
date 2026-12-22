import { Link } from 'react-router-dom'

const pages = [
  ['/', 'Today'],
  ['/tasks', 'Plan'],
  ['/brief', 'Daily brief'],
  ['/focus', 'Focus'],
  ['/goals', 'Goals'],
  ['/habits', 'Habits'],
  ['/challenges', 'Challenges'],
  ['/stats', 'Stats'],
  ['/health', 'Health'],
  ['/schedule', 'Routine'],
  ['/settings', 'Settings'],
  ['/settings/connect', 'Connect'],
  ['/settings/chat-audit', 'Chat audit'],
  ['/kit', 'Kit'],
  ['/ghostie/writing', 'Ghostie Writing'],
] as const

export default function ContrastMore() {
  return <div data-page="more">
    <h1>More</h1>
    <p className="meta">Every dashboard page stays available here.</p>
    <nav className="stack sep" aria-label="All pages">
      {pages.map(([to, label]) => <Link key={to} className="dest" to={to}><span className="grow">{label}</span></Link>)}
    </nav>
  </div>
}
