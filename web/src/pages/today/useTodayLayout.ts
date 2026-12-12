import { useState, useSyncExternalStore } from 'react'
import { layoutKey, type TodayLayout } from './dayLayout'

const wide = window.matchMedia('(min-width: 840px)')
function subscribe(listener: () => void) {
  wide.addEventListener('change', listener)
  return () => wide.removeEventListener('change', listener)
}

function initialOrder(desktop: boolean): TodayLayout {
  try { return localStorage.getItem(layoutKey(desktop)) === 'plan' ? 'plan' : 'focus' }
  catch { return 'focus' }
}

export function useTodayLayout() {
  const desktop = useSyncExternalStore(subscribe, () => wide.matches)
  const [values, setValues] = useState(() => ({ phone: initialOrder(false), desktop: initialOrder(true) }))
  const device = desktop ? 'desktop' : 'phone'
  const setLayout = (layout: TodayLayout) => {
    setValues(current => ({ ...current, [device]: layout }))
    try { localStorage.setItem(layoutKey(desktop), layout) }
    catch { /* Continue with an in-memory preference when storage is disabled. */ }
  }
  return { layout: values[device], setLayout }
}
