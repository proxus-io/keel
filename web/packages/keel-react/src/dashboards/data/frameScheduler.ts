// One requestAnimationFrame for every dashboard redraw: live frames mark widgets dirty, all dirty callbacks run together in the
// next frame (once each), so 30 widgets at 2 Hz cost at most one batch of redraws per display frame. Hidden tabs pause (rAF).

const dirty = new Set<() => void>()
let handle: number | ReturnType<typeof setTimeout> | null = null

const request = (cb: () => void): number | ReturnType<typeof setTimeout> =>
  typeof requestAnimationFrame === 'function' ? requestAnimationFrame(cb) : setTimeout(cb, 16)

const flush = () => {
  handle = null
  const callbacks = [...dirty]
  dirty.clear()
  for (const cb of callbacks) {
    try {
      cb()
    } catch (error) {
      console.error(error)
    }
  }
}

/** Runs `callback` in the next animation frame (deduplicated: scheduling the same function twice runs it once). */
export const scheduleFrame = (callback: () => void): void => {
  dirty.add(callback)
  handle ??= request(flush)
}

/** Forgets a pending callback (unmounted widget). */
export const cancelFrame = (callback: () => void): void => {
  dirty.delete(callback)
}

/** Test seam: runs pending callbacks now. */
export const flushFrames = (): void => {
  if (handle !== null) {
    if (typeof cancelAnimationFrame === 'function' && typeof handle === 'number') cancelAnimationFrame(handle)
    else clearTimeout(handle as ReturnType<typeof setTimeout>)
  }
  flush()
}
