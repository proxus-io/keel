// A minimal reader of the .eml files the Development "pickup directory" mail sender writes (System.Net.Mail format): headers,
// RFC 2047 encoded words, multipart bodies, base64 / quoted-printable text and attachment names. Display only.

export interface EmlPart {
  contentType: string
  /** Decoded text of text/* parts. */
  text: string | null
  /** Attachment file name. */
  fileName: string | null
  size: number
}

export interface Eml {
  headers: Record<string, string>
  subject: string
  to: string
  from: string
  parts: EmlPart[]
}

const splitHead = (raw: string): [string, string] => {
  const m = /\r?\n\r?\n/.exec(raw)
  return m ? [raw.slice(0, m.index), raw.slice(m.index + m[0].length)] : [raw, '']
}

/** Header lines with continuation lines unfolded; names lower-cased. */
export const parseHeaders = (head: string): Record<string, string> => {
  const headers: Record<string, string> = {}
  let last: string | null = null
  for (const line of head.split(/\r?\n/)) {
    if (/^[ \t]/.test(line) && last) {
      headers[last] += ' ' + line.trim()
      continue
    }
    const i = line.indexOf(':')
    if (i <= 0) continue
    last = line.slice(0, i).trim().toLowerCase()
    headers[last] = line.slice(i + 1).trim()
  }
  return headers
}

const utf8 = (bytes: number[]): string => new TextDecoder('utf-8').decode(new Uint8Array(bytes))

const base64Bytes = (text: string): number[] => {
  const bin = atob(text.replace(/\s+/g, ''))
  return Array.from(bin, (c) => c.charCodeAt(0))
}

/** Quoted-printable to text (soft line breaks removed, =XX bytes decoded as UTF-8). */
export const decodeQuotedPrintable = (text: string): string => {
  const bytes: number[] = []
  const s = text.replace(/=\r?\n/g, '')
  for (let i = 0; i < s.length; i++) {
    if (s[i] === '=' && /^[0-9A-Fa-f]{2}$/.test(s.slice(i + 1, i + 3))) {
      bytes.push(parseInt(s.slice(i + 1, i + 3), 16))
      i += 2
    } else {
      for (const b of new TextEncoder().encode(s[i]!)) bytes.push(b)
    }
  }
  return utf8(bytes)
}

/** RFC 2047 encoded words (`=?utf-8?B?...?=`, `=?utf-8?Q?...?=`) decoded; other text unchanged. */
export const decodeWords = (value: string): string =>
  value.replace(/=\?([^?]+)\?([BbQq])\?([^?]*)\?=(\s+(?==\?))?/g, (_, _charset: string, enc: string, data: string) =>
    enc.toUpperCase() === 'B' ? utf8(base64Bytes(data)) : decodeQuotedPrintable(data.replace(/_/g, ' ')))

const param = (header: string | undefined, name: string): string | null => {
  const m = header ? new RegExp(`${name}\\*?="?([^";]+)"?`, 'i').exec(header) : null
  return m ? decodeWords(m[1]!) : null
}

const decodeBody = (body: string, encoding: string | undefined): { text: string; size: number } => {
  const enc = (encoding ?? '').toLowerCase()
  if (enc === 'base64') {
    const bytes = base64Bytes(body)
    return { text: utf8(bytes), size: bytes.length }
  }
  if (enc === 'quoted-printable') {
    const text = decodeQuotedPrintable(body)
    return { text, size: text.length }
  }
  return { text: body, size: body.length }
}

const parsePart = (raw: string): EmlPart[] => {
  const [head, body] = splitHead(raw)
  const headers = parseHeaders(head)
  const type = headers['content-type'] ?? 'text/plain'
  const boundary = param(type, 'boundary')
  if (type.toLowerCase().startsWith('multipart/') && boundary) {
    return body
      .split(`--${boundary}`)
      .slice(1)
      .filter((p) => !p.startsWith('--'))
      .flatMap((p) => parsePart(p.replace(/^\r?\n/, '')))
  }
  const fileName = param(headers['content-disposition'], 'filename') ?? param(type, 'name')
  const decoded = decodeBody(body.trim(), headers['content-transfer-encoding'])
  const isText = type.toLowerCase().startsWith('text/') && !fileName
  return [{ contentType: type.split(';')[0]!.trim().toLowerCase(), text: isText ? decoded.text : null, fileName, size: decoded.size }]
}

/** Parses one .eml file. */
export const parseEml = (raw: string): Eml => {
  const [head] = splitHead(raw)
  const headers = parseHeaders(head)
  return {
    headers,
    subject: decodeWords(headers.subject ?? ''),
    to: decodeWords(headers.to ?? ''),
    from: decodeWords(headers.from ?? ''),
    parts: parsePart(raw),
  }
}

/** The text to show: the plain-text part, else the HTML part with tags removed. */
export const emlText = (eml: Eml): string => {
  const plain = eml.parts.find((p) => p.contentType === 'text/plain' && p.text !== null)
  if (plain) return plain.text!
  const html = eml.parts.find((p) => p.contentType === 'text/html' && p.text !== null)
  return html ? html.text!.replace(/<(br|\/p|\/tr|\/h\d)\s*\/?>/gi, '\n').replace(/<[^>]+>/g, '').replace(/\n{3,}/g, '\n\n').trim() : ''
}
