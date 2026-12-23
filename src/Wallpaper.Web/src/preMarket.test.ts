import { describe, expect, it } from 'vitest'
import type { Quote } from './dashboard'
import { preMarketView } from './presentation'

const sample = { price: 110, previousClose: 100, asOf: '2026-12-04T13:45:00Z', source: 'Gate CrossEx · ticker' }
const regular: Quote = { symbol: 'TEST', price: 130, previousClose: 120, volume: null, marketTime: null,
  receivedAt: '2026-12-04T16:00:00Z', session: 'regular', source: 'Gate', transport: 'push', latency: 'unknown', preMarket: sample }
const now = Date.parse(regular.receivedAt!)

describe('pre-market presentation', () => {
  it('keeps the verified extended-hours price and its own previous close independent of the regular quote', () => {
    expect(preMarketView(regular, now, 'zh-CN')).toMatchObject({
      label: '盘前价', price: '110.00', percent: 10, time: '12-04 08:45 ET', source: 'Gate ticker',
    })
    expect(preMarketView({ ...regular, preMarket: { ...sample, previousClose: null } }, now, 'en-US').percent).toBeNull()
  })

  it('labels stored observations by New York date and suppresses the old price in a newly confirmed session', () => {
    const weekend = Date.parse('2026-12-05T15:00:00Z')
    expect(preMarketView({ ...regular, transport: 'cache' }, weekend, 'zh-CN')).toMatchObject({ label: '最近盘前', time: '12-04 08:45 ET' })
    expect(preMarketView({ ...regular, session: 'premarket' }, Date.parse('2026-12-07T13:00:00Z'), 'zh-CN'))
      .toMatchObject({ label: '等待本日盘前报价', price: null, percent: null })
    expect(preMarketView(regular, Date.parse('2027-01-04T18:00:00Z'), 'en-US').time).toBe('2026-12-04 08:45 ET')
  })

  it('does not invent pre-market values for old records, invalid timestamps or missing provenance', () => {
    expect(preMarketView({ ...regular, preMarket: null }, now, 'en-US').price).toBeNull()
    expect(preMarketView({ ...regular, preMarket: { ...sample, asOf: 'invalid' } }, now, 'en-US').price).toBeNull()
    expect(preMarketView({ ...regular, preMarket: { ...sample, source: '' } }, now, 'en-US').price).toBeNull()
  })
})
