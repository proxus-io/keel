import { notifications } from '@mantine/notifications'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useRef, useState } from 'react'
import { deleteAttachment, listAttachments, uploadAttachment } from '../../api/attachmentsApi'
import { errorMessage } from '../../api/client'
import type { AttachmentItem, AttachmentsMeta } from '../../api/dashboardTypes'
import { keelKeys } from '../../api/hooks'
import { useKeel } from '../../context'
import { t } from '../../i18n/i18n'
import { planUploads } from './attachmentsModel'

/** Live change name of attachments (the server's pseudo collection), also the last segment of the query key. */
export const ATTACHMENTS = '$attachments'

/**
 * Query key of an object's attachments: a collection key of the owner (`['keel','entity',e,'collection',e,id,'$attachments']`), so live
 * changes of the owner (link events) and `invalidateOwned` refresh it like any collection.
 */
export const attachmentsKey = (entityId: string, id: string) =>
  keelKeys.collection(entityId, { entityId, id, collection: ATTACHMENTS })

export interface UploadState {
  key: string
  name: string
  loaded: number
  total: number
  controller: AbortController
}

/**
 * The attachments of one object: the list (with `canChange` for this object), uploads with real progress (two at a time, cancellable)
 * and removal. Every change refreshes the list and the object's history.
 */
export function useAttachments(entityId: string, id: string, limits: AttachmentsMeta) {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  const key = attachmentsKey(entityId, id)
  const list = useQuery({ queryKey: key, queryFn: ({ signal }) => listAttachments(client, entityId, id, signal) })
  const [uploads, setUploads] = useState<UploadState[]>([])
  const sequence = useRef(0)

  const refresh = () =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: key }),
      queryClient.invalidateQueries({ queryKey: keelKeys.history(entityId, id) }),
    ])

  const update = (k: string, change: Partial<UploadState> | null) =>
    setUploads((all) => (change === null ? all.filter((u) => u.key !== k) : all.map((u) => (u.key === k ? { ...u, ...change } : u))))

  const uploadOne = async (file: File, state: UploadState) => {
    try {
      const item: AttachmentItem = await uploadAttachment(client, entityId, id, file, {
        signal: state.controller.signal,
        onProgress: (loaded, total) => update(state.key, { loaded, total }),
      })
      notifications.show({ color: 'green', message: t('attachments.uploaded', { name: item.fileName }), autoClose: 2500 })
    } catch (e) {
      if (!state.controller.signal.aborted) {
        notifications.show({ color: 'red', title: t('attachments.uploadFailed', { name: file.name }), message: errorMessage(e) })
      }
    } finally {
      update(state.key, null)
    }
  }

  /** Uploads dropped / chosen files: refused ones (size, type, count) are reported, the rest run two at a time. */
  const upload = async (files: readonly File[]) => {
    const current = list.data ? list.data.items.length : 0
    const { accepted, refused } = planUploads(list.data ?? limits, current + uploads.length, files)
    for (const r of refused) notifications.show({ color: 'yellow', title: t('attachments.uploadFailed', { name: r.name }), message: r.reason })
    if (accepted.length === 0) return
    const states = accepted.map((file): UploadState => ({
      key: `u${++sequence.current}`, name: file.name, loaded: 0, total: file.size, controller: new AbortController(),
    }))
    setUploads((all) => [...all, ...states])
    let next = 0
    const worker = async () => {
      while (next < accepted.length) {
        const i = next++
        await uploadOne(accepted[i] as File, states[i] as UploadState)
        await refresh()
      }
    }
    await Promise.all([worker(), worker()])
  }

  const remove = useMutation({
    mutationFn: (item: AttachmentItem) => deleteAttachment(client, entityId, id, item.id),
    onSuccess: (_, item) => notifications.show({ color: 'green', message: t('attachments.deleted', { name: item.fileName }), autoClose: 2500 }),
    onError: (e) => notifications.show({ color: 'red', message: errorMessage(e) }),
    onSettled: () => refresh(),
  })

  const cancel = (k: string) => uploads.find((u) => u.key === k)?.controller.abort()

  return { list, uploads, upload, cancel, remove }
}
