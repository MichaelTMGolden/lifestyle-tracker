import { useSyncExternalStore } from 'react'

export function goalDate(iso: string, monthOnly = false) {
  return new Date(iso + 'T12:00:00Z').toLocaleDateString('en-IE', {
    day: monthOnly ? undefined : 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC',
  })
}

const phone = '(max-width: 650px)'
function listen(notify: () => void) {
  const match = window.matchMedia(phone)
  match.addEventListener('change', notify)
  return () => match.removeEventListener('change', notify)
}

// Only the phone mock tints the editor's source and count panels.
export function useGoalEditorTint() {
  const compact = useSyncExternalStore(listen, () => window.matchMedia(phone).matches, () => false)
  return compact ? 'habits' : undefined
}
