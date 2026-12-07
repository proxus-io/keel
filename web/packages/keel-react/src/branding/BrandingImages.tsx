import { Box, Button, FileButton, Group, Image, Input, Stack, Text } from '@mantine/core'
import { IconPhoto, IconTrash, IconUpload } from '@tabler/icons-react'
import { formatBytes } from '../editors/files'
import { t } from '../i18n/i18n'
import { BRANDING_IMAGE_SLOTS, BRANDING_IMAGE_TYPES, type Branding, type BrandingImageSlot } from './branding'
import { useBrandingImage } from './BrandingSync'

const slotLabel = (slot: BrandingImageSlot) =>
  t(slot === 'logoLight' ? 'branding.logoLight' : slot === 'logoDark' ? 'branding.logoDark' : 'branding.favicon')

function ImageSlot(p: {
  branding: Branding
  slot: BrandingImageSlot
  editable: boolean
  busy: boolean
  onUpload: (slot: BrandingImageSlot, file: File) => void
  onRemove: (slot: BrandingImageSlot) => void
}) {
  const url = useBrandingImage(p.branding, p.slot)
  const image = p.branding[p.slot]
  const label = slotLabel(p.slot)
  return (
    <Input.Wrapper label={label} labelElement="div">
      <Group gap="sm" mt={4} align="center" data-testid={`keel-branding-${p.slot}`}>
        <Box
          w={p.slot === 'favicon' ? 48 : 160}
          h={48}
          p={4}
          style={{
            border: '1px solid var(--mantine-color-default-border)',
            borderRadius: 'var(--mantine-radius-sm)',
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'center',
            // The dark logo is previewed on a dark surface, the others on a light one.
            background: p.slot === 'logoDark' ? 'var(--mantine-color-dark-7)' : 'var(--mantine-color-white)',
          }}
        >
          {url ? (
            <Image src={url} alt={t('file.preview', { name: label })} mah={40} maw="100%" fit="contain" />
          ) : (
            <IconPhoto size={20} color="var(--mantine-color-gray-6)" aria-label={t('file.none')} />
          )}
        </Box>
        {image ? (
          <Text fz="xs" c="dimmed">
            {image.contentType.replace('image/', '').toUpperCase()} · {formatBytes(image.size)}
          </Text>
        ) : null}
        {p.editable ? (
          <Group gap={6}>
            <FileButton onChange={(file) => file && p.onUpload(p.slot, file)} accept={BRANDING_IMAGE_TYPES.join(',')}>
              {(props) => (
                <Button {...props} variant="default" leftSection={<IconUpload size={14} />} loading={p.busy} aria-label={`${t('branding.upload')}: ${label}`}>
                  {t('branding.upload')}
                </Button>
              )}
            </FileButton>
            {image ? (
              <Button
                variant="subtle"
                color="red"
                leftSection={<IconTrash size={14} />}
                disabled={p.busy}
                onClick={() => p.onRemove(p.slot)}
                aria-label={`${t('branding.remove')}: ${label}`}
              >
                {t('branding.remove')}
              </Button>
            ) : null}
          </Group>
        ) : null}
      </Group>
    </Input.Wrapper>
  )
}

/** The three branding images (light / dark logo, favicon): previews, upload (PNG, JPEG, WebP only) and removal. */
export function BrandingImages(p: {
  branding: Branding
  editable: boolean
  busy: boolean
  onUpload: (slot: BrandingImageSlot, file: File) => void
  onRemove: (slot: BrandingImageSlot) => void
}) {
  return (
    <Stack gap="sm">
      {BRANDING_IMAGE_SLOTS.map((slot) => (
        <ImageSlot key={slot} slot={slot} {...p} />
      ))}
      {p.editable ? (
        <Text fz="xs" c="dimmed">
          {t('branding.imageHint')}
        </Text>
      ) : null}
    </Stack>
  )
}

/** Client-side type check before an upload (the server sniffs the bytes and decides). */
export const isBrandingImageFile = (file: { type: string }): boolean => (BRANDING_IMAGE_TYPES as readonly string[]).includes(file.type)
