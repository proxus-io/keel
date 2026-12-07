import { describe, expect, it } from 'vitest'
import { KeelClient } from '../src/api/client'

describe('device time zone header', () => {
  it('sends the browser zone as X-Keel-Time-Zone on every request', async () => {
    const client = new KeelClient({ baseUrl: '/api' })
    const headers = await client.requestHeaders()
    expect(headers['X-Keel-Time-Zone']).toBe(Intl.DateTimeFormat().resolvedOptions().timeZone)
  })

  it('takes an app-supplied zone, and sends none when it returns undefined', async () => {
    expect((await new KeelClient({ baseUrl: '/api', getDeviceTimeZone: () => 'Asia/Tokyo' }).requestHeaders())['X-Keel-Time-Zone']).toBe('Asia/Tokyo')
    expect('X-Keel-Time-Zone' in (await new KeelClient({ baseUrl: '/api', getDeviceTimeZone: () => undefined }).requestHeaders())).toBe(false)
  })
})
