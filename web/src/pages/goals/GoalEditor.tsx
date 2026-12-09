import { useState, type FormEvent } from 'react'
import { useQuery } from '@tanstack/react-query'
import { api, type Habit } from '../../api'
import { MAX_NOTE, MAX_TITLE, skillGoalsApi, type GoalHorizon, type GoalPlacement, type GoalTier, type OpenPlacement, type SkillGoal } from '../../skillGoals'
import { Button, Sheet } from '../../ui'
import { focusNotice, horizonNames, placementNames, tierNames, tierRewards } from './goals'
import { useGoalAction } from './useGoalAction'

export type EditorState = { goal?: SkillGoal; habitId?: number; parent?: SkillGoal }

function possibleParents(goals: SkillGoal[], habitId: number, currentId?: number) {
  const candidates = goals.filter(g => g.habitId === habitId)
  if (currentId == null) return candidates
  const children = new Map<number, number[]>()
  for (const g of candidates) {
    if (g.parentGoalId == null) continue
    const list = children.get(g.parentGoalId) ?? []
    list.push(g.id)
    children.set(g.parentGoalId, list)
  }
  const excluded = new Set<number>(), pending = [currentId]
  while (pending.length) {
    const id = pending.pop()!
    if (excluded.has(id)) continue
    excluded.add(id)
    for (const child of children.get(id) ?? []) pending.push(child)
  }
  return candidates.filter(g => !excluded.has(g.id))
}

export default function GoalEditor({ editor, goals, habits, onClose, onSave }: {
  editor: EditorState; goals: SkillGoal[]; habits: Habit[]; onClose: () => void; onSave: (g: SkillGoal) => void
}) {
  const {goal, parent} = editor
  const action = useGoalAction()
  const challenges = useQuery({queryKey:['challenges'], queryFn:api.challenges})
  const [title,setTitle] = useState(goal?.title ?? '')
  const [note,setNote] = useState(goal?.note ?? '')
  const [habitId,setHabit] = useState(goal?.habitId ?? parent?.habitId ?? editor.habitId ?? 0)
  const [placement,setPlacement] = useState<GoalPlacement>(goal?.placement ?? 'backlog')
  const [horizon,setHorizon] = useState<GoalHorizon>(goal?.horizon ?? (parent?.horizon === 'long' ? 'medium' : 'short'))
  const [tier,setTier] = useState<GoalTier>(goal?.tier ?? 'trial')
  const [parentId,setParent] = useState<number|null>(parent?.id ?? goal?.parentGoalId ?? null)
  const [parentSearch,setParentSearch] = useState('')
  const [challengeId,setChallenge] = useState<number|null>(goal?.challengeId ?? null)
  const [tracked,setTracked] = useState(goal?.countTarget != null)
  const [target,setTarget] = useState(goal?.countTarget?.toString() ?? '')
  const [unit,setUnit] = useState(goal?.countUnit ?? '')
  const options = possibleParents(goals, habitId, goal?.id)
  const needsSearch = options.length > 50
  const matchingParents = needsSearch ? options.filter(g => g.title.toLocaleLowerCase().includes(parentSearch.trim().toLocaleLowerCase())).slice(0,50) : options
  const selectedParent = goals.find(g => g.id === parentId)
  const hasChildren = goal && goals.some(g => g.parentGoalId === goal.id)
  const noteOnFocus = placement === 'focus' ? focusNotice(goals, habitId, goal?.id) : ''
  const validCount = !tracked || (unit.trim().length > 0 && Number.isSafeInteger(Number(target)) && Number(target) >= Math.max(1, goal?.countValue ?? 0))
  function submit(e: FormEvent) {
    e.preventDefault()
    if (action.isPending || !habitId || !title.trim() || !validCount) return
    const body = {title:title.trim(), note:note.trim() || null, habitId, placement, horizon, tier, parentGoalId:parentId, challengeId,
      countTarget:tracked ? Number(target) : null, countUnit:tracked ? unit.trim() : null}
    if (!goal) {
      action.mutate(() => skillGoalsApi.create({...body, steps:[]}), {onSuccess:onSave})
      return
    }
    // Saving a note must never reclaim a focus another tab moved while this sheet was open.
    const latest = goals.find(g => g.id === goal.id) ?? goal
    const text = {title:body.title === goal.title ? latest.title : body.title, note:body.note === goal.note ? latest.note : body.note}
    const fields = ['horizon','tier','parentGoalId','challengeId','countTarget','countUnit','habitId'] as const
    const switched = body.placement !== goal.placement
    if (!switched && fields.every(key => body[key] === goal[key])) {
      action.mutate(() => skillGoalsApi.edit(goal.id, text), {onSuccess:onSave})
      return
    }
    const current = <K extends typeof fields[number],>(key: K) => body[key] === goal[key] ? latest[key] : body[key]
    action.mutate(() => skillGoalsApi.edit(goal.id, {
      ...text, habitId:current('habitId'), horizon:current('horizon'), tier:current('tier'),
      parentGoalId:current('parentGoalId'), challengeId:current('challengeId'), countTarget:current('countTarget'),
      countUnit:current('countUnit'), placement:switched ? body.placement : undefined,
    }), {onSuccess:onSave})
  }

  return <Sheet open onClose={onClose} title={goal ? 'Edit goal' : parent ? 'Add milestone' : 'New goal'} labelledBy="goal-editor-title">
    <form className="goal-editor" onSubmit={submit}>
      <label className="hb-field"><span>Goal name</span><input className="hb-input" autoFocus required maxLength={MAX_TITLE} value={title} onChange={e => setTitle(e.target.value)}/></label>
      <label className="hb-field"><span>Linked habit</span><select className="hb-input" required value={habitId || ''} disabled={!!hasChildren || !!parent}
        onChange={e => {setHabit(Number(e.target.value));setParent(null);setParentSearch('')}}>
        <option value="" disabled>Choose a habit</option>{habits.map(h => <option key={h.id} value={h.id}>{h.name}</option>)}
      </select>{hasChildren && <small className="hb-hint">This goal and its milestones share a habit.</small>}</label>
      <div className="goal-editor-pair">
        <label className="hb-field"><span>Timeframe</span><select className="hb-input" value={horizon} onChange={e => setHorizon(e.target.value as GoalHorizon)}>
          {(Object.keys(horizonNames) as GoalHorizon[]).map(h => <option key={h} value={h}>{horizonNames[h]}</option>)}</select></label>
        <label className="hb-field"><span>Difficulty and XP</span><select className="hb-input" value={tier} disabled={!!goal?.doneOn} onChange={e => setTier(e.target.value as GoalTier)}>
          {(Object.keys(tierNames) as GoalTier[]).map(t => <option key={t} value={t}>{tierNames[t]} · {(goal?.doneOn && t === goal.tier ? goal.rewardXp : tierRewards[t]).toLocaleString()} XP</option>)}</select></label>
      </div>
      {goal?.doneOn == null && <label className="hb-field"><span>Placement</span><select className="hb-input" value={placement} onChange={e => setPlacement(e.target.value as OpenPlacement)}>
        {(['backlog','next','focus'] as const).map(s => <option key={s} value={s}>{placementNames[s]}</option>)}</select>
        {noteOnFocus && <small className="hb-hint" aria-live="polite">{noteOnFocus}</small>}</label>}
      <label className="hb-field"><span>Completion check <small>(optional)</small></span><textarea rows={2} className="hb-input sg-textarea" value={note} maxLength={MAX_NOTE} onChange={e => setNote(e.target.value)}/></label>
      <label className="goal-count-option"><input type="checkbox" checked={tracked} disabled={!!goal?.doneOn || !!goal?.countValue} onChange={e => setTracked(e.target.checked)}/>Track a count</label>
      {tracked && <div className="goal-editor-pair">
        <label className="hb-field"><span>Target count</span><input className="hb-input" type="number" step={1} min={Math.max(1,goal?.countValue ?? 0)} required max={2147483647}
          value={target} disabled={!!goal?.doneOn} onChange={e => setTarget(e.target.value)}/></label>
        <label className="hb-field"><span>Unit</span><input className="hb-input" required value={unit} maxLength={40} placeholder="lessons" disabled={!!goal?.doneOn} onChange={e => setUnit(e.target.value)}/></label>
      </div>}
      <details className="goal-editor-links" open={parent || goal?.parentGoalId || goal?.challengeId ? true : undefined}><summary>Linked goal or challenge</summary>
        {needsSearch && <label className="hb-field"><span>Find a parent goal</span><input type="search" className="hb-input" value={parentSearch} onChange={e => setParentSearch(e.target.value)}/></label>}
        <label className="hb-field"><span>Parent goal</span><select className="hb-input" value={parentId ?? ''} disabled={!habitId || !!parent} onChange={e => setParent(Number(e.target.value) || null)}>
          <option value="">None</option>{selectedParent && !matchingParents.some(g => g.id === parentId) && <option value={parentId!}>{selectedParent.title}</option>}
          {matchingParents.map(g => <option key={g.id} value={g.id}>{g.title}</option>)}</select></label>
        <label className="hb-field"><span>Linked challenge</span><select className="hb-input" value={challengeId ?? ''} onChange={e => setChallenge(Number(e.target.value) || null)} disabled={!challenges.data}>
          <option value="">None</option>{challengeId && !challenges.data?.some(c => c.id === challengeId) && <option value={challengeId}>Current challenge</option>}
          {challenges.data?.filter(c => !c.archived || c.id === challengeId).map(c => <option key={c.id} value={c.id}>{c.name}</option>)}</select></label>
        {challenges.isError && <p className="hb-hint">Couldn't load challenges. <Button size="sm" variant="quiet" onClick={() => void challenges.refetch()}>Retry</Button></p>}
      </details>
      {action.error && <p role="alert" className="hb-error">{action.error.message}</p>}
      <div className="hb-sheet__row hb-sheet__row--wrap"><Button variant="primary" type="submit" disabled={action.isPending || !title.trim() || !habitId || !validCount}>
        {action.isPending ? 'Saving…' : goal ? 'Save changes' : 'Create goal'}</Button><Button variant="quiet" onClick={onClose}>Cancel</Button></div>
    </form>
  </Sheet>
}
