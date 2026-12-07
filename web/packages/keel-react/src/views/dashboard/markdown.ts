// A small, safe Markdown subset for dashboard text widgets. The output is a token tree rendered as React elements: no raw HTML is ever
// interpreted (an `<b>` stays the literal text "<b>"), and links are limited to http(s), mailto and app-relative paths.

export type Inline =
  | { type: 'text'; text: string }
  | { type: 'strong'; children: Inline[] }
  | { type: 'em'; children: Inline[] }
  | { type: 'code'; text: string }
  | { type: 'link'; href: string; children: Inline[] }

export type Block =
  | { type: 'heading'; level: 1 | 2 | 3 | 4; children: Inline[] }
  | { type: 'paragraph'; children: Inline[] }
  | { type: 'list'; ordered: boolean; items: Inline[][] }
  | { type: 'code'; text: string }
  | { type: 'rule' }

/** A link target that is safe to follow: http(s), mailto or an app path (`/…`, not `//host`). Anything else is dropped. */
export const safeHref = (href: string): string | null => {
  const h = href.trim()
  if (/^https?:\/\/[^\s]+$/i.test(h) || /^mailto:[^\s]+$/i.test(h)) return h
  if (h.startsWith('/') && !h.startsWith('//') && !h.includes('\\')) return h
  return null
}

const INLINE = /(`[^`]+`)|(\*\*[^*]+\*\*)|(__[^_]+__)|(\*[^*\s][^*]*\*)|(_[^_\s][^_]*_)|(\[[^\]]+\]\([^)\s]+\))/

/** Inline spans: code, strong, emphasis and links; everything else is text. */
export const parseInline = (source: string, depth = 0): Inline[] => {
  const out: Inline[] = []
  let rest = source
  while (rest.length > 0) {
    const m = depth > 4 ? null : INLINE.exec(rest)
    if (!m || m.index === undefined) {
      out.push({ type: 'text', text: rest })
      break
    }
    if (m.index > 0) out.push({ type: 'text', text: rest.slice(0, m.index) })
    const token = m[0]
    if (m[1]) out.push({ type: 'code', text: token.slice(1, -1) })
    else if (m[2] || m[3]) out.push({ type: 'strong', children: parseInline(token.slice(2, -2), depth + 1) })
    else if (m[4] || m[5]) out.push({ type: 'em', children: parseInline(token.slice(1, -1), depth + 1) })
    else {
      const close = token.indexOf('](')
      const label = parseInline(token.slice(1, close), depth + 1)
      const href = safeHref(token.slice(close + 2, -1))
      if (href) out.push({ type: 'link', href, children: label })
      else out.push(...label)
    }
    rest = rest.slice(m.index + token.length)
  }
  return out
}

const BULLET = /^\s*[-*+]\s+(.*)$/
const NUMBERED = /^\s*\d{1,3}[.)]\s+(.*)$/

/** Block structure: headings, paragraphs, bullet / numbered lists, fenced code and rules (at most 4000 characters are read). */
export const parseMarkdown = (source: string): Block[] => {
  const lines = source.slice(0, 4000).replace(/\r\n?/g, '\n').split('\n')
  const blocks: Block[] = []
  let paragraph: string[] = []
  const flush = () => {
    if (paragraph.length > 0) blocks.push({ type: 'paragraph', children: parseInline(paragraph.join(' ')) })
    paragraph = []
  }
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i] as string
    if (line.trim() === '') {
      flush()
      continue
    }
    if (line.trimStart().startsWith('```')) {
      flush()
      const code: string[] = []
      while (++i < lines.length && !(lines[i] as string).trimStart().startsWith('```')) code.push(lines[i] as string)
      blocks.push({ type: 'code', text: code.join('\n') })
      continue
    }
    const heading = /^(#{1,4})\s+(.*)$/.exec(line)
    if (heading) {
      flush()
      blocks.push({ type: 'heading', level: (heading[1] as string).length as 1 | 2 | 3 | 4, children: parseInline((heading[2] as string).trim()) })
      continue
    }
    if (/^\s*([-*_])(\s*\1){2,}\s*$/.test(line)) {
      flush()
      blocks.push({ type: 'rule' })
      continue
    }
    const bullet = BULLET.exec(line)
    const numbered = bullet ? null : NUMBERED.exec(line)
    if (bullet || numbered) {
      flush()
      const ordered = numbered !== null
      const pattern = ordered ? NUMBERED : BULLET
      const items: Inline[][] = []
      let j = i
      for (; j < lines.length; j++) {
        const item = pattern.exec(lines[j] as string)
        if (!item) break
        items.push(parseInline((item[1] as string).trim()))
      }
      i = j - 1
      blocks.push({ type: 'list', ordered, items })
      continue
    }
    paragraph.push(line.trim())
  }
  flush()
  return blocks
}
