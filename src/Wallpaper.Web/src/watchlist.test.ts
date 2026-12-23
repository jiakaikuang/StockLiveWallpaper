import { describe, expect, it, vi } from 'vitest'
import { DashboardStore } from './dashboard'
import { observedDirection, usOpenInBeijing } from './presentation'

it('compares observed prices only when a chart has two usable observations', () => {
  expect(observedDirection(20, 21, 2)).toBe('up')
  expect(observedDirection(20, 19, 2)).toBe('down')
  expect(observedDirection(20, 20, 2)).toBe('neutral')
  expect(observedDirection(20, 20, 1)).toBeNull()
  expect(observedDirection(undefined, 20, 2)).toBeNull()
})

it('replaces the retained start when a new trend arrives and clears it with the series', () => {
  const store = new DashboardStore()
  store.apply({ type: 'delta', sequence: 1, trends: { NVDA: [102, 101] }, trendStarts: { NVDA: 99 } })
  expect(store.getTrendStart('NVDA')).toBe(99)
  store.apply({ type: 'delta', sequence: 2, trends: { NVDA: [97] }, trendStarts: { NVDA: 97 } })
  expect(store.getTrendStart('NVDA')).toBe(97)
  store.apply({ type: 'delta', sequence: 3, trends: { NVDA: [] } })
  expect(store.getTrendStart('NVDA')).toBeUndefined()
})

describe('regular opening bell', () => {
  it('uses New York daylight-saving rules independently of the host time zone', () => {
    expect(usOpenInBeijing(Date.parse('2026-03-06T00:00:00Z'))).toBe('22:30')
    expect(usOpenInBeijing(Date.parse('2026-03-09T00:00:00Z'))).toBe('21:30')
    expect(usOpenInBeijing(Date.parse('2026-10-30T19:00:00Z'))).toBe('21:30')
    expect(usOpenInBeijing(Date.parse('2026-11-02T19:00:00Z'))).toBe('22:30')
  })
})

it('delivers real minute trends independently for each watchlist row', () => {
  const store = new DashboardStore()
  const primaryRow = vi.fn(), hongKongRow = vi.fn()
  store.subscribeQuote('NVDA', primaryRow)
  store.subscribeQuote('1810.HK', hongKongRow)
  store.apply({ type: 'delta', sequence: 1, trends: { '1810.HK': [20, 20.1, 20.05] } })
  expect(store.getTrend('1810.HK')).toEqual([20,20.1,20.05])
  expect(store.getTrend('NVDA')).toBeUndefined()
  expect(primaryRow).not.toHaveBeenCalled()
  expect(hongKongRow).toHaveBeenCalledOnce()
})
