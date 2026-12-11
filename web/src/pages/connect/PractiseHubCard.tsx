// Practise Hub: the voice/guitar practice app on the desktop pushes each finished
// session here (with its own score), and its minutes go to the Singing / Guitar habit.
import { useEffect, useState } from 'react'
import { api, type Habit, type PractiseHabits, type PractiseHubStatus } from '../../api'
import { Button, Card, Pill } from '../../ui'
import { useToast } from '../../ui/hooks'

const ago = (iso: string | null, never: string) => {
  if (!iso) return never
  const h = Math.floor((Date.now() - new Date(iso).getTime()) / 3.6e6)
  return h < 1 ? 'just now' : h < 24 ? `${h}h ago` : `${Math.floor(h / 24)}d ago`
}
const message = (e: unknown) => e instanceof Error ? e.message : String(e)

export function PractiseHubCard() {
  const toast = useToast()
  const [st, setSt] = useState<PractiseHubStatus | null>(null)
  const [habits, setHabits] = useState<Habit[]>([])
  const [fresh, setFresh] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const load = () => { api.practiseHubStatus().then(setSt, () => setSt(null)) }
  useEffect(() => { load(); api.habits().then(setHabits, () => {}) }, [])
  const copy = (text: string, what: string) => { void navigator.clipboard?.writeText(text).then(() => toast.show({ message: `${what} copied` }), () => toast.show({ message: `Couldn't copy; select it instead.`, tone: 'error' })) }

  async function newKey() {
    if (st?.hasKey && !confirm('Make a new key? The old one stops working, so paste the new one into Practise Hub too.')) return
    setBusy(true)
    try { setFresh((await api.practiseHubNewKey()).key); load() } catch (e) { toast.show({ message: message(e), tone: 'error' }) } finally { setBusy(false) }
  }
  async function revoke() {
    if (!confirm('Turn off syncing? Practise Hub will be refused until you make a new key. Sessions already received stay.')) return
    setBusy(true)
    try { await api.practiseHubRevokeKey(); setFresh(null); load() } catch (e) { toast.show({ message: message(e), tone: 'error' }) } finally { setBusy(false) }
  }
  async function change(kind: keyof PractiseHabits, value: string) {
    if (!st) return
    const next = { ...st.habits, [kind]: value ? Number(value) : null }
    try { const saved = await api.setPractiseHabits(next); setSt({ ...st, habits: saved }); toast.show({ message: 'Saved' }) }
    catch (e) { toast.show({ message: message(e), tone: 'error' }) }
  }
  const row = (kind: keyof PractiseHabits, label: string) => <label className="cn-map">
    <span>{label}</span>
    <select className="cn-input cn-input--sm" value={st?.habits[kind] ?? ''} disabled={!st} onChange={e => void change(kind, e.target.value)}>
      <option value="">Automatic (by name)</option>
      {habits.map(h => <option key={h.id} value={h.id}>{h.name}</option>)}
    </select>
  </label>

  return <Card title="Practise Hub" aside={<Pill tone={st?.hasKey ? 'good' : undefined}>{st?.hasKey ? 'Receiving' : 'Off'}</Pill>}>
    <p className="cn-muted cn-sub">Voice and guitar sessions from the Practise Hub app on your computer: each game, exercise and test with its score, and its minutes added to the habit below (sessions from the last 7 days; Automatic picks the habit named Singing/Voice or Guitar).</p>
    {st?.hasKey && <p className="cn-p">{st.sessions.toLocaleString()} {st.sessions === 1 ? 'session' : 'sessions'} · last received {ago(st.lastReceivedAt, 'not yet')}</p>}
    {fresh && <div className="cn-key" role="status">
      <p><b>Your sync key</b>, shown only now. In Practise Hub open <b>Settings → Sync to dashboard</b> and paste it with this address:</p>
      <code className="cn-code">{window.location.origin}</code> <Button size="sm" variant="quiet" onClick={() => copy(window.location.origin, 'Address')}>Copy address</Button>
      <code className="cn-code">{fresh}</code>
      <Button size="sm" onClick={() => copy(fresh, 'Key')}>Copy key</Button>
    </div>}
    <div className="cn-maps">
      {row('voice', 'Voice minutes')}
      {row('guitar', 'Guitar minutes')}
    </div>
    <div className="cn-row">
      <Button size="sm" variant={st?.hasKey ? 'quiet' : 'primary'} disabled={busy} onClick={() => void newKey()}>{st?.hasKey ? 'Make a new key' : 'Make a sync key'}</Button>
      {st?.hasKey && <Button size="sm" variant="quiet" disabled={busy} onClick={() => void revoke()}>Turn off syncing</Button>}
    </div>
  </Card>
}
