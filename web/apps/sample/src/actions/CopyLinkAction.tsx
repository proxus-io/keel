import { t, type SlotProps } from '@keel/react'
import { Button, CopyButton } from '@mantine/core'
import { IconCheck, IconLink } from '@tabler/icons-react'

/** Custom action contributed to the "actionBar" slot of Product: copies a deep link to the open object. */
export function CopyLinkAction({ context }: SlotProps) {
  if (context !== 'edit') return null
  return (
    <CopyButton value={window.location.href}>
      {({ copied, copy }) => (
        <Button size="xs" variant="default" leftSection={copied ? <IconCheck size={14} /> : <IconLink size={14} />} onClick={copy}>
          {copied ? t('sample.linkCopied') : t('sample.copyLink')}
        </Button>
      )}
    </CopyButton>
  )
}
