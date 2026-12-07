import { Box, Group, Image, Input, Text } from '@mantine/core'
import { IconPhoto } from '@tabler/icons-react'
import { t } from '../i18n/i18n'
import type { EditorProps } from '../registry/registry'
import { FileActions, useFileField } from './FileEditor'
import { formatBytes, useObjectUrl } from './files'

/**
 * Editor of image `[File]` members (alias `image`): a thumbnail (at most 240 px) loaded with the bearer token — the own pending upload
 * before saving, the attached file afterwards — plus upload, replace and remove.
 */
export function ImageEditor(p: EditorProps) {
  const field = useFileField(p)
  const load = field.loader(true)
  const { url, failed } = useObjectUrl(load && field.value ? `${field.value}|${field.pending ? 'p' : 'a'}` : null, (signal) => load!(signal))
  const name = field.info?.fileName ?? p.label
  return (
    <Input.Wrapper
      labelElement="div"
      label={p.hideLabel ? undefined : p.label}
      required={p.required && !p.readOnly}
      error={field.error ?? p.error}
      description={p.description}
    >
      <Group align="flex-end" gap="sm" mt={4} id={p.id} role="group" aria-label={p.label} data-file-member={p.member.name}>
        <Box
          w={field.value ? undefined : 120}
          h={field.value ? undefined : 90}
          style={{
            border: '1px solid var(--mantine-color-default-border)',
            borderRadius: 'var(--mantine-radius-sm)',
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'center',
            overflow: 'hidden',
          }}
        >
          {url ? (
            <Image src={url} alt={t('file.preview', { name })} maw={240} mah={240} fit="contain" data-testid="image-preview" />
          ) : (
            <IconPhoto size={32} color="var(--mantine-color-dimmed)" aria-label={field.value && !failed ? t('common.loading') : t('file.none')} />
          )}
        </Box>
        {field.info && (
          <Text size="xs" c="dimmed">
            {field.info.fileName} · {formatBytes(field.info.size)}
            {field.pending ? ` · ${t('file.pending')}` : ''}
          </Text>
        )}
      </Group>
      <FileActions p={p} field={field} />
    </Input.Wrapper>
  )
}
