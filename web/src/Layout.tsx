import { useCallback, useEffect, useRef, useState, useSyncExternalStore } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { NavLink, Outlet, useLocation, useNavigate } from 'react-router-dom'
import './App.css'
import './ux.css'
import './shell.css'
import { TimerProvider } from './timer/TimerContext'
import { SKILL_GOALS_KEY } from './pages/habits/useSkillGoals'
import { SKILL_GOALS_CHANGED } from './skillGoals'
import { SessionWatcher } from './pages/focus/SessionWatcher'
import { MobileActionBar } from './components/MobileActionBar'
import { AssistantLauncher, DashboardChat } from './components/DashboardChat'
import { QuickLogSheet } from './components/QuickLog'
import { RouteErrorBoundary } from './components/RouteErrorBoundary'
import ContrastShell from './contrast/ContrastShell'
import { applyContrastAttribute, useContrast } from './contrast/release'
import { Icon, ListRow, Sheet, ToastProvider } from './ui'
import { useToast, type IconName } from './ui/hooks'
import { pendingWrites, startHabitSync, subscribe } from './offline/habitSync'
import { refreshPush } from './push'
import { WorkFeedbackSheet } from './pages/work/WorkFeedbackSheet'
import type { FeedbackContext } from './workBrief'

type Destination = { path: string; label: string; detail: string; keywords: string; icon: IconName }

// The daily destinations get the tab bar; everything else lives under More.
const primary: Destination[] = [
  { path: '/', label: 'Today', detail: 'Focus, next steps and your day', keywords: 'home dashboard now priorities day details carry over tasks check-in', icon: 'today' },
  { path: '/habits', label: 'Habits', detail: 'Practice, goals and streaks', keywords: 'skills timers rhythm sessions heatmap', icon: 'habits' },
  { path: '/challenges', label: 'Challenges', detail: 'Daily chains and counts', keywords: 'dont break the chain avoid streak quit mini habits', icon: 'chains' },
  { path: '/tasks', label: 'Plan', detail: 'Tasks and what is coming up', keywords: 'todo to-do tasks priorities backlog', icon: 'plan' },
]
const secondary: Destination[] = [
  { path: '/brief', label: 'Daily brief', detail: 'Follow-ups, calendar and personal priorities', keywords: 'owe waiting work agent questions schedule meetings', icon: 'review' },
  { path: '/goals', label: 'Goals', detail: 'Active goals, milestones and backlog', keywords: 'focus goals future short medium long term difficulty XP', icon: 'check' },
  { path: '/focus', label: 'Focus', detail: 'A full-screen timer for one habit', keywords: 'timer practice session stopwatch concentrate', icon: 'play' },
  { path: '/stats', label: 'Stats', detail: 'Your year across every habit', keywords: 'statistics progress year months streaks hours insights', icon: 'review' },
  { path: '/health', label: 'Health', detail: 'Readiness and health trends', keywords: 'sleep heart steps garmin stress body battery', icon: 'health' },
  { path: '/settings', label: 'Settings', detail: 'Targets, baselines and connections', keywords: 'preferences configuration', icon: 'settings' },
]
const connect: Destination = { path: '/settings/connect', label: 'Connect', detail: 'Connected accounts and data sources', keywords: 'integrations sync import garmin google slack email calendar hevy apple health', icon: 'connect' }
const chatAudit: Destination = { path: '/settings/chat-audit', label: 'Chat audit', detail: 'Private requests and replies from the last 7 days', keywords: 'assistant history conversations unsupported', icon: 'chat' }
const routine: Destination = { path: '/schedule', label: 'Routine', detail: 'Weekly template and protected time', keywords: 'schedule calendar timetable agenda routine week template', icon: 'schedule' }
const all = [...primary, connect, chatAudit, routine, ...secondary]

const matches = (d: Destination, pathname: string) => d.path === '/' ? pathname === '/' : pathname === d.path || pathname.startsWith(`${d.path}/`)
const sideClass = ({ isActive }: { isActive: boolean }) => isActive ? 'side-link active' : 'side-link'
const tabClass = ({ isActive }: { isActive: boolean }) => isActive ? 'tab-link active' : 'tab-link'

export default function Layout() {
  const queryClient = useQueryClient()
  const contrast = useContrast()
  useEffect(() => {
    const goalChanged = (event: StorageEvent) => {
      if (event.key === 'pd:hour-goals-changed') {
        void queryClient.invalidateQueries({ queryKey: ['goals'] })
      }
      if (event.key === SKILL_GOALS_CHANGED) {
        void queryClient.invalidateQueries({ queryKey: SKILL_GOALS_KEY })
        void queryClient.invalidateQueries({ queryKey: ['focus-goals'] })
      }
    }
    window.addEventListener('storage', goalChanged)
    return () => window.removeEventListener('storage', goalChanged)
  }, [queryClient])
  useEffect(() => { applyContrastAttribute() }, [contrast])
  const main = useRef<HTMLElement>(null)
  const searchInput = useRef<HTMLInputElement>(null)
  const location = useLocation()
  const navigate = useNavigate()
  const [moreOpen, setMoreOpen] = useState(false)
  const [quickOpen, setQuickOpen] = useState(false)
  const [chatOpen, setChatOpen] = useState(false)
  const [scope, setScope] = useState<{ kind: 'owe'; key: string } | { kind: 'goal'; habitId: number; routeKey: string } | null>(null)
  const openChat = () => { setScope(null); setChatOpen(true) }
  const openOweChat = (key: string) => { setScope({ kind: 'owe', key }); setChatOpen(true) }
  const openGoalChat = (habitId: number) => { setScope({ kind: 'goal', habitId, routeKey: location.key }); setChatOpen(true) }
  const [feedback, setFeedback] = useState<FeedbackContext | null>(null)
  const [feedbackRevision, setFeedbackRevision] = useState(0)
  const openFeedback = (context: FeedbackContext = {}) => setFeedback(context)
  const [query, setQuery] = useState('')
  const current = all.find(d => matches(d, location.pathname))
  const inMore = !primary.some(d => matches(d, location.pathname))
  const q = query.trim().toLocaleLowerCase()
  const results = q ? all.filter(d => `${d.label} ${d.detail} ${d.keywords}`.toLocaleLowerCase().includes(q)) : secondary

  const openMore = useCallback(() => { setQuery(''); setMoreOpen(true) }, [])

  // The app icon's Quick log shortcut opens /?quick=1; closing the sheet tidies the address.
  const quickFromUrl = new URLSearchParams(location.search).get('quick') === '1'
  const askFromUrl = new URLSearchParams(location.search).get('ask') === '1'
  const openTool = (tool: 'ask' | 'quick') => {
    const params = new URLSearchParams(location.search)
    if (params.get(tool) === '1') return
    params.delete('ask')
    params.delete('quick')
    params.set(tool, '1')
    navigate({ search: params.toString(), hash: location.hash }, { state: { tool } })
  }
  const closeTool = () => {
    if (location.state?.tool && window.history.state?.idx > 0) { navigate(-1); return }
    const params = new URLSearchParams(location.search)
    params.delete('ask')
    params.delete('quick')
    navigate({ search: params.toString(), hash: location.hash }, { replace: true })
  }
  const closeQuick = useCallback(() => {
    setQuickOpen(false)
    const params = new URLSearchParams(location.search)
    if (params.get('quick') !== '1') return
    params.delete('quick')
    navigate({ pathname: location.pathname, search: params.size ? `?${params}` : '' }, { replace: true })
  }, [location.search, location.pathname, navigate])
  const closeMore = useCallback(() => setMoreOpen(false), [])

  useEffect(() => {
    document.title = `${current?.label ?? (location.pathname === '/more' ? 'More' : 'Dashboard')} · Personal Dashboard`
    const content = document.getElementById('main-content')
    if (content instanceof HTMLElement) content.focus({ preventScroll: true })
    // A link to a section (/stats#levels) lands on it; any other page change starts at the top.
    // Child effects run first, so a section already on screen is found here.
    const target = location.hash ? document.getElementById(decodeURIComponent(location.hash.slice(1))) : null
    if (target) target.scrollIntoView({ block: 'start' })
    else {
      window.scrollTo({ top: 0 })
      if (content) content.scrollTop = 0
    }
  }, [location.pathname, location.hash, current?.label])

  // Focus the search box once the sheet has opened (desktop keyboard users).
  useEffect(() => { if (moreOpen && window.matchMedia('(min-width: 1024px)').matches) searchInput.current?.focus() }, [moreOpen])

  useEffect(() => {
    const shortcut = (event: KeyboardEvent) => {
      if (!(event.ctrlKey || event.metaKey) || event.altKey || event.key.toLowerCase() !== 'k' || event.repeat || event.defaultPrevented) return
      const target = event.target
      if (target instanceof HTMLElement && (target.closest('input, textarea, select') || target.isContentEditable)) return
      if (document.querySelector('dialog[open]')) return
      if (contrast) return
      event.preventDefault(); openMore()
    }
    window.addEventListener('keydown', shortcut)
    return () => window.removeEventListener('keydown', shortcut)
  }, [openMore, contrast])

  const sheets = <>
      {!contrast && <DashboardChat open={chatOpen && !scope} onClose={() => setChatOpen(false)} onFeedbackSaved={() => setFeedbackRevision(version => version + 1)} />}
      {scope?.kind === 'owe' && <DashboardChat key={scope.key} oweItemKey={scope.key} open={chatOpen} onClose={() => setChatOpen(false)}
        onOpenFeedback={ctx => { setChatOpen(false); openFeedback(ctx) }}
        onFeedbackSaved={() => setFeedbackRevision(version => version + 1)} />}
      {scope?.kind === 'goal' && scope.routeKey === location.key && <DashboardChat key={'goal-' + scope.habitId} goalHabitId={scope.habitId} open={chatOpen} onClose={() => setChatOpen(false)}
        onFeedbackSaved={() => setFeedbackRevision(version => version + 1)} />}
      {feedback && <WorkFeedbackSheet context={feedback} onChange={() => setFeedbackRevision(version => version + 1)}
        onClose={() => setFeedback(current => current === feedback ? null : current)}/>}
      {!contrast && <QuickLogSheet open={quickOpen || quickFromUrl} onClose={closeQuick} />}
      <HabitSync />
      <UpdatePrompt />
  </>

  if (contrast) return <TimerProvider>
    <SessionWatcher />
    <ToastProvider>
      <ContrastShell onQuick={() => openTool('quick')} onChat={() => openTool('ask')}>
        <div hidden={quickFromUrl || askFromUrl}>
          <RouteErrorBoundary key={location.pathname}><Outlet context={{ feedbackRevision, openChat: () => openTool('ask'), openOweChat, openGoalChat, openFeedback }} /></RouteErrorBoundary>
        </div>
        <DashboardChat inline open={askFromUrl && !quickFromUrl} onClose={closeTool} onFeedbackSaved={() => setFeedbackRevision(version => version + 1)} />
        <QuickLogSheet inline open={quickFromUrl} onClose={closeTool} />
      </ContrastShell>
      {sheets}
    </ToastProvider>
  </TimerProvider>

  return <TimerProvider>
    <SessionWatcher />
    <ToastProvider>
      <div className="app dashboard-shell">
        <a className="skip-link" href="#main-content">Skip to content</a>

        <aside className="desktop-sidebar" aria-label="Dashboard navigation">
          <NavLink to="/" className="sidebar-brand" aria-label="Personal Dashboard home"><span className="brand">Personal<br />Dashboard</span></NavLink>
          <nav className="sidebar-groups" aria-label="Main navigation">
            <div className="sidebar-group">
              {primary.map(d => <NavLink key={d.path} to={d.path} end={d.path === '/'} className={sideClass}><Icon name={d.icon} /><span>{d.label}</span></NavLink>)}
            </div>
            <div className="sidebar-group">
              <h2>More</h2>
              {secondary.map(d => <NavLink key={d.path} to={d.path} className={sideClass}><Icon name={d.icon} /><span>{d.label}</span></NavLink>)}
            </div>
          </nav>
        </aside>

        <div className="shell-content">
          <main id="main-content" ref={main} tabIndex={-1}>
            <RouteErrorBoundary key={location.pathname}><div className="route-view"><Outlet context={{feedbackRevision, openChat, openOweChat, openGoalChat, openFeedback}} /></div></RouteErrorBoundary>
          </main>
        </div>

        <nav className="tab-bar" aria-label="Main navigation">
          {primary.map(d => <NavLink key={d.path} to={d.path} end={d.path === '/'} className={tabClass}><Icon name={d.icon} /><span>{d.label}</span></NavLink>)}
          <button type="button" className={`tab-link${inMore ? ' active' : ''}`} onClick={openMore} aria-haspopup="dialog" aria-expanded={moreOpen} aria-current={inMore ? 'page' : undefined}>
            <Icon name="more" /><span>More</span>
          </button>
        </nav>

        <Sheet open={moreOpen} onClose={closeMore} title="More" labelledBy="more-sheet-title">
          <div className="more-search">
            <Icon name="search" />
            <label className="ui-sr-only" htmlFor="page-search">Search pages</label>
            <input id="page-search" ref={searchInput} type="search" value={query} placeholder="Find a page" autoComplete="off"
              onChange={e => setQuery(e.target.value)}
              onKeyDown={e => { if (e.key === 'Enter' && results[0]) { e.preventDefault(); closeMore(); navigate(results[0].path) } }} />
          </div>
          <p className="ui-sr-only" role="status">{q ? `${results.length} pages found.` : ''}</p>
          <nav aria-label="More pages" className="ui-list">
            {!q && <ListRow title="Give feedback" icon="feedback" onClick={() => { closeMore(); openFeedback() }} />}
            {results.map(d => <ListRow key={d.path} to={d.path} icon={d.icon} title={d.label} meta={d.detail}
              current={q ? d === current : matches(d, location.pathname)} onClick={closeMore} />)}
            {results.length === 0 && <p className="more-empty">No page matches “{query}”.</p>}
          </nav>
        </Sheet>
      </div>
      <MobileActionBar onQuickLog={() => setQuickOpen(true)} />
      <AssistantLauncher onOpen={openChat} />
      {/* Desktop entry point; on phones the action bar opens its own. */}
      {sheets}
    </ToastProvider>
  </TimerProvider>
}

/**
 * Offers a reload once the service worker has saved a newer version (it opens
 * from the saved copy, so otherwise the new one only shows on a later open).
 * Quiet when this page already runs that version.
 */
function UpdatePrompt() {
  const toast = useToast()
  const shown = useRef(false)
  useEffect(() => {
    const sw = 'serviceWorker' in navigator ? navigator.serviceWorker : null
    if (!sw) return
    const running = [...document.scripts].map(s => s.src ? new URL(s.src).pathname : '').filter(p => p.startsWith('/assets/'))
    const offer = (files: unknown) => {
      if (!Array.isArray(files) || files.length === 0 || shown.current || running.length === 0) return
      if (running.every(p => files.includes(p))) return // already on the saved build
      shown.current = true
      toast.show({ message: 'Update ready', action: { label: 'Reload', onClick: () => window.location.reload() }, duration: 30 * 60_000 })
    }
    const onMessage = (event: MessageEvent) => { if (event.data?.type === 'build-ready') offer(event.data.files) }
    sw.addEventListener('message', onMessage)
    // The worker may have saved a newer build before this mounted (during sign-in,
    // say). Offer it only when this page is provably the build it replaced (on the
    // saved "previous" list): a page loaded fresh from the network can be newer
    // than what's saved, and must not be sent back to it.
    let live = true
    const list = (c: Cache, key: string) => c.match(key).then(r => r ? r.json() as Promise<unknown> : null)
    void caches.open('pd-shell-v1').then(async c => {
      const [current, previous] = await Promise.all([list(c, '/__build/current'), list(c, '/__build/previous')])
      if (!live || !Array.isArray(previous) || !running.every(p => previous.includes(p))) return
      offer(current)
    }).catch(() => { /* no saved build */ })
    return () => { live = false; sw.removeEventListener('message', onMessage) }
  }, [toast])
  return null
}

/** Sends habit taps saved while offline, and says how many are still waiting. */
function HabitSync() {
  const toast = useToast()
  const qc = useQueryClient()
  const waiting = useSyncExternalStore(subscribe, pendingWrites).length
  // Keep this device's push subscription and time zone current for reminders.
  useEffect(() => { void refreshPush() }, [])
  useEffect(() => {
    startHabitSync((w, reason) => toast.show({ message: `Couldn't sync ${w.habitName} (${w.date}): ${reason}`, tone: 'error', duration: 10000 }))
    const synced = () => {
      toast.show({ message: 'Offline taps synced.' })
      void qc.invalidateQueries({ queryKey: ['today-bundle'] })
      void qc.invalidateQueries({ queryKey: ['goals'] })
      void qc.invalidateQueries({ queryKey: ['stats'] })
    }
    window.addEventListener('pd:habits-synced', synced)
    return () => window.removeEventListener('pd:habits-synced', synced)
  }, [toast, qc])
  if (!waiting) return null
  return <p className="sync-note" role="status">{waiting} {waiting === 1 ? 'tap' : 'taps'} saved offline · will sync when you're back online</p>
}
