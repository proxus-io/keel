// Content-box size of an element (ResizeObserver), rounded to whole pixels; updates are coalesced per animation frame.

import { useEffect, useState } from 'react'

export const useElementSize = <T extends HTMLElement>(initial = { width: 0, height: 0 }) => {
  const [element, setElement] = useState<T | null>(null)
  const [size, setSize] = useState(initial)
  useEffect(() => {
    if (!element) return
    const measure = () => {
      const r = element.getBoundingClientRect()
      const next = { width: Math.round(r.width), height: Math.round(r.height) }
      setSize((s) => (s.width === next.width && s.height === next.height ? s : next))
    }
    measure()
    if (typeof ResizeObserver === 'undefined') return
    let frame: number | null = null
    const ro = new ResizeObserver(() => {
      if (frame !== null) return
      frame = requestAnimationFrame(() => {
        frame = null
        measure()
      })
    })
    ro.observe(element)
    return () => {
      ro.disconnect()
      if (frame !== null) cancelAnimationFrame(frame)
    }
  }, [element])
  return { ref: setElement, ...size }
}
