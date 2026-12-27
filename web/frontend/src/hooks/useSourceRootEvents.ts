import { useEffect, useEffectEvent } from 'react'
import type { CaptureStatusDto } from '../api/contracts'

/**
 * A szerver eseményfolyama. Két esemény jön rajta: "source-root" (változott a
 * klipmappa) és "capture" (a beépített rögzítő élő állapota). Szándékosan egy
 * kapcsolat: a böngésző gépenként csak néhány párhuzamos kapcsolatot enged.
 */
export function useSourceRootEvents(
  onChange: () => void,
  onCaptureStatus?: (status: CaptureStatusDto) => void,
) {
  const handleChange = useEffectEvent(onChange)
  const handleCaptureStatus = useEffectEvent((status: CaptureStatusDto) => {
    onCaptureStatus?.(status)
  })

  useEffect(() => {
    const eventSource = new EventSource('/api/events/source-root')

    eventSource.addEventListener('source-root', () => {
      handleChange()
    })

    eventSource.addEventListener('capture', (event) => {
      try {
        handleCaptureStatus(JSON.parse((event as MessageEvent<string>).data) as CaptureStatusDto)
      } catch {
        // Csonka esemény: a következő úgyis jön fél másodperc múlva.
      }
    })

    return () => {
      eventSource.close()
    }
  }, [])
}
