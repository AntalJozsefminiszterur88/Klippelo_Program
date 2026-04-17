import { useEffect, useEffectEvent } from 'react'

export function useSourceRootEvents(onChange: () => void) {
  const handleChange = useEffectEvent(onChange)

  useEffect(() => {
    const eventSource = new EventSource('/api/events/source-root')

    eventSource.addEventListener('source-root', () => {
      handleChange()
    })

    return () => {
      eventSource.close()
    }
  }, [handleChange])
}
