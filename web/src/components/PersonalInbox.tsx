import { useState } from 'react'
import { Link } from 'react-router-dom'
import { Button } from '../ui'

type InboxRow = { title: string; subtitle: string; url: string }
export type PersonalInbox = { connect: boolean; rows: InboxRow[] }

function MailLink({ row }: { row: InboxRow }) {
  const contents = <span><b>{row.title}</b><small>{row.subtitle}</small></span>
  return row.url.startsWith('https://mail.google.com/mail/')
    ? <a href={row.url} target="_blank" rel="noopener noreferrer">{contents}<span aria-hidden="true">↗</span></a>
    : contents
}

export function InboxResults({ inbox, onClose }: { inbox: PersonalInbox; onClose: () => void }) {
  if (inbox.connect) return <Link className="ui-btn ui-btn--ghost ui-btn--sm assistant-inbox-connect"
    to="/settings/connect#personal-gmail" onClick={onClose}>Connect personal Gmail</Link>
  if (!inbox.rows.length) return null
  return <ul className="assistant-inbox" aria-label="Personal Gmail results">
    {inbox.rows.map((row, i) => <li key={i}><MailLink row={row} /></li>)}
  </ul>
}

export function ArchiveSelection({ rows, outcome, saving, pending, onArchive, onCancel }: {
  rows: InboxRow[]; outcome?: string; saving: boolean; pending: boolean
  onArchive: (selected: number[]) => void; onCancel: () => void
}) {
  const [picked, setPicked] = useState(() => rows.map(() => true))
  const [submitted, setSubmitted] = useState(false)
  const selected = picked.flatMap((checked, i) => checked ? [i] : [])
  // Keep the approved set intact on retries, even when the response was lost.
  const locked = submitted || saving || pending || !!outcome
  return <>
    <ul className="assistant-inbox" aria-label="Personal Gmail archive selection">
      {rows.map((row, i) => <li key={i}>
        <label>
          <input type="checkbox" checked={picked[i]} disabled={locked}
            aria-label={'Archive ' + row.title + ' · ' + row.subtitle}
            onChange={() => setPicked(old => old.map((value, j) => i === j ? !value : value))} />
        </label>
        <MailLink row={row} />
      </li>)}
    </ul>
    {outcome ? <p role="status">{outcome}</p> : <div className="assistant-preview__buttons">
      <Button size="sm" variant="primary" disabled={saving || pending || selected.length === 0}
        onClick={() => { setSubmitted(true); onArchive(selected) }}>
        {saving ? 'Archiving…' : (submitted ? 'Retry archive' : 'Archive selected') + ' (' + selected.length + ')'}
      </Button>
      <Button size="sm" variant="quiet" disabled={saving || pending} onClick={onCancel}>{submitted ? 'Dismiss' : 'Cancel'}</Button>
    </div>}
  </>
}
