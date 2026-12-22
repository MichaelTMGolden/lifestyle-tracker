import { Suspense, lazy } from 'react'
import { Link, Navigate, Route, Routes, useLocation } from 'react-router-dom'
import Layout from './Layout'
import { useContrast } from './contrast/release'

const pages = {
  today: () => import('./pages/TodayPage'),
  brief: () => import('./pages/BriefPage'),
  habits: () => import('./pages/HabitsPage'),
  habit: () => import('./pages/HabitPage'),
  challenges: () => import('./pages/ChallengesPage'),
  goals: () => import('./pages/goals/GoalsPage'),
  stats: () => import('./pages/StatsPage'),
  focus: () => import('./pages/FocusPage'),
  plan: () => import('./pages/TasksPage'),
  schedule: () => import('./pages/SchedulePage'),
  connect: () => import('./pages/ConnectionsPage'),
  settings: () => import('./pages/SettingsPage'),
  health: () => import('./pages/HealthPage'),
  ghostieWriting: () => import('./pages/ghostie/GhostieWritingPage'),
}
const TodayPage = lazy(pages.today)
const BriefPage = lazy(pages.brief)
const SchedulePage = lazy(pages.schedule)
const TasksPage = lazy(pages.plan)
const HabitsPage = lazy(pages.habits)
const HabitPage = lazy(pages.habit)
const ChallengesPage = lazy(pages.challenges)
const GoalsPage = lazy(pages.goals)
const StatsPage = lazy(pages.stats)
const FocusPage = lazy(pages.focus)
const ConnectionsPage = lazy(pages.connect)
const SettingsPage = lazy(pages.settings)
const HealthPage = lazy(pages.health)
const GhostieWritingPage = lazy(pages.ghostieWriting)

// Once the app is idle, load every page's code: switching tabs is instant and
// the service worker caches them, so pages not yet visited still open offline.
if (import.meta.env.PROD) {
  const preload = async () => {
    await Promise.allSettled(Object.values(pages).map(load => load()))
    // Hand the loaded files to the service worker: on a first visit they were
    // fetched before it was installed, so it never saw them.
    const reg = 'serviceWorker' in navigator ? await navigator.serviceWorker.ready : null
    const urls = performance.getEntriesByType('resource').map(e => e.name).filter(u => new URL(u).pathname.startsWith('/assets/'))
    reg?.active?.postMessage({ type: 'cache-assets', urls })
  }
  // After the page has loaded and its data has had time to arrive, so these
  // downloads never queue in front of what is on screen.
  const later = () => setTimeout(() => {
    if ('requestIdleCallback' in window) requestIdleCallback(() => void preload(), { timeout: 4000 })
    else void preload()
  }, 2500)
  if (document.readyState === 'complete') later()
  else window.addEventListener('load', later, { once: true })
}
const ContrastToday = lazy(() => import('./contrast/ContrastToday'))
const ContrastGoals = lazy(() => import('./contrast/ContrastGoals'))
const ContrastWriting = lazy(() => import('./pages/ghostie/ContrastWritingHome'))
const ContrastSkillDetail = lazy(() => import('./contrast/ContrastGoals').then(module => ({ default: module.ContrastSkillDetail })))
const ContrastHourDetail = lazy(() => import('./contrast/ContrastGoals').then(module => ({ default: module.ContrastHourDetail })))
const ContrastHourEditor = lazy(() => import('./contrast/ContrastGoals').then(module => ({ default: module.ContrastHourEditor })))
const ContrastMore = lazy(() => import('./contrast/ContrastMore'))
const KitPage = lazy(() => import('./pages/KitPage'))
const ChatAuditPage = lazy(() => import('./pages/ChatAuditPage'))
const loading = <p className="route-loading" role="status">Loading your dashboard…</p>

function LegacyRedirect({ pathname }: { pathname: string }) {
  const { search, hash } = useLocation()
  return <Navigate to={{ pathname, search, hash }} replace />
}

export default function AppRoutes() {
  const { search } = useLocation()
  const checkIn = new URLSearchParams(search).get('checkin') === '1'
  const contrast = useContrast()
  return <Routes>
    {/* Full-screen phone flow with its own header; the Writing skin stays inside it. */}
    <Route path="/ghostie/writing" element={<Suspense fallback={loading}><GhostieWritingPage /></Suspense>} />
    <Route element={<Layout />}>
      <Route path="/" element={<Suspense fallback={loading}>{contrast && !checkIn ? <ContrastToday /> : <TodayPage />}</Suspense>} />
      <Route path="/writing" element={<Suspense fallback={loading}>{contrast ? <ContrastWriting /> : <Navigate to="/ghostie/writing" replace />}</Suspense>} />
      <Route path="/day" element={<LegacyRedirect pathname="/" />} />
      <Route path="/brief" element={<Suspense fallback={loading}><BriefPage /></Suspense>} />
      <Route path="/tasks" element={<Suspense fallback={loading}><TasksPage /></Suspense>} />
      <Route path="/connect" element={<LegacyRedirect pathname="/settings/connect" />} />
      <Route path="/habits" element={<Suspense fallback={loading}><HabitsPage /></Suspense>} />
      <Route path="/habits/:id" element={<Suspense fallback={loading}><HabitPage /></Suspense>} />
      <Route path="/challenges" element={<Suspense fallback={loading}><ChallengesPage /></Suspense>} />
      <Route path="/goals" element={<Suspense fallback={loading}>{contrast ? <ContrastGoals /> : <GoalsPage />}</Suspense>} />
      <Route path="/goals/hours/new" element={<Suspense fallback={loading}><ContrastHourEditor /></Suspense>} />
      <Route path="/goals/hours/:id/edit" element={<Suspense fallback={loading}><ContrastHourEditor /></Suspense>} />
      <Route path="/goals/hours/:id" element={<Suspense fallback={loading}><ContrastHourDetail /></Suspense>} />
      <Route path="/goals/:id" element={<Suspense fallback={loading}>{contrast ? <ContrastSkillDetail /> : <GoalsPage />}</Suspense>} />
      <Route path="/more" element={<Suspense fallback={loading}>{contrast ? <ContrastMore /> : <Navigate to="/" replace />}</Suspense>} />
      <Route path="/focus" element={<Suspense fallback={loading}><FocusPage /></Suspense>} />
      <Route path="/focus/:id" element={<Suspense fallback={loading}><FocusPage /></Suspense>} />
      <Route path="/stats" element={<Suspense fallback={loading}><StatsPage /></Suspense>} />
      <Route path="/schedule" element={<Suspense fallback={loading}><SchedulePage /></Suspense>} />
      <Route path="/settings" element={<Suspense fallback={loading}><SettingsPage /></Suspense>} />
      <Route path="/settings/connect" element={<Suspense fallback={loading}><ConnectionsPage /></Suspense>} />
      <Route path="/settings/chat-audit" element={<Suspense fallback={loading}><ChatAuditPage /></Suspense>} />
      <Route path="/health" element={<Suspense fallback={loading}><HealthPage /></Suspense>} />
      <Route path="/kit" element={<Suspense fallback={loading}><KitPage /></Suspense>} />
      {/* Hidden in v2 (their data stays): old links and bookmarks land on Today. */}
      {['/health/:key', '/nutrition', '/artist', '/review', '/bingo'].map(path => <Route key={path} path={path} element={<Navigate to="/" replace />} />)}
      <Route path="*" element={<section className="card"><h1>Page not found</h1><p>This dashboard page does not exist.</p><Link className="btn" to="/">Back to Today</Link></section>} />
    </Route>
  </Routes>
}
