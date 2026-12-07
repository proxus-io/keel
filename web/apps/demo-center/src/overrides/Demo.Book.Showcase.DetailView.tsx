import type { DetailViewProps } from '@keel/react'
import { Alert, Stack } from '@mantine/core'
import { IconBook } from '@tabler/icons-react'
import type { ComponentType } from 'react'

// #region demo:override
/**
 * Override of the named view "Demo.Book.Showcase.DetailView" (the file name is the view id). It wraps the framework view (`Default`) and adds
 * a banner; everything else (layout, validation, permissions) stays model-driven.
 */
export default function BookDetailView({ Default, ...props }: DetailViewProps & { Default: ComponentType<DetailViewProps> }) {
  return (
    <Stack gap="sm">
      <Alert variant="light" color="grape" icon={<IconBook size={18} />} title="Custom view" data-testid="book-override" data-demo-info>
        This banner comes from overrides/Demo.Book.Showcase.DetailView.tsx; the form below is the default DetailView.
      </Alert>
      <Default {...props} />
    </Stack>
  )
}
// #endregion
