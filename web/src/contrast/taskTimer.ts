// A task stopwatch stays on this tab. It does not create a habit, a practice log, or a statistic.

const KEY = 'pd:task-timer'
export type TaskTimer = { sessionId: string; kind: 'todo' | 'daily'; taskId: number; title: string; startedAt: number }
const listeners = new Set<() => void>()

function read(): TaskTimer | null {
  try {
    const raw = sessionStorage.getItem(KEY)
    if (!raw) return null
    const value = JSON.parse(raw) as TaskTimer
    if (!value || typeof value.startedAt !== 'number' || !value.sessionId) return null
    return value
  } catch { return null }
}

// useSyncExternalStore requires the same object until a real change occurs.
let snapshot = read()
function write(value: TaskTimer | null) {
  snapshot = value
  try {
    if (value) sessionStorage.setItem(KEY, JSON.stringify(value))
    else sessionStorage.removeItem(KEY)
  } catch { /* storage unavailable */ }
  listeners.forEach(listener => listener())
}

export function taskTimerSnapshot() { return snapshot }

export function subscribeTaskTimer(listener: () => void) {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

export function startTaskTimer(timer: Omit<TaskTimer, 'sessionId' | 'startedAt'>) {
  if (snapshot?.kind === timer.kind && snapshot.taskId === timer.taskId) return
  write({ ...timer, sessionId: crypto.randomUUID(), startedAt: Date.now() })
}

export function stopTaskTimer() { write(null) }

export function taskElapsedMs(now = Date.now()) {
  const timer = snapshot
  return timer ? Math.max(0, now - timer.startedAt) : 0
}
