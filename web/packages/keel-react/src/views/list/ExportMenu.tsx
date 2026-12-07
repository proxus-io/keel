import { ActionIcon, Menu, Tooltip } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { IconDownload, IconFileSpreadsheet, IconFileTypeCsv } from '@tabler/icons-react'
import { useState } from 'react'
import type { ExportFormat, EntityMeta, QueryRequest } from '../../api/types'
import { useKeel } from '../../context'
import { exportErrorMessage, saveFile } from './exportRequest'
import { t } from '../../i18n/i18n'
import { currentTimeZone } from '../../i18n/i18n'
import { browserTimeZone } from '../../i18n/zone'
import { ScheduleMenuItem } from '../../schedules/ScheduleMenuItem'
import { exportDraft } from '../../schedules/scheduleModel'

export interface ExportMenuProps {
  entity: EntityMeta
  /** The list's current filter, sort and visible columns (null: nothing to export). */
  request: () => Pick<QueryRequest, 'filter' | 'sort' | 'select'> | null
  /** Caption of the applied variant (names a scheduled export). */
  label?: string | null
}

/** Export button of the list toolbar: CSV or Excel of the rows matching the current view (server-side, permission-trimmed, row-limited). */
export function ExportMenu({ entity, request, label }: ExportMenuProps) {
  const { client } = useKeel()
  const [busy, setBusy] = useState<ExportFormat | null>(null)
  const run = async (format: ExportFormat) => {
    const body = request()
    if (!body) {
      notifications.show({ color: 'yellow', title: t('export.nothing'), message: t('export.nothingDetail') })
      return
    }
    setBusy(format)
    try {
      const timeZone = currentTimeZone() ?? browserTimeZone()
      const { blob, fileName } = await client.exportRows(entity.id, format, body, { timeZone })
      saveFile(blob, fileName)
    } catch (error) {
      notifications.show({ color: 'red', title: t('export.failed'), message: exportErrorMessage(error) })
    } finally {
      setBusy(null)
    }
  }
  return (
    <Menu position="bottom-end" shadow="md">
      <Menu.Target>
        <Tooltip label={t('export.title')}>
          <ActionIcon variant="default" size="md" aria-label={t('export.title')} loading={busy !== null} data-testid="keel-export">
            <IconDownload size={16} />
          </ActionIcon>
        </Tooltip>
      </Menu.Target>
      <Menu.Dropdown>
        <Menu.Label>{t('export.menuLabel', { entity: entity.caption })}</Menu.Label>
        <Menu.Item leftSection={<IconFileTypeCsv size={14} />} onClick={() => void run('csv')} data-testid="keel-export-csv">
          CSV (.csv)
        </Menu.Item>
        <Menu.Item leftSection={<IconFileSpreadsheet size={14} />} onClick={() => void run('xlsx')} data-testid="keel-export-xlsx">
          Excel (.xlsx)
        </Menu.Item>
        <ScheduleMenuItem divider draft={() => {
          const body = request()
          return body ? exportDraft(entity, body, label) : null
        }} />
      </Menu.Dropdown>
    </Menu>
  )
}
