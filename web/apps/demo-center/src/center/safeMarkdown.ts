import { Marked } from 'marked'

/**
 * Hrefs a catalog Markdown link (or image) may use: relative ones starting with "/", "?" or "#", absolute http(s) URLs, and plain
 * relative paths without a scheme. A plain path may contain neither ":" nor "&" (an HTML entity such as "&#58;" could hide a scheme),
 * nor whitespace. Everything else — javascript:, data:, vbscript:, mailto:, obfuscated schemes — is dropped (security review http-6:
 * marked passes javascript: links through unchanged).
 */
export function isSafeHref(href: string): boolean {
  if (/^[/?#]/.test(href)) return true
  if (/^https?:\/\//i.test(href)) return true
  return /^[A-Za-z0-9._~-][^:&\s]*$/.test(href)
}

const escapeText = (text: string): string =>
  text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;')

// Catalog text is repo-authored, but still rendered without raw HTML and with links restricted to isSafeHref. Returning false
// falls back to marked's own renderer.
const marked = new Marked({
  async: false,
  renderer: {
    html: () => '',
    link(token) {
      return isSafeHref(token.href) ? false : this.parser.parseInline(token.tokens)
    },
    image(token) {
      return isSafeHref(token.href) ? false : escapeText(token.text)
    },
  },
})

export const renderMarkdown = (text: string, inline = true): string =>
  (inline ? marked.parseInline(text, { async: false }) : marked.parse(text, { async: false })) as string
