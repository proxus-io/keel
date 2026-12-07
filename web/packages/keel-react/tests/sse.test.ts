import { describe, expect, it } from 'vitest'
import { parseSse, type SseMessage } from '../src/api/sse'

const streamOf = (...chunks: string[]) => {
  const encoder = new TextEncoder()
  return new ReadableStream<Uint8Array>({
    start(controller) {
      for (const c of chunks) controller.enqueue(encoder.encode(c))
      controller.close()
    },
  })
}

const collect = async (...chunks: string[]) => {
  const out: SseMessage[] = []
  for await (const m of parseSse(streamOf(...chunks))) out.push(m)
  return out
}

describe('parseSse', () => {
  it('parses events, ids, retry and multi-line data', async () => {
    const messages = await collect('retry: 3000\nevent: hello\ndata: {"heartbeat":25}\n\n', 'event: change\nid: 7\ndata: a\ndata: b\n\n')
    expect(messages).toEqual([
      { event: 'hello', data: '{"heartbeat":25}', id: undefined, retry: 3000 },
      { event: 'change', data: 'a\nb', id: '7', retry: undefined },
    ])
  })

  it('handles chunk boundaries anywhere, CRLF split across chunks and comments', async () => {
    const text = ': keepalive\r\nevent: change\r\ndata: {"x":1}\r\n\r\nevent: ping\r\ndata: {}\r\n\r\n'
    const whole = await collect(text)
    for (let i = 1; i < text.length; i++) expect(await collect(text.slice(0, i), text.slice(i))).toEqual(whole)
    expect(whole.map((m) => m.event)).toEqual(['change', 'ping'])
    expect(await collect(...text.split(''))).toEqual(whole)
  })

  it('accepts lone CR line ends, a BOM and fields without a space; drops an unterminated event and data-less events', async () => {
    const messages = await collect('﻿event:a\rdata:1\r\revent: empty\n\nevent: cut\ndata: 2')
    expect(messages).toEqual([{ event: 'a', data: '1', id: undefined, retry: undefined }])
  })

  it('defaults the event type to message and ignores unknown fields and bad retry values', async () => {
    expect(await collect('foo: bar\nretry: soon\ndata: x\n\n')).toEqual([{ event: 'message', data: 'x', id: undefined, retry: undefined }])
  })
})
