// Content-box size of an element (ResizeObserver), rounded to whole pixels; updates are coalesced per animation frame.

import { useEffect, useState } from 'react'

export const useElementSize = <T extends HTMLElement>(initial = { width: 0, height: 0 }) => {
  const [element, setElement] = useState<T | null>(null)
  const [size, setSize] = useState(initial)
  useEffect(() => {
    if (!element) return
    const measure = () => {
      // The border box minus padding and borders: widget bodies are padded and charts must fit inside the padding.
      const r = element.getBoundingClientRect()
      const cs = typeof getComputedStyle === 'function' ? getComputedStyle(element) : null
      const px = (v: string | undefined) => Number.parseFloat(v ?? '') || 0
      const dx = cs ? px(cs.paddingLeft) + px(cs.paddingRight) + px(cs.borderLeftWidth) + px(cs.borderRightWidth) : 0
      const dy = cs ? px(cs.paddingTop) + px(cs.paddingBottom) + px(cs.borderTopWidth) + px(cs.borderBottomWidth) : 0
      const next = { width: Math.max(0, Math.round(r.width - dx)), height: Math.max(0, Math.round(r.height - dy)) }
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
