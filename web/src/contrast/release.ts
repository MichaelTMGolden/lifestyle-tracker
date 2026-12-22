import { useSyncExternalStore } from 'react'

const KEY = 'pd:ui-release'
const PREVIEW = 'pd:layout-preview'
const listeners = new Set<() => void>()

function queryOverride(): 'contrast' | 'classic' | null {
  if (typeof window === 'undefined') return null
  const ui = new URLSearchParams(window.location.search).get('ui')
  return ui === 'contrast' || ui === 'classic' ? ui : null
}

/** A preview link follows navigation and reloads in this tab only. Settings
 * explicitly clears the preview and writes the device preference. */
let preview = queryOverride()
try {
  if (preview) sessionStorage.setItem(PREVIEW, preview)
  else {
    const stored = sessionStorage.getItem(PREVIEW)
    if (stored === 'contrast' || stored === 'classic') preview = stored
  }
} catch { /* use only the in-memory choice */ }

export function contrastEnabled(): boolean {
  if (preview) return preview === 'contrast'
  try { return localStorage.getItem(KEY) === 'contrast' } catch { return false }
}

export function setContrastEnabled(on: boolean) {
  preview = null
  try { sessionStorage.removeItem(PREVIEW) } catch { /* private mode */ }
  try { localStorage.setItem(KEY, on ? 'contrast' : 'classic') } catch { preview = on ? 'contrast' : 'classic' }
  document.documentElement.dataset.ui = on ? 'contrast' : 'classic'
  listeners.forEach(listener => listener())
}

export function subscribeContrast(listener: () => void) {
  listeners.add(listener)
  const onStorage = (event: StorageEvent) => {
    if (event.key === KEY) { applyContrastAttribute(); listener() }
  }
  window.addEventListener('storage', onStorage)
  return () => { listeners.delete(listener); window.removeEventListener('storage', onStorage) }
}

export function applyContrastAttribute() {
  if (typeof document === 'undefined') return
  document.documentElement.dataset.ui = contrastEnabled() ? 'contrast' : 'classic'
}

export function useContrast() {
  return useSyncExternalStore(subscribeContrast, contrastEnabled, () => false)
}
