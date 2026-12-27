import { useCallback, useEffect, useRef } from 'react'

const periodicIntervalMs = 2 * 60 * 1000
const focusMinGapMs = 30 * 1000

/**
 * Automatikus szerver-szinkron: induláskor, minden művelet után (a visszaadott
 * függvénnyel kérve), a fülre visszatéréskor és kétpercenként. Egyszerre csak egy
 * szinkron fut; ami közben érkezik, az a futó után egyszer lefut.
 */
export function useAutoSync(enabled: boolean, isSyncing: boolean, startSync: () => void) {
  const syncingRef = useRef(false)
  const queuedRef = useRef(false)
  const lastStartRef = useRef(0)

  const requestSync = useCallback((minGapMs = 0) => {
    if (!enabled) return
    if (syncingRef.current) {
      // A futó szinkron még a művelet előtti állapotot láthatta: utána még egyszer.
      if (minGapMs === 0) queuedRef.current = true
      return
    }
    if (Date.now() - lastStartRef.current < minGapMs) return
    lastStartRef.current = Date.now()
    syncingRef.current = true
    startSync()
  }, [enabled, startSync])

  useEffect(() => {
    syncingRef.current = isSyncing
    if (!isSyncing && queuedRef.current) {
      queuedRef.current = false
      requestSync()
    }
  }, [isSyncing, requestSync])

  useEffect(() => {
    if (!enabled) return
    requestSync()

    const timer = window.setInterval(() => requestSync(periodicIntervalMs / 2), periodicIntervalMs)
    const handleVisible = () => {
      if (document.visibilityState === 'visible') requestSync(focusMinGapMs)
    }
    window.addEventListener('focus', handleVisible)
    document.addEventListener('visibilitychange', handleVisible)
    return () => {
      window.clearInterval(timer)
      window.removeEventListener('focus', handleVisible)
      document.removeEventListener('visibilitychange', handleVisible)
    }
  }, [enabled, requestSync])

  return requestSync
}
