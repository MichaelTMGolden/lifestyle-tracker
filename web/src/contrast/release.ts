const KEY = 'pd:ui-release'
const listeners = new Set<() => void>()

function queryOverride(): 'contrast' | 'classic' | null {
  if (typeof window === 'undefined') return null
  const ui = new URLSearchParams(window.location.search).get('ui')
  return ui === 'contrast' || ui === 'classic' ? ui : null
}

/** Current interface. The approved layout stays off until it is chosen. A ?ui= value wins for this address only. */
export function contrastEnabled(): boolean {
  const override = queryOverride()
  if (override) return override === 'contrast'
  try { return localStorage.getItem(KEY) === 'contrast' } catch { return false }
}

export function setContrastEnabled(on: boolean) {
  try { localStorage.setItem(KEY, on ? 'contrast' : 'classic') } catch { /* private mode */ }
  document.documentElement.dataset.ui = on ? 'contrast' : 'classic'
  listeners.forEach(listener => listener())
}

export function subscribeContrast(listener: () => void) {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

export function applyContrastAttribute() {
  if (typeof document === 'undefined') return
  document.documentElement.dataset.ui = contrastEnabled() ? 'contrast' : 'classic'
}
