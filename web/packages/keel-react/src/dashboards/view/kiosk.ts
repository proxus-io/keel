// Kiosk / TV mode helpers: screen wake lock (re-acquired when the tab becomes visible again), auto-hidden cursor, and the dark
// color scheme for the page's lifetime (restored on exit; the user's own scheme setting is never changed).

import { useEffect, useState } from 'react'

interface WakeLockSentinelLike {
  release(): Promise<void>
}

/** Keeps the screen awake while `active` (Wake Lock API; silently unavailable on older browsers / insecure origins). */
export const useWakeLock = (active: boolean): void => {
  useEffect(() => {
    if (!active || typeof navigator === 'undefined') return
    const api = (navigator as Navigator & { wakeLock?: { request(type: 'screen'): Promise<WakeLockSentinelLike> } }).wakeLock
    if (!api) return
    let sentinel: WakeLockSentinelLike | null = null
    let alive = true
    const acquire = () => {
      if (document.visibilityState !== 'visible') return
      api.request('screen').then((s) => {
        if (alive) sentinel = s
        else void s.release()
      }, () => {})
    }
    acquire()
    document.addEventListener('visibilitychange', acquire)
    return () => {
      alive = false
      document.removeEventListener('visibilitychange', acquire)
      void sentinel?.release().catch(() => {})
    }
  }, [active])
}

/** True after `ms` without pointer movement (the kiosk hides the cursor and the exit button). */
export const useIdle = (active: boolean, ms = 3000): boolean => {
  const [idle, setIdle] = useState(false)
  useEffect(() => {
    if (!active) return
    let timer = setTimeout(() => setIdle(true), ms)
    const wake = () => {
      setIdle(false)
      clearTimeout(timer)
      timer = setTimeout(() => setIdle(true), ms)
    }
    window.addEventListener('pointermove', wake)
    window.addEventListener('keydown', wake)
    return () => {
      clearTimeout(timer)
      window.removeEventListener('pointermove', wake)
      window.removeEventListener('keydown', wake)
    }
  }, [active, ms])
  return active && idle
}

/** Forces the document's color scheme while active ('auto' leaves it alone); restores the previous one afterwards. */
export const useForcedScheme = (scheme: 'auto' | 'dark' | 'light' | null): void => {
  useEffect(() => {
    if (!scheme || scheme === 'auto' || typeof document === 'undefined') return
    const el = document.documentElement
    const previous = el.getAttribute('data-mantine-color-scheme')
    el.setAttribute('data-mantine-color-scheme', scheme)
    el.setAttribute('data-keel-kiosk-scheme', scheme)
    return () => {
      el.removeAttribute('data-keel-kiosk-scheme')
      if (previous) el.setAttribute('data-mantine-color-scheme', previous)
    }
  }, [scheme])
}
