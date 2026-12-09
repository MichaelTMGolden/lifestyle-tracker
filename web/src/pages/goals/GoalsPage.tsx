import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { api } from '../../api'
import { Button } from '../../ui'
import { useSkillGoals } from '../habits/useSkillGoals'
import GoalBoard from './GoalBoard'
import GoalDetail from './GoalDetail'
import GoalEditor, { type EditorState } from './GoalEditor'
import { goalUrl } from './goals'
import '../habits/habits.css'
import '../habits/skillGoals.css'
import './goals.css'

export default function GoalsPage() {
  const {id} = useParams()
  const [params, setParams] = useSearchParams()
  const navigate = useNavigate()
  const [editor,setEditor] = useState<EditorState|null>(null)
  const habits = useQuery({queryKey:['habits'], queryFn:api.habits})
  const goals = useSkillGoals()
  const fromHabit = params.get('habit'), createViaUrl = params.get('new') === '1' && id == null
  function closeEditor() {
    setEditor(null)
    if (createViaUrl) {
      const next = new URLSearchParams(params)
      next.delete('new'); next.delete('habit')
      setParams(next, {replace:true})
    }
  }
  if (habits.error || goals.error) return <div className="hb-page"><header className="hb-head"><h1>Goals</h1></header>
    <p role="alert" className="hb-error">Couldn't load goals and habits.</p>
    <div><Button onClick={() => {void habits.refetch();void goals.refetch()}}>Retry</Button></div></div>
  if (!habits.data || !goals.loaded) return <div className="hb-page"><header className="hb-head"><h1>Goals</h1></header><p role="status" className="hb-hint">Loading goals…</p></div>
  const current = id == null ? null : goals.all.find(g => g.id === Number(id))
  const initialHabit = habits.data.find(h => h.id === Number(fromHabit))
  const openEditor = editor ?? (createViaUrl && habits.data.length ? {habitId:initialHabit?.id} : null)
  return <>
    {id == null ? <GoalBoard goals={goals.all} habits={habits.data} onNew={() => setEditor({})}/> :
      current ? <GoalDetail key={current.id} goal={current} goals={goals.all} habit={habits.data.find(h => h.id === current.habitId)} onEdit={setEditor}/> :
        <div className="hb-page hb-detail"><header className="hb-detail__head"><Link to="/goals" className="hb-back">Back to Goals</Link><h1>Goal unavailable</h1></header></div>}
    {openEditor && <GoalEditor editor={openEditor} goals={goals.all} habits={habits.data} onClose={closeEditor} onSave={g => {
      setEditor(null)
      navigate(goalUrl(g.id), {replace:createViaUrl || id === String(g.id)})
    }}/>}
  </>
}
