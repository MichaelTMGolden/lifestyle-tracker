// Commitment review reminders: off until the owner consents and picks a channel and timing.
// No fallback channel; a failed send leaves the review waiting in the app.
import { useEffect, useState } from 'react'
import { api, type CommitmentReminderSettings } from '../../api'
import { Button } from '../../ui'
import { useToast } from '../../ui/hooks'

const toTime = (m: number | null) => m == null ? '' : `${String(Math.floor(m / 60)).padStart(2, '0')}:${String(m % 60).padStart(2, '0')}`
const fromTime = (t: string) => { if (!t) return null; const [h, m] = t.split(':').map(Number); return h * 60 + m }

export function PractiseHubReminders() {
  const toast = useToast()
  const [saved, setSaved] = useState<CommitmentReminderSettings | null>(null)
  const [draft, setDraft] = useState<CommitmentReminderSettings | null>(null)
  const [busy, setBusy] = useState(false)
  useEffect(() => { api.commitmentReminders().then(s => { setSaved(s); setDraft(s) }, () => {}) }, [])
  if (!draft) return null
  const on = saved?.consented && saved.channel === 'push' && saved.leadMinutes != null
  const quietPartial = (draft.quietStartMinutes == null) !== (draft.quietEndMinutes == null)

  async function save() {
    if (!draft) return
    setBusy(true)
    try { const s = await api.setCommitmentReminders(draft); setSaved(s); setDraft(s); toast.show({ message: 'Saved' }) }
    catch (e) { toast.show({ message: e instanceof Error ? e.message : String(e), tone: 'error' }) }
    finally { setBusy(false) }
  }

  return <details className="cn-muted cn-sub">
    <summary>Commitment review reminders · {on ? 'On' : 'Off'}</summary>
    <p>Reviews always wait in the app. A push reminder is sent only for commitments agreed with the push channel, once per review, with neutral text.</p>
    <label className="cn-check">
      <input type="checkbox" checked={draft.consented} disabled={busy} onChange={e => setDraft({ ...draft, consented: e.target.checked })} /> Allow review reminders
    </label>
    <label className="cn-map"><span>Channel</span>
      <select className="cn-input cn-input--sm" value={draft.channel ?? ''} disabled={busy} onChange={e => setDraft({ ...draft, channel: e.target.value === 'push' ? 'push' : null })}>
        <option value="">None</option>
        <option value="push">Push notification</option>
      </select>
    </label>
    <label className="cn-map"><span>Minutes before the review</span>
      <input className="cn-input cn-input--sm" type="number" min={0} max={1440} inputMode="numeric" value={draft.leadMinutes ?? ''} disabled={busy}
        onChange={e => setDraft({ ...draft, leadMinutes: e.target.value === '' ? null : Number(e.target.value) })} />
    </label>
    <label className="cn-map"><span>Quiet from</span>
      <input className="cn-input cn-input--sm" type="time" value={toTime(draft.quietStartMinutes)} disabled={busy} onChange={e => setDraft({ ...draft, quietStartMinutes: fromTime(e.target.value) })} />
    </label>
    <label className="cn-map"><span>Quiet until</span>
      <input className="cn-input cn-input--sm" type="time" value={toTime(draft.quietEndMinutes)} disabled={busy} onChange={e => setDraft({ ...draft, quietEndMinutes: fromTime(e.target.value) })} />
    </label>
    {quietPartial && <p role="alert">Set both quiet times, or neither.</p>}
    <Button size="sm" variant="quiet" disabled={busy || quietPartial} onClick={() => void save()}>Save reminders</Button>
  </details>
}
