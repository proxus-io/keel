import { ActionIcon, Tooltip } from '@mantine/core'
import { IconUpload } from '@tabler/icons-react'
import { useState } from 'react'
import type { EntityMeta } from '../../api/types'
import { t } from '../../i18n/i18n'
import { ImportWizard } from './ImportWizard'

/** Whether the import action is offered: regular entities whose meta grants it (importable, permitted, not view-as). */
export const canImport = (entity: EntityMeta): boolean => entity.kind === 'entity' && entity.operations.import === true

export interface ImportButtonProps {
  entity: EntityMeta
}

/** Import button of the list toolbar: opens the upload → map → preview → result wizard. */
export function ImportButton({ entity }: ImportButtonProps) {
  const [open, setOpen] = useState(false)
  return (
    <>
      <Tooltip label={t('import.title')}>
        <ActionIcon variant="default" size="md" aria-label={t('import.title')} onClick={() => setOpen(true)} data-testid="keel-import">
          <IconUpload size={16} />
        </ActionIcon>
      </Tooltip>
      {open ? <ImportWizard entity={entity} onClose={() => setOpen(false)} /> : null}
    </>
  )
}
