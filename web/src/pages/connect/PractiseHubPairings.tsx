// Practise Hub v2 pairings: one named credential per paired app, with separately chosen scopes.
// The secret is shown once; the server keeps only a verifier. Nothing is granted by default.
import { useEffect, useState } from 'react'
import { api, PRACTICE_SCOPES, type GrantChoices, type PairingCreated, type PracticePairing, type PracticeScope } from '../../api'
import { Button } from '../../ui'
import { useToast } from '../../ui/hooks'

const scopeLabels: Record<PracticeScope, string> = {
  session_time: 'Session time',
  coaching_summaries: 'Coaching summaries',
  commitments: 'Commitments',
  writing_progress: 'Writing progress',
  prompts: 'Prompts',
  responses: 'Written responses',
  note_references: 'Note references',
  candidates: 'Studio candidates',
  songs: 'Chosen songs',
  profile_summaries: 'Profile summaries',
}
const choiceLabels: Record<keyof GrantChoices, string> = {
  backgroundAi: 'Background AI',
  selectedText: 'Selected text',
  deviceCaching: 'Cache on the device',
  externalCritique: 'External critique',
}
const noChoices: GrantChoices = { backgroundAi: false, selectedText: false, deviceCaching: false, externalCritique: false }
const message = (e: unknown) => e instanceof Error ? e.message : String(e)
const when = (iso: string | null) => iso ? new Date(iso).toLocaleString() : 'never'

function GrantPicker({ scopes, choices, disabled, onScopes, onChoices }: {
  scopes: PracticeScope[]; choices: GrantChoices; disabled?: boolean
  onScopes: (s: PracticeScope[]) => void; onChoices: (c: GrantChoices) => void
}) {
  const toggle = (s: PracticeScope) => onScopes(scopes.includes(s) ? scopes.filter(x => x !== s) : [...scopes, s])
  return <>
    <fieldset className="cn-fieldset" disabled={disabled}>
      <legend>What it can read and change</legend>
      {PRACTICE_SCOPES.map(s => <label key={s} className="cn-check">
        <input type="checkbox" checked={scopes.includes(s)} onChange={() => toggle(s)} /> {scopeLabels[s]}
      </label>)}
    </fieldset>
    <fieldset className="cn-fieldset" disabled={disabled}>
      <legend>Separate choices</legend>
      {(Object.keys(choiceLabels) as (keyof GrantChoices)[]).map(k => <label key={k} className="cn-check">
        <input type="checkbox" checked={choices[k]} onChange={() => onChoices({ ...choices, [k]: !choices[k] })} /> {choiceLabels[k]}
      </label>)}
    </fieldset>
  </>
}

function PairingRow({ pairing, busy, onChanged }: { pairing: PracticePairing; busy: boolean; onChanged: () => void }) {
  const toast = useToast()
  const [editing, setEditing] = useState(false)
  const [scopes, setScopes] = useState<PracticeScope[]>(pairing.scopes)
  const [choices, setChoices] = useState<GrantChoices>(pairing.choices)
  async function save() {
    try {
      await api.updatePracticeGrants(pairing.pairingId, { grantVersion: pairing.grantVersion, scopes, choices, songIds: pairing.songIds })
      toast.show({ message: 'Grants saved. The app refreshes its access on its next request.' })
      setEditing(false); onChanged()
    } catch (e) { toast.show({ message: message(e), tone: 'error' }) }
  }
  async function revoke() {
    if (!confirm(`Revoke “${pairing.name}”? It stops working on its next request.`)) return
    try { await api.revokePracticePairing(pairing.pairingId); onChanged() } catch (e) { toast.show({ message: message(e), tone: 'error' }) }
  }
  return <li className="cn-pairing">
    <p className="cn-p"><b>{pairing.name}</b>{pairing.deviceId ? ` · ${pairing.deviceId}` : ''} · last used {when(pairing.lastUsedAt)}</p>
    <p className="cn-muted cn-sub">{pairing.scopes.length ? pairing.scopes.map(s => scopeLabels[s] ?? s).join(', ') : 'No scopes granted'}</p>
    {editing && <GrantPicker scopes={scopes} choices={choices} disabled={busy} onScopes={setScopes} onChoices={setChoices} />}
    <div className="cn-row">
      {editing
        ? <><Button size="sm" disabled={busy} onClick={() => void save()}>Save grants</Button>
          <Button size="sm" variant="quiet" onClick={() => { setEditing(false); setScopes(pairing.scopes); setChoices(pairing.choices) }}>Cancel</Button></>
        : <Button size="sm" variant="quiet" disabled={busy} onClick={() => setEditing(true)}>Change grants</Button>}
      <Button size="sm" variant="quiet" disabled={busy} onClick={() => void revoke()}>Revoke</Button>
    </div>
  </li>
}

export function PractiseHubPairings() {
  const toast = useToast()
  const [pairings, setPairings] = useState<PracticePairing[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [adding, setAdding] = useState(false)
  const [name, setName] = useState('')
  const [scopes, setScopes] = useState<PracticeScope[]>([])
  const [choices, setChoices] = useState<GrantChoices>(noChoices)
  const [created, setCreated] = useState<PairingCreated | null>(null)
  const [busy, setBusy] = useState(false)
  const load = () => { api.practicePairings().then(p => { setPairings(p); setError(null) }, e => setError(message(e))) }
  useEffect(load, [])

  async function create() {
    setBusy(true)
    try {
      const result = await api.createPracticePairing({ name: name.trim(), scopes, choices })
      setCreated(result); setAdding(false); setName(''); setScopes([]); setChoices(noChoices); load()
    } catch (e) { toast.show({ message: message(e), tone: 'error' }) } finally { setBusy(false) }
  }
  const copy = (text: string) => { void navigator.clipboard?.writeText(text).then(() => toast.show({ message: 'Pairing secret copied' }), () => toast.show({ message: `Couldn't copy; select it instead.`, tone: 'error' })) }

  return <section className="cn-pairings" aria-labelledby="cn-pairings-title">
    <h3 id="cn-pairings-title" className="cn-h3">Paired apps</h3>
    <p className="cn-muted cn-sub">Pair Practise Hub to share challenges, commitments and chosen songs. Each pairing sees only the scopes you tick. Revoking takes effect on its next request.</p>
    {error && <p className="cn-muted cn-sub" role="alert">{error}</p>}
    {created && <div className="cn-key" role="status">
      <p><b>Pairing secret for “{created.pairing.name}”</b>, shown only now. Paste it into Practise Hub with this address:</p>
      <code className="cn-code">{window.location.origin}</code>
      <code className="cn-code">{created.secret}</code>
      <div className="cn-row">
        <Button size="sm" onClick={() => copy(created.secret)}>Copy secret</Button>
        <Button size="sm" variant="quiet" onClick={() => setCreated(null)}>Done</Button>
      </div>
    </div>}
    {pairings && pairings.length > 0 && <ul className="cn-list">
      {pairings.map(p => <PairingRow key={`${p.pairingId}:${p.grantVersion}`} pairing={p} busy={busy} onChanged={load} />)}
    </ul>}
    {pairings && pairings.length === 0 && !adding && <p className="cn-muted cn-sub">No paired apps.</p>}
    {adding
      ? <form className="cn-form" onSubmit={e => { e.preventDefault(); if (name.trim()) void create() }}>
        <label className="cn-map"><span>Name</span>
          <input className="cn-input" value={name} maxLength={80} required onChange={e => setName(e.target.value)} placeholder="e.g. Studio PC" />
        </label>
        <GrantPicker scopes={scopes} choices={choices} disabled={busy} onScopes={setScopes} onChoices={setChoices} />
        <div className="cn-row">
          <Button size="sm" type="submit" disabled={busy || !name.trim()}>Create pairing</Button>
          <Button size="sm" variant="quiet" onClick={() => setAdding(false)}>Cancel</Button>
        </div>
      </form>
      : <Button size="sm" variant="quiet" disabled={!pairings} onClick={() => setAdding(true)}>Pair an app</Button>}
  </section>
}
