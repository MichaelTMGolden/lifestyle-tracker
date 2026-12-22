import type { Todo, TodoInput } from '../../api'

export function plannedPriority(task: Todo | undefined, planned: string, today: string, pin: boolean) {
  if (planned === today) return pin
  return planned === task?.plannedFor && !!task.isPriority
}

/** Preserve the original timestamp and all hidden links when editing a calendar day. */
export function taskUpdate(previous: Todo | undefined, fields: FormData): TodoInput {
  const value = (name: string) => String(fields.get(name) ?? '').trim()
  const due = value('due')
  const oldNotes = previous?.notes ?? ''
  const markers = oldNotes.match(/\[weekly-review:[^\]]+\]/g) ?? []
  const notes = value('notes')
  return {
    title: value('name'),
    notes: oldNotes.replace(/\[weekly-review:[^\]]+\]\s*/g, '').trim() === notes
      ? previous?.notes ?? null : [...markers, notes].filter(Boolean).join('\n') || null,
    priority: Number(value('priority')),
    dueAt: !due ? null : previous?.dueAt?.slice(0, 10) === due ? previous.dueAt : due + 'T00:00:00Z',
    scope: value('scope') === 'work' ? 'work' : 'personal',
  }
}
