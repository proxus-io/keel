// STUB (owned by the dashboard viewer track): renders a dashboard's sections on the 24-column grid. With `editable` the grid
// allows drag and resize and reports layout changes; `selected` highlights a widget. The builder uses this same component.

import type { DashboardDoc, GridItem } from '../model/doc'

export interface DashboardCanvasProps {
  doc: DashboardDoc
  /** Widgets the viewer cannot read (DashboardRecord.hiddenElements). */
  hiddenElements?: string[]
  variables?: Record<string, string[]>
  context?: { entity: string; id: string }
  /** Time override (picker state); defaults to doc.time. */
  time?: { from: string; to?: string; zone?: string }
  editable?: boolean
  selected?: string | null
  onSelect?: (elementId: string) => void
  onLayoutChange?: (sectionId: string, items: GridItem[]) => void
  kiosk?: boolean
}

export function DashboardCanvas(_props: DashboardCanvasProps) {
  return null
}
