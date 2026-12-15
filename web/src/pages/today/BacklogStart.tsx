import { useEffect, useRef, useState } from 'react'
import { fmtElapsed } from '../../lib'
import { Button, Ring, Sheet } from '../../ui'
import type { DayItem } from './useDayPlan'
import './BacklogStart.css'

type Props = { item: DayItem; onClose: () => void; onDone: () => void }

export function BacklogStart({ item, onClose, onDone }: Props) {
  // Keep the accepted duration through plan refreshes. The timer only lives in this sheet.
  const [total] = useState(item.minutes * 60)
  const [left, setLeft] = useState(total)
  const submitted = useRef(false)
  useEffect(() => {
    const end = Date.now() + total * 1000
    const tick = () => {
      const seconds = Math.max(0, Math.ceil((end - Date.now()) / 1000))
      setLeft(seconds)
      if (!seconds) window.clearInterval(timer)
    }
    const timer = window.setInterval(tick, 1000)
    document.addEventListener('visibilitychange', tick)
    return () => {
      window.clearInterval(timer)
      document.removeEventListener('visibilitychange', tick)
    }
  }, [total])

  const time = fmtElapsed(left * 1000)
  return <Sheet open title="A small start" labelledBy="dp-backlog" onClose={onClose}>
    <div className="dp-starter">
      <h3>{item.title}</h3>
      <p>{item.reason}</p>
      <div role="timer" aria-label="Time left">
        <Ring value={left} max={total} size={144} stroke={5} label={time}>{time}</Ring>
      </div>
      <p role="status">{left ? 'Closing stops the timer and keeps your to-do open.' : 'Time’s up. Your to-do is still open.'}</p>
      <Button block variant="primary" onClick={onClose}>Finish for now</Button>
      <Button block variant="quiet" icon="check" onClick={() => {
        if (submitted.current) return
        submitted.current = true
        onDone()
      }}>Mark whole to-do done</Button>
    </div>
  </Sheet>
}
