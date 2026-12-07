// Keyboard shortcuts of the builder: Ctrl/Cmd+Z undo, Ctrl/Cmd+Shift+Z (or Y) redo, Ctrl/Cmd+S save, Ctrl/Cmd+D duplicate,
// Delete / Backspace remove, arrows nudge (Shift: 4 cells), Escape deselects. Ignored while typing in a field or in a dialog.

import { useEffect, useEffectEvent } from 'react'
import { nudgeWidget } from './model/docOps'
import type { Builder } from './useBuilder'

const typing = (target: EventTarget | null): boolean => {
  if (!(target instanceof HTMLElement)) return false
  if (target.isContentEditable) return true
  if (target.closest('[role="dialog"]')) return true
  const tag = target.tagName
  return tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT'
}

const ARROWS: Record<string, [number, number]> = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }

export function useBuilderKeys(builder: Builder, onSaveRequest: () => void) {
  const onKey = useEffectEvent((e: KeyboardEvent) => {
    const mod = e.ctrlKey || e.metaKey
    const key = e.key.toLowerCase()
    if (mod && key === 's') {
      e.preventDefault()
      onSaveRequest()
      return
    }
    if (typing(e.target)) return
    if (mod && key === 'z') {
      e.preventDefault()
      if (e.shiftKey) builder.redo()
      else builder.undo()
      return
    }
    if (mod && key === 'y') {
      e.preventDefault()
      builder.redo()
      return
    }
    const selected = builder.selected
    if (!selected) return
    if (mod && key === 'd') {
      e.preventDefault()
      builder.duplicateSelected()
      return
    }
    if (e.key === 'Delete' || e.key === 'Backspace') {
      e.preventDefault()
      builder.removeSelected()
      return
    }
    if (e.key === 'Escape') {
      builder.setSelected(null)
      return
    }
    const arrow = ARROWS[e.key]
    if (arrow && !mod) {
      e.preventDefault()
      const step = e.shiftKey ? 4 : 1
      builder.change(nudgeWidget(builder.doc, selected, arrow[0] * step, arrow[1] * step), `nudge:${selected}`)
    }
  })
  useEffect(() => {
    const handler = (e: KeyboardEvent) => onKey(e)
    window.addEventListener('keydown', handler)
    return () => window.removeEventListener('keydown', handler)
  }, [])
}
