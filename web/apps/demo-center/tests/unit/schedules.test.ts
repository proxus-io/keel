import { describe, expect, it } from 'vitest'
import { decodeQuotedPrintable, decodeWords, emlText, parseEml, parseHeaders } from '../../src/embed/emlModel'

const b64 = (s: string) => btoa(String.fromCharCode(...new TextEncoder().encode(s)))

const EML = [
  'X-Sender: keel@demo.local',
  'MIME-Version: 1.0',
  'From: Keel <keel@demo.local>',
  'To: admin@demo.local',
  `Subject: =?utf-8?B?${b64('Haftalık sipariş raporu')}?=`,
  'Content-Type: multipart/mixed;',
  ' boundary=--boundary_0_abc',
  '',
  '',
  '----boundary_0_abc',
  'Content-Type: text/plain; charset=utf-8',
  'Content-Transfer-Encoding: quoted-printable',
  '',
  'Merhaba,=0D=0A12 sat=C4=B1r ekte.',
  '----boundary_0_abc',
  'Content-Type: application/octet-stream; name=Orders-20261207-0700.xlsx',
  'Content-Transfer-Encoding: base64',
  'Content-Disposition: attachment; filename=Orders-20261207-0700.xlsx',
  '',
  b64('PK fake xlsx'),
  '----boundary_0_abc--',
  '',
].join('\r\n')

describe('pickup mailbox (.eml)', () => {
  it('unfolds headers and decodes encoded words', () => {
    expect(parseHeaders('Subject: a\r\n b\r\nTo: x@y')).toEqual({ subject: 'a b', to: 'x@y' })
    expect(decodeWords(`=?utf-8?B?${b64('Gün')}?=`)).toBe('Gün')
    expect(decodeWords('=?utf-8?Q?G=C3=BCn_sonu?=')).toBe('Gün sonu')
    expect(decodeWords('plain')).toBe('plain')
    expect(decodeQuotedPrintable('a=\r\nb=3D')).toBe('ab=')
  })

  it('reads subject, recipients, the text part and attachment names of a multipart mail', () => {
    const eml = parseEml(EML)
    expect(eml.subject).toBe('Haftalık sipariş raporu')
    expect(eml.to).toBe('admin@demo.local')
    expect(emlText(eml)).toBe('Merhaba,\r\n12 satır ekte.')
    expect(eml.parts.filter((p) => p.fileName).map((p) => [p.fileName, p.size])).toEqual([['Orders-20261207-0700.xlsx', 12]])
  })

  it('falls back to the HTML part without tags', () => {
    const eml = parseEml('Subject: KPI\r\nContent-Type: text/html; charset=utf-8\r\n\r\n<h1>KPIs</h1><table><tr><td>Open</td><td>12</td></tr></table>')
    expect(emlText(eml)).toBe('KPIs\nOpen12')
  })
})
