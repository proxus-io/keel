import { describe, expect, it } from 'vitest'
import { acceptAttribute, checkAttachment, fileKind, planUploads, previewBlob, previewKind } from '../src/views/attachments/attachmentsModel'

const limits = { canChange: true, maxBytes: 1000, maxCount: 3, accept: ['image/png', 'application/pdf', '.txt'] }
const file = (name: string, size: number, type: string) => new File([new Uint8Array(size)], name, { type })

describe('attachments', () => {
  it('previews only from the sniffed type (raster, PDF) or as text, never HTML', () => {
    expect(previewKind({ contentType: 'image/png', fileName: 'a.png' })).toBe('image')
    expect(previewKind({ contentType: 'application/pdf', fileName: 'a.pdf' })).toBe('pdf')
    expect(previewKind({ contentType: 'text/plain', fileName: 'a' })).toBe('text')
    expect(previewKind({ contentType: 'application/octet-stream', fileName: 'notes.TXT' })).toBe('text')
    expect(previewKind({ contentType: 'application/zip', fileName: 'x.txt' })).toBeNull()
    expect(previewKind({ contentType: 'application/octet-stream', fileName: 'page.html' })).toBeNull()
    expect(previewKind({ contentType: 'image/svg+xml', fileName: 'a.svg' })).toBeNull()
    expect(fileKind({ contentType: 'application/zip', fileName: 'a.zip' })).toBe('archive')
    expect(fileKind({ contentType: 'application/octet-stream', fileName: 'a.bin' })).toBe('file')
  })

  it('re-types preview blobs', () => {
    expect(previewBlob(new Blob(['x']), 'pdf', { contentType: 'application/pdf' }).type).toBe('application/pdf')
    expect(previewBlob(new Blob(['x']), 'image', { contentType: 'image/png' }).type).toBe('image/png')
    expect(previewBlob(new Blob(['x']), 'text', { contentType: 'application/octet-stream' }).type).toBe('text/plain;charset=utf-8')
  })

  it('checks size and type up front and plans uploads within the free slots', () => {
    expect(acceptAttribute(limits)).toBe('image/png,application/pdf,.txt')
    expect(acceptAttribute({ accept: [] })).toBeUndefined()
    expect(checkAttachment(limits, file('a.png', 10, 'image/png'))).toBeNull()
    expect(checkAttachment(limits, file('a.TXT', 10, ''))).toBeNull()
    expect(checkAttachment(limits, file('a.png', 1001, 'image/png'))).not.toBeNull()
    expect(checkAttachment(limits, file('a.exe', 10, 'application/x-msdownload'))).not.toBeNull()
    const plan = planUploads(limits, 1, [file('1.png', 1, 'image/png'), file('2.exe', 1, ''), file('3.pdf', 1, 'application/pdf'), file('4.png', 1, 'image/png')])
    expect(plan.accepted.map((f) => f.name)).toEqual(['1.png', '3.pdf'])
    expect(plan.refused.map((r) => r.name)).toEqual(['2.exe', '4.png'])
  })
})
