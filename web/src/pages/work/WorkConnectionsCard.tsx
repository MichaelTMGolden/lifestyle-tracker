import { useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { useSearchParams } from 'react-router-dom'
import { Button, Card, Pill } from '../../ui'
import { useWorkSetup, workBriefApi, workResultKey, workSetupKey, workSourceNames, workSources, type WorkSource } from '../../workBrief'
import './workBrief.css'

const returnMessages: Record<string, string> = {
  connected: 'Connection completed.', denied: 'Authorization was cancelled.',
  retry: 'Connection could not be completed. Try connecting again.',
  'wrong-account': 'Choose the Google account or Slack workspace configured for this connection.',
}

export function WorkConnectionsCard() {
  const setup = useWorkSetup(), qc = useQueryClient()
  const [params, setParams] = useSearchParams()
  const returnSource = params.get('work_source')
  const returned = workSources.find(s => s === returnSource)
  const returnResult = params.get('work_result')
  const [busy, setBusy] = useState<WorkSource | null>(null)
  const [error, setError] = useState('')
  async function change(source: WorkSource, connected: boolean) {
    if (busy) return
    setBusy(source); setError('')
    if (returned) { const next = new URLSearchParams(params); next.delete('work_result'); next.delete('work_source'); setParams(next, {replace:true,preventScrollReset:true}) }
    try {
      if (connected) {
        await workBriefApi.disconnect(source)
        qc.removeQueries({queryKey:workResultKey})
        await qc.invalidateQueries({queryKey:workSetupKey})
      } else {
        const { url } = await workBriefApi.connect(source)
        window.location.assign(url)
      }
    } catch (e) { setError(e instanceof Error ? e.message : 'Couldn’t change the work connection.') }
    finally { setBusy(null) }
  }
  return <section id="work-brief" aria-labelledby="wb-connect-title">
    <Card title={<span id="wb-connect-title">Work brief</span>} as="div">
      <p className="cn-muted">Connect your work calendar to include meeting titles and times when Claude plans your day. Your brief can also use recent work email, Slack DMs and mentions.</p>
      {returned && returnResult && Object.hasOwn(returnMessages,returnResult) && <p className="cn-p" role="status">{workSourceNames[returned]} · {returnMessages[returnResult]}</p>}
      {setup.isPending ? <p className="cn-muted" role="status">Checking setup…</p> :
        setup.isError ? <><p className="cn-error" role="alert">{setup.error.message}</p><Button size="sm" onClick={() => void setup.refetch()}>Retry</Button></> : <>
          {workSources.map(source => {
            const data = setup.data.connections[source]
            if (!data) return <div key={source} className="wb-connection">
              <div><b>{workSourceNames[source]}</b><small>Available after the dashboard server updates</small></div>
            </div>
            return <div key={source} className="wb-connection">
              <div><b>{workSourceNames[source]}</b><small>{!data.configured ? 'Server setup required' : data.connected ? 'Connected · Read-only' : 'Ready to connect'}</small>
                {data.viaPersonalAccount && <small>Shared calendar · Personal Google account</small>}</div>
              {(data.configured || data.connected) && <Button size="sm" variant={data.connected ? 'quiet' : 'ghost'} disabled={!!busy}
                aria-label={(data.connected ? 'Disconnect ' : 'Connect ') + workSourceNames[source]} onClick={() => void change(source,data.connected)}>
                {busy === source ? 'Working…' : data.connected ? 'Disconnect' : 'Connect'}</Button>}
            </div>
          })}
          <div className="wb-connection"><div><b>Claude</b><small>Work brief generation</small></div>
            <Pill tone={setup.data.claudeConfigured ? 'good' : undefined}>{setup.data.claudeConfigured ? 'Key configured' : 'Server setup required'}</Pill></div>
          {(!setup.data.claudeConfigured || workSources.some(s => !setup.data.connections[s]?.configured)) &&
            <a className="wb-link" href="https://github.com/MichaelTMGolden/lifestyle-tracker/blob/main/docs/work-brief.md" target="_blank" rel="noopener noreferrer">Work brief setup guide ↗</a>}
        </>}
      {error && <p className="cn-error" role="alert">{error}</p>}
    </Card>
  </section>
}
