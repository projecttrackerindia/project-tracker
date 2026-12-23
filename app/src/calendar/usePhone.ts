import { useSyncExternalStore } from 'react'
const small = window.matchMedia('(max-width: 760px)')
const watch = (f: () => void) => { small.addEventListener('change', f); return () => small.removeEventListener('change', f) }
export const usePhone = () => useSyncExternalStore(watch, () => small.matches)
// A laptop window with little height: fewer lines a week, so more of the month fits.
const low = window.matchMedia('(max-height: 720px)')
const watchLow = (f: () => void) => { low.addEventListener('change', f); return () => low.removeEventListener('change', f) }
export const useShort = () => useSyncExternalStore(watchLow, () => low.matches)
