import type { Habit } from '../../api'
import { habitColor } from '../../habitColor'

export default function GoalHabitLabel({ habit }: { habit?: Habit }) {
  if (!habit) return <>Archived habit</>
  return <span className="goal-habit-label">
    <span className="goal-habit-dot" style={{ backgroundColor: habitColor(habit) }} aria-hidden="true"/>{habit.name}
  </span>
}
