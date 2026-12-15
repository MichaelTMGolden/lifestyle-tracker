import { useEffect, useState, type FormEvent } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Button, Card, Pill } from '../../ui'
import { useToast } from '../../ui/hooks'
import { openQuestionsApi, openQuestionsKey, whatsAppStatusKey } from '../../openQuestions'

export function WhatsAppCard() {
  const qc = useQueryClient()
  const toast = useToast()
  const [busy, setBusy] = useState<'qr' | 'phone' | 'disconnect' | 'key' | null>(null)
  const [showPhoneForm, setShowPhoneForm] = useState(false)
  const [phone, setPhone] = useState('')
  const [newKey, setNewKey] = useState<string | null>(null)

  const status = useQuery({
    queryKey: whatsAppStatusKey,
    queryFn: ({ signal }) => openQuestionsApi.whatsAppStatus(signal),
    refetchInterval: query => (query.state.data?.pairingState === 'waiting_qr' ? 3000 : false),
    staleTime: 10_000,
  })

  const st = status.data
  const paired = !!st?.loggedIn

  useEffect(() => {
    if (paired) {
      void qc.invalidateQueries({ queryKey: openQuestionsKey })
    }
  }, [paired, qc])

  async function startQr() {
    setBusy('qr')
    try {
      const next = await openQuestionsApi.whatsAppStartQr()
      qc.setQueryData(whatsAppStatusKey, next)
      if (next.lastError && !next.qrDataUrl && !next.loggedIn) {
        toast.show({ message: next.lastError, tone: 'error' })
      }
    } catch (e) {
      toast.show({ message: e instanceof Error ? e.message : String(e), tone: 'error' })
    } finally {
      setBusy(null)
    }
  }

  async function submitPhone(e: FormEvent) {
    e.preventDefault()
    if (!phone.trim()) return
    setBusy('phone')
    try {
      const next = await openQuestionsApi.whatsAppPairPhone(phone.trim())
      qc.setQueryData(whatsAppStatusKey, next)
    } catch (e) {
      toast.show({ message: e instanceof Error ? e.message : String(e), tone: 'error' })
    } finally {
      setBusy(null)
    }
  }

  async function disconnect() {
    setBusy('disconnect')
    try {
      const next = await openQuestionsApi.whatsAppDisconnect()
      qc.setQueryData(whatsAppStatusKey, next)
      void qc.invalidateQueries({ queryKey: openQuestionsKey })
      toast.show({ message: 'WhatsApp unlinked and message buffer cleared.' })
    } catch (e) {
      toast.show({ message: e instanceof Error ? e.message : String(e), tone: 'error' })
    } finally {
      setBusy(null)
    }
  }

  async function generateKey() {
    setBusy('key')
    try {
      const res = await openQuestionsApi.whatsAppCreateIngestKey()
      setNewKey(res.key)
      void status.refetch()
      toast.show({ message: 'Generated remote WhatsApp ingest key.' })
    } catch (e) {
      toast.show({ message: e instanceof Error ? e.message : String(e), tone: 'error' })
    } finally {
      setBusy(null)
    }
  }

  const pillTone = paired ? 'good' : st?.pairingState === 'waiting_qr' ? 'warn' : undefined
  const pillLabel = paired
    ? 'Connected · Read-only'
    : st?.pairingState === 'waiting_qr'
      ? 'Scan QR…'
      : st?.reachable
        ? 'Ready to link'
        : (st?.bufferedCount ?? 0) > 0
          ? 'Remote push active'
          : 'Not linked'

  return (
    <section id="whatsapp" aria-labelledby="whatsapp-connect-title">
      <Card title={<span id="whatsapp-connect-title">WhatsApp</span>} aside={<Pill tone={pillTone}>{pillLabel}</Pill>}>
        <p className="cn-muted cn-sub">
          Read-only Linked Device sidecar (`whatsmeow`) for catching open personal questions and verifying when you reply.
          Never sends automated messages.
        </p>

        {paired ? (
          <>
            <p className="cn-p">
              Linked as <b>{st?.pushName ? `${st.pushName} (${st.account})` : st?.account ?? 'WhatsApp device'}</b>
              {' · '}
              {(st?.bufferedCount ?? 0).toLocaleString()} recent messages buffered
            </p>
            {st?.lastMessageAt && (
              <p className="cn-muted">
                Latest message seen {new Date(st.lastMessageAt).toLocaleString(undefined, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })}
              </p>
            )}
            <div className="cn-row">
              <Button size="sm" variant="quiet" disabled={!!busy} onClick={() => void disconnect()}>
                {busy === 'disconnect' ? 'Unlinking…' : 'Unlink device'}
              </Button>
            </div>
          </>
        ) : st?.reachable ? (
          <>
            <div className="cn-row">
              <Button size="sm" variant="primary" disabled={!!busy} onClick={() => void startQr()}>
                {busy === 'qr' ? 'Preparing QR…' : st.qrDataUrl ? 'Refresh QR code' : 'Pair via QR code'}
              </Button>
              <Button size="sm" variant="quiet" disabled={!!busy} onClick={() => setShowPhoneForm(v => !v)}>
                {showPhoneForm ? 'Hide phone code' : 'Link with phone number'}
              </Button>
            </div>

            {st.qrDataUrl && (
              <div style={{ marginTop: 14, display: 'grid', gap: 8, justifyItems: 'start' }}>
                <img
                  src={st.qrDataUrl}
                  alt="Scan this QR code in WhatsApp → Linked Devices → Link a Device"
                  width={220}
                  height={220}
                  style={{ borderRadius: 12, background: '#fff', padding: 8 }}
                />
                <span className="cn-muted">
                  On your phone: open <b>WhatsApp → Linked devices → Link a device</b> and scan this QR code.
                </span>
              </div>
            )}

            {st.pairCode && (
              <p className="cn-p" style={{ marginTop: 10 }}>
                Phone link code: <code style={{ fontSize: 18, fontWeight: 700, letterSpacing: 2 }}>{st.pairCode}</code>
              </p>
            )}

            {showPhoneForm && (
              <form className="cn-form" style={{ marginTop: 10 }} onSubmit={submitPhone}>
                <input
                  className="cn-input"
                  type="tel"
                  placeholder="+353 87 123 4567"
                  value={phone}
                  onChange={e => setPhone(e.target.value)}
                />
                <Button type="submit" size="sm" variant="primary" disabled={busy === 'phone' || !phone.trim()}>
                  {busy === 'phone' ? 'Requesting…' : 'Get 8-digit code'}
                </Button>
              </form>
            )}
          </>
        ) : (
          <p className="cn-muted">
            Start the local `whatsapp-sidecar` container (`docker compose up -d whatsapp-sidecar`) to pair via QR, or push from a remote bridge below.
          </p>
        )}

        {st?.lastError && <p className="cn-error" role="alert" style={{ marginTop: 8 }}>{st.lastError}</p>}

        <details style={{ marginTop: 10 }}>
          <summary className="cn-muted" style={{ cursor: 'pointer', fontSize: 13 }}>
            Remote bridge push key ({st?.hasIngestKey ? 'configured' : 'optional'})
          </summary>
          <div className="cn-row" style={{ marginTop: 8 }}>
            <Button size="sm" variant="quiet" disabled={!!busy} onClick={() => void generateKey()}>
              {busy === 'key' ? 'Generating…' : st?.hasIngestKey ? 'Rotate push key' : 'Generate push key'}
            </Button>
          </div>
          {newKey && (
            <p className="cn-p" style={{ marginTop: 8, wordBreak: 'break-all' }}>
              POST batches to <code>{st?.ingestPath ?? '/api/ingest/whatsapp'}</code> with header <code>X-Ingest-Key: {newKey}</code>
            </p>
          )}
        </details>
      </Card>
    </section>
  )
}
