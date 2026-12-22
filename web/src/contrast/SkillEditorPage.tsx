import { useState } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { api, type Habit } from '../api'
import { useSkillGoals } from '../pages/habits/useSkillGoals'
import { useGoalEditor, type EditorState } from '../pages/goals/useGoalEditor'
import { horizonNames, placementNames, tierNames, tierRewards } from '../pages/goals/goals'
import { MAX_NOTE, MAX_TITLE, type GoalHorizon, type GoalTier, type OpenPlacement, type SkillGoal } from '../skillGoals'
import { EditorHeading } from './GoalParts'
import { useGoalEditorTint } from './goalHelpers'

export function SkillEditorPage({ current, milestone }: { current?: SkillGoal; milestone?: boolean }) {
  const [params] = useSearchParams()
  const habits = useQuery({ queryKey: ['habits'], queryFn: api.habits })
  const skills = useSkillGoals()
  if (habits.isPending || !skills.loaded) return <p role="status">Loading editor…</p>
  if (habits.isError || skills.error) return <p role="alert">Couldn’t load the editor.
    <button className="link" onClick={() => { void habits.refetch(); void skills.refetch() }}>Retry</button></p>
  const initial = habits.data.find(h => h.id === Number(params.get('habit')))
  return <Editor key={String(current?.id) + ':' + String(!!milestone)}
    initial={milestone ? { parent: current } : { goal: current, habitId: initial?.id }} goals={skills.all} habits={habits.data} />
}

function Editor({ initial, goals, habits }: { initial: EditorState; goals: SkillGoal[]; habits: Habit[] }) {
  const [editor] = useState(initial)
  const tint = useGoalEditorTint()
  const navigate = useNavigate()
  const { goal, parent, action, challenges, title, setTitle, note, setNote, habitId, setHabit, placement, setPlacement,
    horizon, setHorizon, tier, setTier, parentId, setParent, parentSearch, setParentSearch, challengeId, setChallenge,
    tracked, setTracked, target, setTarget, unit, setUnit, needsSearch, matchingParents, selectedParent, hasChildren,
    noteOnFocus, validCount, submit } = useGoalEditor({ editor, goals, onSave: saved => navigate('/goals/' + saved.id, { replace:true }) })
  const locked = !!hasChildren || !!parent
  function cancel() {
    if (window.history.state?.idx) navigate(-1)
    else navigate(goal || parent ? '/goals/' + (goal ?? parent)?.id : '/goals', { replace: true })
  }
  return <div data-page="skill-editor">
    <EditorHeading mode="skill" creating={!goal} milestone={!!parent} />
    <form className="stack sep" onSubmit={submit}>
      <div className="editor">
        <div className="stack">
          <label>Goal name<input required maxLength={MAX_TITLE} pattern=".*\S.*" placeholder="e.g. Learn a new set" value={title} onChange={e => setTitle(e.target.value)} /></label>
          <label>Linked habit<select required value={habitId || ''} disabled={locked}
            onChange={e => { setHabit(Number(e.target.value)); setParent(null); setParentSearch('') }}>
            <option value="" disabled>Choose a habit</option>
            {!!habitId && !habits.some(h => h.id === habitId) && <option value={habitId}>Archived habit</option>}
            {habits.map(h => <option key={h.id} value={h.id}>{h.name}</option>)}
          </select></label>
          {!habits.length && <Link to="/habits">Add a habit</Link>}
          {locked && <div className="meta">Milestones share their parent’s habit.</div>}
          <div className="pair">
            <label>Timeframe<select value={horizon} onChange={e => setHorizon(e.target.value as GoalHorizon)}>
              {Object.entries(horizonNames).map(([v,n]) => <option key={v} value={v}>{n}</option>)}
            </select></label>
            <label>Difficulty and XP<select value={tier} disabled={!!goal?.doneOn} onChange={e => setTier(e.target.value as GoalTier)}>
              {(Object.keys(tierNames) as GoalTier[]).map(t => <option key={t} value={t}>
                {tierNames[t]} · {(goal?.doneOn && t === goal.tier ? goal.rewardXp : tierRewards[t]).toLocaleString()} XP
              </option>)}
            </select></label>
          </div>
          {goal?.doneOn ? <div className="meta">Completed</div> : <label>Placement
            <select value={placement} onChange={e => setPlacement(e.target.value as OpenPlacement)}>
              {(['backlog','next','focus'] as const).map(s => <option key={s} value={s}>{placementNames[s]}{s === 'focus' && ' · Pin to Home'}</option>)}
            </select></label>}
          <div className="warn" aria-live="polite">{noteOnFocus}</div>
          <label>Completion check (optional)<textarea rows={2} maxLength={MAX_NOTE} value={note} onChange={e => setNote(e.target.value)} /></label>
        </div>
        <div className="stack">
          <div className="entry stack" data-zone={tint}>
            <label className="line"><input type="checkbox" checked={tracked} disabled={!!goal?.doneOn || !!goal?.countValue} onChange={e => setTracked(e.target.checked)} />Track a count</label>
            {tracked && <div className="pair">
              <label>Target count<input type="number" step={1} min={Math.max(1,goal?.countValue ?? 0)} required max={2147483647}
                value={target} disabled={!!goal?.doneOn} onChange={e => setTarget(e.target.value)} /></label>
              <label>Unit<input required pattern=".*\S.*" value={unit} maxLength={40} placeholder="lessons" disabled={!!goal?.doneOn} onChange={e => setUnit(e.target.value)} /></label>
            </div>}
            {needsSearch && <label>Find a parent goal<input type="search" value={parentSearch} onChange={e => setParentSearch(e.target.value)} /></label>}
            <label>Parent goal<select value={parentId ?? ''} disabled={!!parent} onChange={e => setParent(Number(e.target.value) || null)}>
              <option value="">None</option>
              {selectedParent && !matchingParents.some(g => g.id === parentId) && <option value={parentId!}>{selectedParent.title}</option>}
              {matchingParents.map(g => <option key={g.id} value={g.id}>{g.title}</option>)}
            </select></label>
            <label>Linked challenge<select value={challengeId ?? ''} onChange={e => setChallenge(Number(e.target.value) || null)} disabled={!challenges.data}>
              <option value="">None</option>
              {challengeId && !challenges.data?.some(c => c.id === challengeId) && <option value={challengeId}>Current challenge</option>}
              {challenges.data?.filter(c => !c.archived || c.id === challengeId).map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
            </select></label>
            {challenges.isError && <p className="warn">Couldn’t load challenges. <button type="button" className="link" onClick={() => void challenges.refetch()}>Retry</button></p>}
          </div>
          <div className="meta">Add checklist steps and milestones from the goal page.</div>
          <div className="warn" role="alert">{action.error?.message || (!validCount && tracked && target && unit ? 'Enter a whole number at least as large as the recorded count.' : '')}</div>
        </div>
      </div>
      <div className="editorFooter">
        <button className="primary" type="submit" disabled={action.isPending}>
          {action.isPending ? 'Saving…' : goal ? 'Save changes' : parent ? 'Add milestone' : 'Create goal'}</button>
        <button type="button" className="outline" disabled={action.isPending} onClick={cancel}>Cancel</button>
      </div>
    </form>
  </div>
}
