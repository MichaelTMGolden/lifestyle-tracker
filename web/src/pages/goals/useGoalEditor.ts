import { useState, type FormEvent } from 'react'
import { useQuery } from '@tanstack/react-query'
import { api } from '../../api'
import { skillGoalsApi, type GoalHorizon, type GoalPlacement, type GoalTier, type SkillGoal } from '../../skillGoals'
import { focusNotice } from './goals'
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

export function useGoalEditor({ editor, goals, onSave }: {
  editor: EditorState; goals: SkillGoal[]; onSave: (g: SkillGoal) => void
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

  return { goal, parent, action, challenges, title, setTitle, note, setNote, habitId, setHabit, placement, setPlacement,
    horizon, setHorizon, tier, setTier, parentId, setParent, parentSearch, setParentSearch, challengeId, setChallenge,
    tracked, setTracked, target, setTarget, unit, setUnit, needsSearch, matchingParents, selectedParent, hasChildren,
    noteOnFocus, validCount, submit }
}
