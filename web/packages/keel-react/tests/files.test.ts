import { describe, expect, it } from 'vitest'
import { KeelApiError, KeelClient } from '../src/api/client'
import type { FileMemberMeta, MemberMeta } from '../src/api/types'
import { acceptAttribute, attachedInfo, checkFile, entityIdOf, formatBytes } from '../src/editors/files'

const image: FileMemberMeta = { maxBytes: 2_000_000, accept: [], image: true }
const pdf: FileMemberMeta = { accept: ['application/pdf', '.dxf'], image: false }

describe('files', () => {
  it('checks size, raster types and Accept before uploading', () => {
    expect(checkFile(image, { name: 'a.png', size: 10, type: 'image/png' })).toBeNull()
    expect(checkFile(image, { name: 'a.png', size: 2_000_001, type: 'image/png' })).toBe('The file is larger than 1.9 MB.')
    expect(checkFile(image, { name: 'a.svg', size: 10, type: 'image/svg+xml' })).toBe('This file type is not allowed.')
    expect(checkFile(pdf, { name: 'r.pdf', size: 10, type: 'application/pdf' })).toBeNull()
    expect(checkFile(pdf, { name: 'plan.DXF', size: 10, type: '' })).toBeNull()
    expect(checkFile(pdf, { name: 'x.png', size: 10, type: 'image/png' })).toBe('This file type is not allowed.')
    expect(checkFile(undefined, { name: 'x', size: 1e12, type: '' })).toBeNull()
    expect(checkFile({ accept: [], image: false }, { name: 'any.bin', size: 1e9, type: '' })).toBeNull()
  })

  it('formats sizes and builds the accept attribute', () => {
    expect(formatBytes(512)).toBe('512 B')
    expect(formatBytes(1536)).toBe('1.5 KB')
    expect(acceptAttribute(image)).toBe('image/png,image/jpeg,image/gif,image/webp')
    expect(acceptAttribute(pdf)).toBe('application/pdf,.dxf')
    expect(acceptAttribute({ accept: [], image: false })).toBeUndefined()
  })

  it('reads $files only while the member still holds the attached file', () => {
    const member = { id: 'Inventory.Product.PhotoId', name: 'PhotoId' } as MemberMeta
    const object = { PhotoId: 'f1', $files: { PhotoId: { fileName: 'a.png', contentType: 'image/png', size: 3 } } }
    expect(attachedInfo(object, member, 'f1')?.fileName).toBe('a.png')
    expect(attachedInfo(object, member, 'f2')).toBeNull()
    expect(attachedInfo(null, member, 'f1')).toBeNull()
    expect(entityIdOf(member)).toBe('Inventory.Product')
  })

  it('uploads the raw body with the percent-encoded file name and downloads blobs', async () => {
    const calls: { url: string; init: RequestInit }[] = []
    const fetch = (async (url: string, init: RequestInit) => {
      calls.push({ url, init })
      if (init.method === 'POST') {
        return new Response(JSON.stringify({ id: 'f1', fileName: 'Ürün raporu.pdf', contentType: 'application/pdf', size: 4, sha256: 'ab' }), {
          status: 201,
          headers: { 'Content-Type': 'application/json' },
        })
      }
      return new Response(new Uint8Array([1, 2, 3]), { status: 200, headers: { 'Content-Type': 'application/octet-stream' } })
    }) as unknown as typeof globalThis.fetch
    const client = new KeelClient({ baseUrl: 'http://api/api/', getToken: () => 'tok', fetch })
    const file = new File([new Uint8Array([37, 80, 68, 70])], 'Ürün raporu.pdf', { type: 'application/pdf' })
    const uploaded = await client.uploadFile('Inventory.Inspection', 'ReportId', file)
    expect(uploaded.id).toBe('f1')
    const post = calls[0]!
    expect(post.url).toBe('http://api/api/files?entity=Inventory.Inspection&member=ReportId')
    const headers = post.init.headers as Record<string, string>
    expect(headers['X-File-Name']).toBe('%C3%9Cr%C3%BCn%20raporu.pdf')
    expect(headers['Content-Type']).toBe('application/pdf')
    expect(headers.Authorization).toBe('Bearer tok')
    expect(post.init.body).toBe(file)

    const blob = await client.fileBlob('Inventory.Product', 'p1', 'PhotoId', { inline: true })
    expect(blob.size).toBe(3)
    expect(calls[1]!.url).toBe('http://api/api/data/Inventory.Product/p1/files/PhotoId?inline=1')
    await client.pendingFileBlob('f1')
    expect(calls[2]!.url).toBe('http://api/api/files/f1')
  })

  it('surfaces upload problems (413 / 400) as KeelApiError', async () => {
    const fetch = (async () =>
      new Response(JSON.stringify({ status: 413, code: 'keel.file.tooLarge', detail: 'The file exceeds 2000000 bytes.' }), {
        status: 413,
        headers: { 'Content-Type': 'application/problem+json' },
      })) as unknown as typeof globalThis.fetch
    const client = new KeelClient({ baseUrl: 'http://api/api', fetch })
    const error = await client.uploadFile('Inventory.Product', 'PhotoId', new Blob([new Uint8Array(3)])).catch((e: unknown) => e)
    expect(error).toBeInstanceOf(KeelApiError)
    expect((error as KeelApiError).status).toBe(413)
    expect((error as KeelApiError).message).toBe('The file exceeds 2000000 bytes.')
  })
})
