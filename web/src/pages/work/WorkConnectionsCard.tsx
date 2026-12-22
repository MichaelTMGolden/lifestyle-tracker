import { useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { useOutletContext, useSearchParams } from 'react-router-dom'
import { Button, Card, Pill } from '../../ui'
import { useWorkSetup, workBriefApi, workResultKey, workSetupKey, workSourceNames, workSources, workTrackers, type ConnectionSource } from '../../workBrief'
import './workBrief.css'

const returnMessages: Record<string, string> = {
  connected: 'Connection completed.', denied: 'Authorization was cancelled.',
  retry: 'Connection could not be completed. Try connecting again.',
  'wrong-account': 'Choose the Google account or Slack workspace configured for this connection.',
}

export function WorkConnectionsCard({ only }: { only?: 'personal-gmail' | 'work-brief' } = {}) {
  const setup = useWorkSetup(), qc = useQueryClient()
  const { openChat } = useOutletContext<{ openChat: () => void }>()
  const personal = setup.data?.connections['personal-gmail']
  const [params, setParams] = useSearchParams()
  const returnSource = params.get('work_source')
  const returned = workSources.find(s => s === returnSource)
  const returnResult = params.get('work_result')
  const [busy, setBusy] = useState<ConnectionSource | null>(null)
  const [error, setError] = useState<{ source: ConnectionSource; message: string } | null>(null)
  async function change(source: ConnectionSource, disconnect: boolean) {
    if (busy) return
    setBusy(source); setError(null)
    if (returned || returnSource === 'personal-gmail') {
      const next = new URLSearchParams(params)
      next.delete('work_result')
      next.delete('work_source')
      setParams(next, { replace: true, preventScrollReset: true })
    }
    try {
      if (disconnect) {
        await workBriefApi.disconnect(source)
        if (source === 'personal-gmail') window.dispatchEvent(new Event('personal-gmail-disconnected'))
        else qc.removeQueries({queryKey:workResultKey})
        await qc.invalidateQueries({queryKey:workSetupKey})
      } else {
        const { url } = await workBriefApi.connect(source)
        window.location.assign(url)
      }
    } catch (e) { setError({source, message: e instanceof Error ? e.message : 'Couldn’t change the connection.'}) }
    finally { setBusy(null) }
  }
  return <>
  {only !== 'work-brief' && <section id="personal-gmail" aria-labelledby="personal-gmail-title">
    <Card title={<span id="personal-gmail-title">Personal Gmail</span>} as="div"
      aside={personal?.connected && <Pill tone="good">Connected</Pill>}>
      <p className="cn-muted">Use your personal Google account to check important unread mail and review subscriptions in chat. Google asks for permission to manage mail so you can archive selected messages after a preview.</p>
      {returnSource === 'personal-gmail' && returnResult && Object.hasOwn(returnMessages,returnResult) &&
        <p className="cn-p" role="status">{returnResult === 'wrong-account'
          ? 'Choose the personal Google account set up for this dashboard.' : returnMessages[returnResult]}</p>}
      {setup.isPending ? <p className="cn-muted" role="status">Checking setup…</p> :
        setup.isError ? <div className="cn-row"><p className="cn-error" role="alert">{setup.error.message}</p><Button size="sm" onClick={() => void setup.refetch()}>Retry</Button></div> :
        !personal?.configured && !personal?.connected ? <p className="cn-p">Personal Gmail needs server setup.</p> :
        <div className="cn-row">
          {personal.connected && <Button size="sm" icon="ghost" onClick={openChat}>Open chat</Button>}
          {personal.configured && <Button size="sm" variant={personal.connected ? 'quiet' : 'primary'} disabled={!!busy}
            aria-label={personal.connected ? 'Reconnect personal Gmail' : 'Connect personal Gmail'}
            onClick={() => void change('personal-gmail', false)}>{personal.connected ? 'Reconnect' : 'Connect personal Gmail'}</Button>}
          {personal.connected && <Button size="sm" variant="quiet" disabled={!!busy}
            aria-label="Disconnect personal Gmail" onClick={() => void change('personal-gmail', true)}>Disconnect</Button>}
          {busy === 'personal-gmail' && <span className="cn-muted" role="status">Working…</span>}
        </div>}
      {error?.source === 'personal-gmail' && <p className="cn-error" role="alert">{error.message}</p>}
    </Card>
  </section>}
  {only !== 'personal-gmail' && <section id="work-brief" aria-labelledby="wb-connect-title">
    <Card title={<span id="wb-connect-title">Work brief</span>} as="div">
      <p className="cn-muted">The daily brief checks connected work sources at 8 am Dublin time every day and when you refresh. OpenAI receives selected work message excerpts, work meeting details, work-item titles and statuses, and relevant saved feedback. The dashboard builds the personal section directly from your records.</p>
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
          {workTrackers.map(tracker => {
            const configured = setup.data.trackerSetup?.[tracker]
            return <div key={tracker} className="wb-connection">
              <div><b>{workSourceNames[tracker]}</b><small>{tracker === 'github' ? 'Issues and pull requests in selected repositories' : 'Issues in selected projects'}</small></div>
              <Pill tone={configured ? 'good' : undefined}>{configured == null ? 'Waiting for server update' : configured ? 'Configured · Read-only' : 'Server setup required'}</Pill>
            </div>
          })}
          <div className="wb-connection"><div><b>OpenAI</b><small>Dashboard chat and work briefs</small></div>
            <Pill tone={setup.data.assistantConfigured ? 'good' : undefined}>{setup.data.assistantConfigured === undefined ? 'Waiting for server update' : setup.data.assistantConfigured ? 'Key configured' : 'Server setup required'}</Pill></div>
          {setup.data.assistantConfigured === false && <p className="cn-muted">Save your project key as <code>OPENAI_API_KEY</code> in Render’s environment settings. <a className="wb-link" href="https://platform.openai.com/api-keys" target="_blank" rel="noopener noreferrer">OpenAI API keys ↗</a></p>}
          {(!setup.data.assistantConfigured || workSources.some(s => !setup.data.connections[s]?.configured) || workTrackers.some(s => !setup.data.trackerSetup?.[s])) &&
            <a className="wb-link" href="https://github.com/MichaelTMGolden/lifestyle-tracker/blob/main/docs/work-brief.md" target="_blank" rel="noopener noreferrer">Work brief setup guide ↗</a>}
        </>}
      {error && error.source !== 'personal-gmail' && <p className="cn-error" role="alert">{error.message}</p>}
      <nav className="work-brief-info-links" aria-label="Work brief information">
        <a href="/work-brief/overview.html">About Work Brief</a>
        <a href="/work-brief/privacy.html">Privacy policy</a>
        <a href="/work-brief/terms.html">Terms</a>
      </nav>
    </Card>
  </section>}
  </>
}
