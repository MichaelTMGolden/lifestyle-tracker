import { useNavigate } from 'react-router-dom'
import { useWriting } from '../../ghostie/writing/useWriting'
import { Home, SyncBanner, type View } from './GhostieWritingPage'
import './writing-dashboard.css'

/** Dashboard entry uses the same durable owner snapshot, ranking and outbox as the offline workspace. */
export default function ContrastWritingHome() {
  const w = useWriting()
  const navigate = useNavigate()
  function open(v: View) {
    const params = new URLSearchParams({ from: '/writing' })
    if (v.name === 'card') {
      params.set('open', 'card')
      if (v.runId) params.set('run', v.runId)
    } else if (v.name === 'receipt') {
      params.set('open', 'receipt')
      params.set('completion', v.key)
    } else {
      params.set('view', v.name)
      if (v.drillId) params.set('drill', v.drillId)
    }
    navigate('/ghostie/writing?' + params, { state: { writingDashboard: true } })
  }
  if (w.phase === 'loading') return <p role="status">Opening Ghostie Writing…</p>
  if (w.phase === 'no-owner') return <>
    <h1>Ghostie Writing</h1>
    <p role="status">Connect once to open your exercises on this device.</p>
    <button className="link" onClick={() => open({ name: 'home' })}>Open Writing</button>
  </>
  return <>
    <SyncBanner snap={w.snap} durable={w.durable} onRetry={async () => { await w.sync.resume(); await w.syncNow() }} />
    <Home contrast snap={w.snap} sync={w.sync} onOpen={runId => open({ name: 'card', runId })} onNavigate={open} onFinish={() => navigate('/')} />
  </>
}
