import { useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { Ico, type IconName } from '../../contrast/icons'
import type { HeatCell } from '../../ui/hooks'
import { activitySeries } from './series'
import './progress.css'

export function PageTitle({ title, children }: { title: string; children?: ReactNode }) {
  return <div className="heading"><h1>{title}</h1>{children}</div>
}

export function Heading({ title, icon }: { title: string; icon?: IconName }) {
  return <div className="heading section"><h2>{icon && <Ico name={icon} size={19} />}{title}</h2></div>
}

export function Info({ name, value, hint }: { name: ReactNode; value: ReactNode; hint?: string }) {
  return <div className="space row rule" title={hint}><span className="dim">{name}</span><b>{value}</b></div>
}

/** Keep extra production readouts accessible through the compact summary. */
export function Expand({ summary, children, label, initial = false, id }: {
  summary: ReactNode; children: ReactNode; label: string; initial?: boolean; id?: string
}) {
  const [open, setOpen] = useState(initial)
  return <details className="pd-expand" id={id} open={open} onToggle={e => setOpen(e.currentTarget.open)}>
    <summary title={label}>{summary}</summary>
    <div className="pd-extra">{children}</div>
  </details>
}

export function Choices<K extends string>({ options, label, current, onChoose }: {
  options: readonly { value: K; label: string }[]
  label: string; current: K; onChoose: (choice: K) => void
}) {
  return <div className="pick" role="group" aria-label={label}>{options.map(option =>
    <button type="button" key={option.value} aria-pressed={option.value === current} onClick={() => onChoose(option.value)}>{option.label}</button>
  )}</div>
}

export function Destination({ to, title, detail, icon }: { to: string; title: string; detail: string; icon: IconName }) {
  return <Link className="dest" to={to}><Ico name={icon} size={19} /><span className="grow">{title}<small>{detail}</small></span><Ico name="right" /></Link>
}

export function Meter({ label, value, max }: { label: string; value: number; max: number }) {
  if (!(max > 0)) return null
  return <span className="rail" role="progressbar" aria-label={label} aria-valuemin={0} aria-valuemax={max} aria-valuenow={Math.min(max, value)}>
    <i style={{ width: Math.min(100, Math.max(0, 100 * value / max)) + '%' }} />
  </span>
}

export function ActivityGrid({ cells: history, label }: { cells: HeatCell[]; label: string }) {
  const cells = activitySeries(history)
  const [selected, setSelected] = useState<string>()
  const at = cells.findIndex(c => c.date === selected)
  const short = cells.length === 28
  return <>
    <div className={short ? 'heat short' : cells.length > 182 ? 'heat year' : 'heat'}
      role="group" aria-label={label} tabIndex={0}
      onFocus={e => { if (e.currentTarget.matches(':focus-visible')) setSelected(cells.at(-1)?.date) }}
      onBlur={() => setSelected(undefined)}
      onKeyDown={e => {
        if (e.key === 'Escape') { setSelected(undefined); return }
        const offset = { ArrowRight: short ? 1 : 7, ArrowLeft: short ? -1 : -7,
          ArrowDown: short ? 7 : 1, ArrowUp: short ? -7 : -1 }[e.key]
        if (offset == null) return
        e.preventDefault()
        setSelected(cells[Math.min(cells.length - 1, Math.max(0, (at < 0 ? cells.length - 1 : at) + offset))]?.date)
      }}>
      {cells.map(c => <i key={c.date} title={c.title} aria-hidden="true"
        style={{ ['--val' as string]: c.percent + '%' }} data-selected={selected === c.date || undefined}
        onClick={() => setSelected(selected === c.date ? undefined : c.date)} />)}
    </div>
    {at >= 0 && <small role="status">{cells[at].title}</small>}
  </>
}

export function MiniBars({ rows, label }: { rows: { label: string; value: number | null; hint: string }[]; label: string }) {
  const max = Math.max(...rows.map(r => r.value ?? 0), 1)
  const [selected, setSelected] = useState<number>()
  return <>
    <div className="bars" role="group" aria-label={label}>
      {rows.map((entry, i) => <span key={i}>
        <button type="button" className="pd-bar" title={entry.hint} aria-label={entry.hint}
          aria-pressed={selected === i} onClick={() => setSelected(i === selected ? undefined : i)}>
          {entry.value ?? '–'}<i style={{ height: Math.round(70 * (entry.value ?? 0) / max) }} />{entry.label}
        </button>
      </span>)}
    </div>
    {selected != null && <small role="status">{rows[selected]?.hint}</small>}
  </>
}
