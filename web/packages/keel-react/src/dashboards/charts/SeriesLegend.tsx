// Legend of time series: a wrapping list or a table with calcs (last / min / max / mean). Clicking an entry hides / shows the
// series (keyboard accessible buttons).

import { Table, UnstyledButton } from '@mantine/core'
import { t } from '../../i18n/i18n'

export interface LegendEntry {
  key: string
  label: string
  color: string
  hidden: boolean
  /** Calc → formatted value. */
  calcs: Record<string, string>
}

export function SeriesLegend({ entries, mode, calcs, onToggle, maxHeight }: {
  entries: LegendEntry[]
  mode: 'list' | 'table'
  calcs: string[]
  onToggle: (key: string) => void
  maxHeight?: number
}) {
  if (mode === 'table') {
    return (
      <div className="keel-dash-legend-table" style={{ maxHeight }} data-testid="keel-dash-legend">
        <Table fz="xs" verticalSpacing={2} horizontalSpacing={6} highlightOnHover stickyHeader>
          <Table.Thead>
            <Table.Tr>
              <Table.Th>{t('dashview.legend.series')}</Table.Th>
              {calcs.map((c) => <Table.Th key={c} ta="right">{t(`dashview.calc.${c}`)}</Table.Th>)}
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {entries.map((e) => (
              <Table.Tr key={e.key} data-hidden={e.hidden || undefined} className="keel-dash-legend-row">
                <Table.Td>
                  <UnstyledButton onClick={() => onToggle(e.key)} className="keel-dash-legend-item" aria-pressed={!e.hidden}>
                    <span className="keel-dash-swatch" style={{ background: e.color }} />
                    <span className="keel-dash-legend-label">{e.label}</span>
                  </UnstyledButton>
                </Table.Td>
                {calcs.map((c) => <Table.Td key={c} ta="right" className="keel-dash-num">{e.calcs[c] ?? '–'}</Table.Td>)}
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </div>
    )
  }
  return (
    <div className="keel-dash-legend-list" style={{ maxHeight }} data-testid="keel-dash-legend">
      {entries.map((e) => (
        <UnstyledButton key={e.key} onClick={() => onToggle(e.key)} className="keel-dash-legend-item" aria-pressed={!e.hidden} data-hidden={e.hidden || undefined}>
          <span className="keel-dash-swatch" style={{ background: e.color }} />
          <span className="keel-dash-legend-label">{e.label}</span>
          {calcs.map((c) => (
            <span key={c} className="keel-dash-legend-calc">
              {t(`dashview.calc.${c}`)} <b className="keel-dash-num">{e.calcs[c] ?? '–'}</b>
            </span>
          ))}
        </UnstyledButton>
      ))}
    </div>
  )
}
