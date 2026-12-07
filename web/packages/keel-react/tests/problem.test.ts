import { describe, expect, it } from 'vitest'
import { KeelApiError } from '../src/api/client'

describe('KeelApiError', () => {
  it('exposes the server trace id and the timeout code', () => {
    const timeout = new KeelApiError(503, { status: 503, detail: 'too long', code: 'timeout', traceId: '4bf92f3577b34da6a3ce929d0e0e4736' }, '503')
    expect(timeout.traceId).toBe('4bf92f3577b34da6a3ce929d0e0e4736')
    expect(timeout.isTimeout).toBe(true)
    expect(timeout.message).toBe('too long')
  })

  it('has no trace id for client-side errors', () => {
    const local = new KeelApiError(404, { detail: 'Unknown entity.' }, 'Not found')
    expect(local.traceId).toBeUndefined()
    expect(local.isTimeout).toBe(false)
    expect(new KeelApiError(503, { traceId: '' }, '503').traceId).toBeUndefined()
  })
})
