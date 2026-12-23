import { useSyncExternalStore } from 'react'
const small = window.matchMedia('(max-width: 760px)')
const watch = (f: () => void) => { small.addEventListener('change', f); return () => small.removeEventListener('change', f) }
export const usePhone = () => useSyncExternalStore(watch, () => small.matches)
