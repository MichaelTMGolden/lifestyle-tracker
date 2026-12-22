import { useEffect, useRef, useState, useSyncExternalStore, type ReactNode, type RefObject } from 'react'
import { NavLink, useLocation, useNavigate } from 'react-router-dom'
import { useTimer } from '../timer/useTimer'
import { fmtElapsed } from '../lib'
import { eligibleFollowUps } from './present'
import { useOpenQuestions } from '../openQuestions'
import { dateKey } from '../dailyPlanning'
import { GhostMark, Ico, type IconName } from './icons'
import { applyContrastAttribute, contrastEnabled, subscribeContrast } from './release'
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
  if (titles[pathname]) return { title: titles[pathname], root: true }
  if (pathname.startsWith('/goals/hours')) return { title: pathname.endsWith('/edit') || pathname.endsWith('/new') ? 'Edit goal' : 'Goal', root: false }
  if (pathname.startsWith('/goals')) return { title: 'Goal', root: false }
  if (pathname.startsWith('/habits')) return { title: 'Habit', root: false }
  if (pathname.startsWith('/focus/')) return { title: 'Focus', root: false }
  if (pathname.startsWith('/settings')) return { title: 'Settings', root: false }
  return { title: 'Dashboard', root: false }
}

export function useContrast() {
  return useSyncExternalStore(subscribeContrast, contrastEnabled, () => false)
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
  const page = currentTitle(location.pathname)
  const questions = useOpenQuestions()
  const count = briefCount ?? eligibleFollowUps(questions.data?.items ?? [], dateKey()).length
  useEffect(() => { applyContrastAttribute() }, [])
  useEffect(() => {
    const shortcut = (event: KeyboardEvent) => {
      if (!(event.ctrlKey || event.metaKey) || event.altKey || event.key.toLowerCase() !== 'k' || event.repeat) return
      const target = event.target
      if (target instanceof HTMLElement && (target.closest('input, textarea, select') || target.isContentEditable)) return
      event.preventDefault()
      navigate('/more')
    }
    window.addEventListener('keydown', shortcut)
    return () => window.removeEventListener('keydown', shortcut)
  }, [navigate])

  const link = (item: NavItem) => <NavLink key={item.to} to={item.to} end={item.end} data-do={'tab:' + item.id} aria-label={item.label}>
    <Ico name={item.icon} size={17} /><span>{item.label}</span>{item.id === 'brief' && count > 0 ? <span className="badge">{count}</span> : null}
  </NavLink>

  const strip = <TimerStrip />
  return <div id="contrast-shell" ref={shell} data-compact={compact ? 'phone' : 'desktop'}>
    <a className="skip-link" href="#main-content">Skip to content</a>
    <div className="shellGrid">
      <aside className="side">
        <nav id="contrast-bar" aria-label="Main navigation">
          <NavLink to="/" end className="brand" aria-label="Dashboard home" data-do="tab:today"><GhostMark /><span>Dashboard</span></NavLink>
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
            {compact && page.root ? <span className="phone-brand brand"><GhostMark /><span>Dashboard</span></span> : null}
            {!page.root ? <button type="button" className="back" onClick={() => navigate(-1)}><Ico name="left" size={16} />Back</button> : <span className="breadcrumb desktop-crumb">Personal Dashboard</span>}
            <span className="crumb desktop-crumb"><Ico name="right" size={13} /></span>
            <b className="crumb desktop-crumb">{page.title}</b>
          </div>
          <div className="line tight">
            <button type="button" className="quick" onClick={onQuick}><Ico name="plus" size={15} />Quick log</button>
            <button type="button" className="ghost outline" aria-label="Ask Ghostie" onClick={onChat}><GhostMark /><span>Ask Ghostie</span></button>
          </div>
        </header>
        {!compact && strip}
        <main id="main-content" tabIndex={-1}>{children}</main>
      </div>
    </div>
    {compact && strip}
    <nav id="contrast-tabs" aria-label="Main navigation">
      {phone.map(item => <NavLink key={item.to} to={item.to} end={item.end}>
        <Ico name={item.icon} size={18} /><span>{item.label}</span>
      </NavLink>)}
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
      <span className="left grow">{task.title}</span>
      <b className="num">{fmtElapsed(taskElapsedMs())}</b>
      <button type="button" className="link" onClick={() => stopTaskTimer()}>Stop</button>
    </div>}
    {timers.map(timer => <div className="line tight" key={timer.habitId}>
      <NavLink className="left grow" to={'/focus/' + timer.habitId}>{timer.habitName}</NavLink>
      <b className="num">{fmtElapsed(elapsedMs(timer.habitId))}</b>
      <button type="button" className="link" onClick={() => { void stop(timer.habitId).catch(() => undefined) }}>Stop</button>
    </div>)}
  </div> : null}</div>
}
