import { useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { useMutation } from '@tanstack/react-query'
import type { SkillGoal } from '../skillGoals'
import { useToast } from '../ui/hooks'
import { Ico } from './icons'
import { formatPercent, skillPin, type PinMeter } from './present'

export function Rail({ value, max, label }: { value: number; max: number; label: string }) {
  if (!(max > 0)) return null
  return <div className="rail" role="progressbar" aria-label={label} aria-valuemin={0} aria-valuemax={max}
    aria-valuenow={Math.min(value, max)} aria-valuetext={value + ' of ' + max}>
    <i style={{ width: Math.min(100, (value / max) * 100) + '%' }} />
  </div>
}

export function GoalLine({ pin }: { pin: PinMeter }) {
  const navigate = useNavigate()
  return <button type="button" className="goalline" onClick={() => navigate(pin.href)} aria-label={'View ' + pin.label}>
    <span className="goaltop"><b>{pin.title}</b><span className="meta num">{pin.valueLabel + ' '}<Ico name="right" size={13} /></span></span>
    <Rail value={pin.value} max={pin.max} label={pin.title} />
    {pin.context && <span className="goalcontext"><span>{pin.context}</span>
      <span className="num">{pin.max > 0 && formatPercent(pin.value, pin.max) + '%'}</span></span>}
  </button>
}

export function SkillLine({ goal, habitName, shelf }: { goal: SkillGoal; habitName: string; shelf?: boolean }) {
  const meter = skillPin({ ...goal, placement: 'focus', doneOn: null }, habitName)!
  return <GoalLine pin={shelf || goal.doneOn || goal.placement !== 'focus' ? { ...meter, context: '' } : meter} />
}

export function GoalHeading({ title, subtitle, edit, setup }: { title: string; subtitle: string; edit: string; setup?: boolean }) {
  const navigate = useNavigate()
  return <div className="space topline">
    <div className="goalIntro"><div className="label">{subtitle}</div><h1>{title}</h1></div>
    <button className="outline" type="button" onClick={() => navigate(edit)}><Ico name="pen" size={15} />{setup ? 'Finish setup' : 'Edit goal'}</button>
  </div>
}

export function EditorHeading({ mode, creating, milestone, setup }: {
  mode: 'skill' | 'hour'; creating: boolean; milestone?: boolean; setup?: boolean
}) {
  const navigate = useNavigate()
  const hours = mode === 'hour'
  const desktop = creating ? hours ? 'New hour target' : 'New goal' : 'Edit goal'
  const mobile = (creating ? 'New ' : 'Edit ') + (hours ? 'hour target' : 'skill goal')
  return <>
    <div className="heading"><h1>{setup ? 'Finish setup' : milestone ? 'Add milestone' : <>
      <span className="goal-wide-title">{desktop}</span><span className="goal-phone-title">{mobile}</span></>}</h1></div>
    {creating && !milestone && <div className="goalTabs"><div className="pick" role="group" aria-label="Goal type">
      <button type="button" aria-pressed={!hours} onClick={() => hours && navigate('/goals?new=1', { replace: true })}>Skill goal</button>
      <button type="button" aria-pressed={hours} onClick={() => !hours && navigate('/goals/hours/new', { replace: true })}>Hour target</button>
    </div></div>}
  </>
}

export function DeleteGoal({ notice, remove }: { notice: string; remove: () => Promise<void> }) {
  const [confirm, setConfirm] = useState(false)
  const toast = useToast()
  const navigate = useNavigate()
  const action = useMutation({ mutationFn: remove, retry: false, onSuccess() {
    navigate('/goals', { replace: true })
    toast.show({ message: 'Goal deleted.' })
  } })
  return confirm ? <div className="entry sep" role="group" aria-label="Delete goal?">
    <div className="meta">{notice}</div>
    {action.error && <p className="warn" role="alert">{action.error.message}</p>}
    <div className="wrap">
      <button type="button" className="outline" disabled={action.isPending} onClick={() => action.mutate()}>Delete goal</button>
      <button type="button" className="quiet" disabled={action.isPending} onClick={() => setConfirm(false)}>Cancel</button>
    </div>
  </div> : <button type="button" className="quiet sep" onClick={() => setConfirm(true)}>Delete goal</button>
}
