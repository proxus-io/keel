/** One server-sent event (https://html.spec.whatwg.org/multipage/server-sent-events.html). */
export interface SseMessage {
  event: string
  data: string
  id?: string
  /** Reconnection time the server asked for (`retry:` field), in ms. */
  retry?: number
}

/**
 * Parses a `text/event-stream` body (pure; no EventSource, so requests can carry the bearer header). Handles events split across
 * chunks, LF / CRLF / CR line ends, `:` comments, multi-line `data`, `id`, `retry`, a leading BOM and a missing trailing blank line
 * (the last incomplete event is dropped, as browsers do).
 */
export async function* parseSse(body: ReadableStream<Uint8Array>): AsyncGenerator<SseMessage> {
  const reader = body.getReader()
  const decoder = new TextDecoder()
  let buffer = ''
  let first = true
  let event = ''
  let data: string[] = []
  let id: string | undefined
  let retry: number | undefined
  const take = (line: string): SseMessage | null => {
    if (line === '') {
      const message = data.length > 0 ? { event: event || 'message', data: data.join('\n'), id, retry } : null
      event = ''
      data = []
      retry = undefined
      return message
    }
    if (line.startsWith(':')) return null
    const colon = line.indexOf(':')
    const field = colon < 0 ? line : line.slice(0, colon)
    let value = colon < 0 ? '' : line.slice(colon + 1)
    if (value.startsWith(' ')) value = value.slice(1)
    if (field === 'event') event = value
    else if (field === 'data') data.push(value)
    else if (field === 'id' && !value.includes('\0')) id = value
    else if (field === 'retry' && /^\d+$/.test(value)) retry = Number(value)
    return null
  }
  try {
    for (;;) {
      const { value, done } = await reader.read()
      if (done) return
      buffer += decoder.decode(value, { stream: true })
      if (first && buffer.length > 0) {
        if (buffer.charCodeAt(0) === 0xfeff) buffer = buffer.slice(1)
        first = false
      }
      for (;;) {
        const match = /\r\n|\r|\n/.exec(buffer)
        if (!match) break
        // A trailing CR may be the first half of CRLF split across chunks: wait for the next chunk.
        if (match[0] === '\r' && match.index === buffer.length - 1) break
        const line = buffer.slice(0, match.index)
        buffer = buffer.slice(match.index + match[0].length)
        const message = take(line)
        if (message) yield message
      }
    }
  } finally {
    reader.releaseLock()
  }
}
