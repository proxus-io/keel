import { Image } from '@mantine/core'
import { IconPaperclip } from '@tabler/icons-react'
import type { EntityMeta, MemberMeta, Row } from '../../api/types'
import { useKeel } from '../../context'
import { useObjectUrl } from '../../editors/files'
import { t } from '../../i18n/i18n'

/** List cell of a `[File]` member: a 28 px thumbnail for image members (loaded with the bearer token), a paperclip otherwise. */
export function FileCell({ entity, member, row, value }: { entity: EntityMeta; member: MemberMeta; row: Row; value: string }) {
  const { client } = useKeel()
  const objectId = entity.key ? (row[entity.key] as string | undefined) : undefined
  const thumbnail = member.file?.image === true && objectId !== undefined
  const { url } = useObjectUrl(thumbnail ? `${objectId}|${value}` : null, (signal) =>
    client.fileBlob(entity.id, objectId!, member.name, { inline: true, signal }))
  if (url) return <Image src={url} alt={t('file.preview', { name: member.caption })} h={28} w={28} fit="cover" radius="sm" />
  return <IconPaperclip size={14} aria-label={t('file.hasFile')} role="img" />
}
