import { useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore, type ReactNode, type RefObject } from 'react'
import { Link, useLocation, useNavigate } from 'react-router-dom'
import { useTimer } from '../timer/useTimer'
import { fmtElapsed } from '../lib'
import { eligibleFollowUps } from './present'
import { useOpenQuestions } from '../openQuestions'
import { dateKey } from '../dailyPlanning'
import { GhostMark, Ico, type IconName } from './icons'
import { stopTaskTimer, subscribeTaskTimer, taskElapsedMs, taskTimerSnapshot } from './taskTimer'
import './contrast.css'

type NavItem = { to: string; id: string; label: string; icon: IconName; end?: boolean }

const day: NavItem[] = [
  { to: '/', id: 'today', label: 'Today', icon: 'home', end: true },
  { to: '/tasks', id: 'plan', label: 'Plan', icon: 'cal' },
  { to: '/brief', id: 'brief', label: 'Daily brief', icon: 'list' },
  { to: '/focus', id: 'focus', label: 'Focus', icon: 'clock' },
]
const progress: NavItem[] = [
  { to: '/goals', id: 'goals', label: 'Goals', icon: 'target' },
  { to: '/habits', id: 'habits', label: 'Habits', icon: 'habit' },
  { to: '/challenges', id: 'challenges', label: 'Challenges', icon: 'chain' },
  { to: '/stats', id: 'stats', label: 'Stats', icon: 'stats' },
  { to: '/health', id: 'health', label: 'Health', icon: 'heart' },
]
const manage: NavItem[] = [
  { to: '/schedule', id: 'routine', label: 'Routine', icon: 'cal' },
  { to: '/settings', id: 'settings', label: 'Settings', icon: 'settings' },
  { to: '/more', id: 'more', label: 'More', icon: 'more' },
]
const phone: NavItem[] = [
  { to: '/', id: 'today', label: 'Today', icon: 'home', end: true },
  { to: '/habits', id: 'habits', label: 'Habits', icon: 'habit' },
  { to: '/challenges', id: 'challenges', label: 'Challenges', icon: 'chain' },
  { to: '/tasks', id: 'plan', label: 'Plan', icon: 'cal' },
  { to: '/more', id: 'more', label: 'More', icon: 'more' },
]

const titles: Record<string, string> = {
  '/': 'Today', '/tasks': 'Plan', '/brief': 'Daily brief', '/focus': 'Focus', '/goals': 'Goals',
  '/habits': 'Habits', '/challenges': 'Challenges', '/stats': 'Stats', '/health': 'Health',
  '/schedule': 'Routine', '/settings': 'Settings', '/more': 'More', '/settings/connect': 'Connect',
  '/settings/chat-audit': 'Chat audit',
}

function useCompact(ref: RefObject<HTMLDivElement | null>) {
  const [compact, setCompact] = useState(false)
  useEffect(() => {
    const node = ref.current
    if (!node) return
    const measure = () => setCompact(node.clientWidth <= 650)
    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(node)
    return () => observer.disconnect()
  }, [ref])
  return compact
}

function currentTitle(pathname: string) {
  if (pathname === '/writing') return { title: 'Ghostie Writing', root: false }
  if (pathname === '/goals/hours/new') return { title: 'New goal', root: false }
  if (titles[pathname]) return { title: titles[pathname], root: true }
  if (pathname.startsWith('/goals/hours')) return { title: pathname.endsWith('/edit') || pathname.endsWith('/new') ? 'Edit goal' : 'Goal', root: false }
  if (pathname.startsWith('/goals')) return { title: 'Goal', root: false }
  if (pathname.startsWith('/habits')) return { title: 'Habit', root: false }
  if (pathname.startsWith('/focus/')) return { title: 'Focus', root: false }
  if (pathname.startsWith('/settings')) return { title: 'Settings', root: false }
  return { title: 'Dashboard', root: false }
}


export default function ContrastShell({ children, onQuick, onChat, briefCount }: {
  children: ReactNode
  onQuick: () => void
  onChat: () => void
  briefCount?: number
}) {
  const shell = useRef<HTMLDivElement>(null)
  const compact = useCompact(shell)
  const location = useLocation()
  const navigate = useNavigate()
  const path = location.pathname
  const params = new URLSearchParams(location.search)
  const sub = params.has('quick') ? 'Quick log' : params.has('ask') ? 'Ghostie'
    : params.has('checkin') ? 'Close the day'
    : params.has('feedback') ? 'Give feedback'
    : params.has('question') ? 'Follow-up'
    : params.has('block') ? 'Routine block'
    : params.has('log') ? 'Log time'
    : params.has('season') ? 'Season'
    : params.get('view') === 'day-plan' ? 'Today’s flexible plan'
    : params.has('new') || params.has('edit') || params.has('milestone')
      ? (path === '/tasks' ? 'Task' : path === '/habits' ? 'Habit' : path === '/challenges' ? 'Challenge' : params.has('edit') ? 'Edit goal' : 'New goal') : ''
  const page = sub ? { root: false, title: sub } : currentTitle(path)
  const tool = params.has('quick') || params.has('ask')
  const tab = tool ? '/more' : path === '/writing' ? '/habits' : phone.find(item => path === item.to || path.startsWith(item.to + '/'))?.to ?? '/more'
  const section = tool ? '' : path === '/writing' ? '/habits' : params.has('feedback') ? '/more' : path
  const isRoot = page.root && (compact ? phone.some(item => item.to === path) : !path.startsWith('/settings/') && !location.state?.detail)
  function back() {
    if (window.history.state?.idx > 0) navigate(-1)
    else navigate(sub ? path : path.startsWith('/goals/') ? '/goals' : path.startsWith('/habits/') ? '/habits' : '/', { replace: true })
  }
  const questions = useOpenQuestions()
  const count = briefCount ?? eligibleFollowUps(questions.data?.items ?? [], dateKey()).length

  // The phone scrolls its own main pane. Opening a tool or editor must not
  // inherit the previous screen's scroll offset. Restore on browser Back.
  const offsets = useRef(new Map<string, number>())
  useLayoutEffect(() => {
    const pane = document.getElementById('contrast-pane')
    if (!pane) return
    const map = offsets.current
    const key = location.key
    const restore = map.get(key) ?? 0
    const frame = requestAnimationFrame(() => {
      if (!location.hash) pane.scrollTop = restore
    })
    return () => {
      cancelAnimationFrame(frame)
      if (map.size >= 100) map.delete(map.keys().next().value!)
      map.set(key, pane.scrollTop)
    }
  }, [location.key, location.hash])

  useEffect(() => {
    const shortcut = (event: KeyboardEvent) => {
      if (event.defaultPrevented || document.querySelector('dialog[open]')) return
      if (!(event.ctrlKey || event.metaKey) || event.altKey || event.key.toLowerCase() !== 'k' || event.repeat) return
      const target = event.target
      if (target instanceof HTMLElement && (target.closest('input, textarea, select') || target.isContentEditable)) return
      event.preventDefault()
      navigate('/more')
    }
    window.addEventListener('keydown', shortcut)
    return () => window.removeEventListener('keydown', shortcut)
  }, [navigate])

  const link = (item: NavItem) => <Link key={item.to} to={item.to} aria-current={section === item.to || (!item.end && section.startsWith(item.to + '/')) ? 'page' : undefined} data-do={'tab:' + item.id} title={item.label} aria-label={item.label}>
    <Ico name={item.icon} size={17} /><span>{item.label}</span>{item.id === 'brief' && count > 0 ? <span className="badge">{count}</span> : null}
  </Link>

  const strip = <TimerStrip />
  return <div id="contrast-shell" ref={shell} data-compact={compact ? 'phone' : 'desktop'}>
    <a className="skip-link" href="#main-content">Skip to content</a>
    <div className="shellGrid">
      <aside className="side">
        <nav id="contrast-bar" aria-label="Main navigation">
          <Link to="/" className="brand" aria-label="Dashboard home" data-do="tab:today"><GhostMark /><span>Dashboard</span></Link>
          {day.map(link)}
          <div className="label">Progress</div>
          {progress.map(link)}
          <div className="navRule" />
          {manage.map(link)}
        </nav>
      </aside>
      <div id="contrast-scroll">
        <header id="contrast-head">
          <div className="line headLabel">
            {compact && isRoot ? <Link className="phone-brand brand" to="/">Dashboard</Link> : null}
            {!isRoot ? <button type="button" className="back" onClick={back}><Ico name="left" size={16} />Back</button> : <span className="breadcrumb desktop-crumb">Personal Dashboard</span>}
            <span className="crumb desktop-crumb"><Ico name="right" size={13} /></span>
            <b className="crumb desktop-crumb">{page.title}</b>
          </div>
          <div className="line tight">
            <button type="button" className="quick" onClick={onQuick}><Ico name="plus" size={15} />Quick log</button>
            <button type="button" className={compact ? "ghost" : "ghost outline"} aria-label="Ask Ghostie" onClick={onChat}><GhostMark /><span>{compact ? "Ghostie" : "Ask Ghostie"}</span></button>
          </div>
        </header>
        {!compact && strip}
        <div id="contrast-pane">
          <main id="main-content" tabIndex={-1}>{children}</main>
        </div>
      </div>
    </div>
    {compact && strip}
    <nav id="contrast-tabs" aria-label="Main navigation">
      {phone.map(item => <Link key={item.to} to={item.to} aria-current={tab === item.to ? "page" : undefined}>
        <Ico name={item.icon} size={20} /><span>{item.label}</span>
      </Link>)}
    </nav>
  </div>
}

function TimerStrip() {
  const { timers, elapsedMs, stop } = useTimer()
  const task = useSyncExternalStore(subscribeTaskTimer, taskTimerSnapshot, () => null)
  const [, bump] = useState(0)
  useEffect(() => {
    if (!task && timers.length === 0) return
    const id = window.setInterval(() => bump(value => value + 1), 1000)
    return () => window.clearInterval(id)
  }, [task, timers.length])
  return <div id="contrast-clock">{task || timers.length ? <div className="stack">
    {task && <div className="line tight">
      <Link className="left grow" to="/focus?task=1"><Ico name="clock" size={15}/>{task.title}</Link>
      <b className="num">{fmtElapsed(taskElapsedMs())}</b>
      <button type="button" className="link" onClick={() => stopTaskTimer()}>Stop</button>
    </div>}
    {timers.map(timer => <div className="line tight" key={timer.habitId}>
      <Link className="left grow" to={'/focus/' + timer.habitId}><Ico name="clock" size={15}/>{timer.habitName}</Link>
      <b className="num">{fmtElapsed(elapsedMs(timer.habitId))}</b>
      <button type="button" className="link" onClick={() => { void stop(timer.habitId).catch(() => undefined) }}>Stop</button>
    </div>)}
  </div> : null}</div>
}
