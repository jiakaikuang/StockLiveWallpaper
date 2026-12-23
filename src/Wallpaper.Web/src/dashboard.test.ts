import { describe, expect, it, vi } from 'vitest'
import { DashboardStore, productChange, type Quote } from './dashboard'
import { latencyText, quoteIsStale, sessionText, transportText } from './presentation'

const receivedAt = '2026-12-03T17:28:00Z'
const marketTime = '2026-12-03T17:27:59Z'
const quote: Quote = {
  symbol: 'NVDA', price: 25, previousClose: null, volume: null, source: 'Gate',
  transport: 'push', latency: 'unknown', session: 'regular', receivedAt, marketTime,
}

// Serialized from Wallpaper.Core.Quote with the desktop app's JsonSerializerDefaults.Web.
const nullableTicker: Quote = JSON.parse(`{
  "symbol":"NVDA","price":124.1,"previousClose":null,"volume":null,
  "marketTime":"2026-12-04T15:35:27.125+00:00","receivedAt":"2026-12-04T15:35:27.376+00:00",
  "source":"Gate CrossEx · ticker","transport":"push","latency":"unknown","session":null,
  "observationTime":"2026-12-04T15:35:27.376+00:00"
}`)

describe('dashboard messages', () => {
  it('keeps timestamp-only updates out of watchlist rows without losing fresh full quotes', () => {
    const store = new DashboardStore()
    const watch = store.watchSelector('NVDA')
    const preMarket = { price: 24, asOf: '2026-12-03T13:30:00Z', source: 'Gate' }
    const sample = { ...quote, preMarket }
    store.apply({ type: 'delta', sequence: 1, quotes: [sample], trends: { NVDA: [24, 25] }, trendStarts: { NVDA: 23 } })
    const first = watch()
    const updated = { ...sample, marketTime: receivedAt, receivedAt: '2026-12-03T17:28:01Z', preMarket: { ...preMarket } }
    store.apply({ type: 'delta', sequence: 2, quotes: [updated], trends: { NVDA: [24, 25] }, trendStarts: { NVDA: 23 } })
    expect(watch()).toBe(first)
    expect(store.getQuote('NVDA')).toBe(updated)
    store.apply({ type: 'delta', sequence: 3, quotes: [{ ...updated, preMarket: { ...preMarket, price: 23 } }] })
    const changed = watch()
    expect(changed).not.toBe(first)
    expect(changed.quote?.preMarket?.price).toBe(23)
    expect(changed.trend).toBe(first.trend)
    store.apply({ type: 'delta', sequence: 4, trendStarts: { NVDA: 26 } })
    expect(watch().trendStart).toBe(26)
    store.apply({ type: 'delta', sequence: 5, quotes: [{ ...updated, price: 26, previousClose: 25 }] })
    expect(productChange(watch().quote)).toEqual({ amount: 1, percent: 4 })
  })

  it('skips identical points and trends but keeps new minutes at the same price', () => {
    const store = new DashboardStore()
    const chart = vi.fn()
    const row = vi.fn()
    const series = { points: [{ time: 60, price: 25 }], trends: { NVDA: [25] }, trendStarts: { NVDA: 25 } }
    store.apply({ type: 'delta', sequence: 1, ...series })
    store.subscribeChart(chart)
    store.subscribeQuote('NVDA', row)
    store.apply({ type: 'delta', sequence: 2, ...series })
    expect(chart).not.toHaveBeenCalled()
    expect(row).not.toHaveBeenCalled()
    store.apply({ type: 'delta', sequence: 3, points: [{ time: 120, price: 25 }], trends: { NVDA: [25, 25] } })
    expect(chart).toHaveBeenCalledOnce()
    expect(row).toHaveBeenCalledOnce()
    expect(store.getPoints()).toHaveLength(2)
  })

  it('keeps pause above coverage and avoids repainting an obsolete series before the resume snapshot', () => {
    const store = new DashboardStore()
    const chart = vi.fn()
    store.apply({ type: 'delta', sequence: 1, points: [{ time: 60, price: 25 }] })
    store.subscribeChart(chart)
    store.setPaused(true)
    store.setCovered(true)
    expect(store.getVisibility()).toBe('paused')
    store.setPaused(false)
    expect(store.getVisibility()).toBe('covered')
    store.setCovered(false)
    expect(store.getVisibility()).toBe('visible')
    expect(chart).not.toHaveBeenCalled()
  })

  it('updates only the changed quote subscribers', () => {
    const store = new DashboardStore()
    const nvidia = vi.fn()
    const amd = vi.fn()
    const metadata = vi.fn()
    store.subscribeQuote('NVDA', nvidia)
    store.subscribeQuote('AMD', amd)
    store.subscribeMetadata(metadata)

    store.apply({ type: 'delta', sequence: 1, quotes: [quote] })

    expect(store.getQuote('NVDA')).toEqual(quote)
    expect(nvidia).toHaveBeenCalledOnce()
    expect(amd).not.toHaveBeenCalled()
    expect(metadata).not.toHaveBeenCalled()
  })

  it('preserves chronological order and updates the current bar in place', () => {
    const store = new DashboardStore()
    store.apply({ type: 'delta', sequence: 1, points: [{ time: 60, price: 17 }, { time: 120, price: 20 }] })
    expect(store.apply({ type: 'delta', sequence: 1, points: [{ time: 180, price: 50 }] })).toBe(false)
    store.apply({ type: 'delta', sequence: 2, points: [{ time: 60, price: 25 }, { time: 120, price: 23 }] })

    expect(store.getPoints()).toEqual([{ time: 60, price: 17 }, { time: 120, price: 23 }])
  })

  it('holds UI notifications during pause and repaints the latest buffered state on resume', () => {
    const store = new DashboardStore()
    const observer = vi.fn()
    const chart = vi.fn()
    store.subscribeQuote('NVDA', observer)
    store.subscribeChart(chart)
    store.setPaused(true)
    store.apply({ type: 'delta', sequence: 1, quotes: [quote], points: [{ time: 60, price: 25 }] })
    expect(observer).not.toHaveBeenCalled()
    expect(chart).not.toHaveBeenCalled()

    store.setPaused(false)

    expect(observer).toHaveBeenCalledOnce()
    expect(chart).toHaveBeenCalledWith({ type: 'replace', points: [{ time: 60, price: 25 }] })
  })

  it('accepts an unknown trading session in the cached snapshot and live ticker update', () => {
    const store = new DashboardStore()
    const future = Date.parse(nullableTicker.marketTime!) + 360_000
    store.apply({
      type: 'snapshot', sequence: 1,
      settings: { watchlist: ['NVDA'], primarySymbol: 'NVDA', theme: 'terminal', language: 'zh-CN', palette: 'china', iconSpace: 14 },
      connection: { code: 'connecting', detail: '' }, instruments: [], series: [],
      quotes: [{ ...nullableTicker, price: 123, transport: 'cache' }],
    })
    let current = store.getQuote('NVDA')
    expect(transportText(current?.transport, 'zh-CN')).toBe('缓存行情')
    expect(latencyText(current, 'en-US')).toBeUndefined()
    expect(quoteIsStale(current, future)).toBe(false)

    store.apply({ type: 'delta', sequence: 2, connection: null, quotes: [nullableTicker] })
    current = store.getQuote('NVDA')
    expect(current?.price).toBe(124.1)
    expect(productChange(current)).toBeNull()
    expect(sessionText(current?.session, 'zh-CN')).toBe('交易时段未确认')
    expect(transportText(current?.transport, 'zh-CN')).toBe('WebSocket 推送')
    expect(latencyText(current, 'zh-CN')).toBe('上游延迟未核实')
    expect(quoteIsStale(current, future)).toBe(true)
  })
})

describe('quote labels', () => {
  it('only computes day change with an available prior close', () => {
    expect(productChange(quote)).toBeNull()
    expect(productChange({ ...quote, previousClose: 20 })).toEqual({ amount: 5, percent: 25 })
  })

  it('uses verified delay and market status independently of push', () => {
    expect(latencyText(quote, 'zh-CN')).toBe('上游延迟未核实')
    expect(latencyText({ ...quote, latency: 'delayed' }, 'en-US')).toBe('Delayed upstream')
    expect(latencyText({ ...quote, transport: 'demo' }, 'en-US')).toBeUndefined()
    const later = Date.parse(marketTime) + 360_000
    expect(quoteIsStale(quote, later)).toBe(true)
    expect(quoteIsStale({ ...quote, marketTime: null }, later)).toBe(true)
    expect(quoteIsStale({ ...quote, session: 'unknown' }, later)).toBe(true)
    expect(quoteIsStale({ ...quote, session: 'closed' }, later)).toBe(false)
  })

  it('measures local silence independently of exchange time and the upstream delay', () => {
    const now = Date.parse(receivedAt)
    expect(quoteIsStale({ ...quote, latency: 'delayed', marketTime: '2026-12-02T12:00:00Z' }, now)).toBe(false)
    expect(quoteIsStale({ ...quote, marketTime: null, session: null, transport: 'snapshot' }, now + 301_000)).toBe(true)
    expect(quoteIsStale({ ...quote, transport: 'cache' }, now + 301_000)).toBe(false)
  })
})
