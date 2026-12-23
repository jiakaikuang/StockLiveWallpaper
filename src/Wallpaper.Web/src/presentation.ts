import type { Quote, Settings } from './dashboard'

export type Language = Settings['language']
export type PriceDirection = 'up' | 'down' | 'neutral'

export function priceDirection(change: number | null | undefined): PriceDirection {
  if (change == null || !Number.isFinite(change) || change === 0) return 'neutral'
  return change > 0 ? 'up' : 'down'
}

export function observedDirection(first: number | undefined, last: number | undefined, count: number): PriceDirection | null {
  if (count < 2 || first == null || last == null || first <= 0 || last <= 0 ||
      !Number.isFinite(first) || !Number.isFinite(last)) return null
  return priceDirection(last - first)
}

const zh = {
  terminal: '市场终端', watchlist: '自选行情', chart: '分时走势', instruments: '只证券',
  lineDaily: '线色 · 相对昨收', lineObserved: '线色 · 相对分时首点', lineWaiting: '线色 · 等待分时数据',
  last: '最新价', previousClose: '昨收', volume: '成交量', symbol: '标的', change: '日涨跌',
  noWatchlist: '在设置中添加自选股', noQuote: '暂无报价', noSeries: '等待可用的分时数据',
  onePoint: '已收到首个价格点', received: '本机收到', marketTime: '报价时间',
  demoBanner: '演示模式 · 模拟行情', cached: '缓存行情', noIndex: '指数行情暂不可用',
  updated: '更新', exchangeClock: '行情市场时间', us: '美股', hk: '港股',
  source: '来源', dayChange: '相对昨收', chartUnit: '报价币种', lateUpdate: '超过 5 分钟未收到新报价',
  connectMissing: '等待桌面主程序', waiting: '等待行情', na: 'N/A',
  prePrice: '盘前价', lastPre: '最近盘前', preWait: '等待本日盘前报价', preMissing: '暂无盘前报价',
}

const en: typeof zh = {
  terminal: 'Market terminal', watchlist: 'Watchlist', chart: 'Intraday', instruments: 'symbols',
  lineDaily: 'Color vs. previous close', lineObserved: 'Color vs. first observed price', lineWaiting: 'Awaiting chart data',
  last: 'Last price', previousClose: 'Previous close', volume: 'Volume', symbol: 'Symbol', change: 'Day change',
  noWatchlist: 'Add symbols from Settings', noQuote: 'Quote unavailable', noSeries: 'Waiting for intraday data',
  onePoint: 'First price point received', received: 'Received locally', marketTime: 'Quote time',
  demoBanner: 'Demo mode · simulated data', cached: 'Cached quote', noIndex: 'Index quotes unavailable',
  updated: 'Updated', exchangeClock: 'Market time', us: 'U.S. market', hk: 'Hong Kong market',
  source: 'Source', dayChange: 'Vs. previous close', chartUnit: 'Quote currency', lateUpdate: 'No new quote for over 5 minutes',
  connectMissing: 'Waiting for the desktop app', waiting: 'Waiting for quotes', na: 'N/A',
  prePrice: 'Pre-market', lastPre: 'Last pre-market', preWait: 'Awaiting today’s pre-market quote', preMissing: 'No pre-market quote',
}

export const copy = (language: Language) => language === 'en-US' ? en : zh

const newYorkDate = new Intl.DateTimeFormat('sv-SE', { timeZone: 'America/New_York', year: 'numeric', month: '2-digit', day: '2-digit' })
const newYorkTime = new Intl.DateTimeFormat('en-GB', { timeZone: 'America/New_York', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })

export function preMarketView(quote: Pick<Quote, 'preMarket' | 'session' | 'transport'> | undefined, now: number, language: Language) {
  const sample = quote?.preMarket
  const words = copy(language)
  const todayET = newYorkDate.format(now)
  const awaiting = quote?.session === 'premarket' && quote.transport !== 'cache'
  const asOf = sample?.asOf ? Date.parse(sample.asOf) : NaN
  if (sample && sample.price > 0 && Number.isFinite(sample.price) && Number.isFinite(asOf) && sample.source?.trim()) {
    const dateET = newYorkDate.format(asOf)
    if (!awaiting || dateET === todayET) {
      const close = sample.previousClose
      const percent = close != null && close > 0 && Number.isFinite(close) ? 100 * (sample.price - close) / close : null
      const source = sample.source.replace(/^Gate CrossEx\s*·\s*/, 'Gate ')
      const date = dateET.slice(0, 4) === todayET.slice(0, 4) ? dateET.slice(5) : dateET
      return { label: dateET === todayET ? words.prePrice : words.lastPre, price: numberLabel(sample.price, language), percent,
        time: `${date} ${newYorkTime.format(asOf)} ET`, source, fullSource: sample.source }
    }
  }
  return { label: awaiting ? words.preWait : words.preMissing, price: null, percent: null, time: null, source: null, fullSource: null }
}

const clockHour = (zone: string) => new Intl.DateTimeFormat('en-GB', { timeZone: zone, hour: '2-digit', hourCycle: 'h23' })
const newYorkHour = clockHour('America/New_York')
const beijingHour = clockHour('Asia/Shanghai')

// Convert the regular NYSE/Nasdaq opening bell using the two IANA zones' current offset.
export function usOpenInBeijing(at: number) {
  const hour = (9 + Number(beijingHour.format(at)) - Number(newYorkHour.format(at)) + 24) % 24
  return `${String(hour).padStart(2, '0')}:30`
}

export function statusText(code: string, language: Language) {
  const localized: Record<string, [string, string]> = {
    connecting: ['正在连接', 'Connecting'], connected: ['行情已连接', 'Feed connected'],
    reconnecting: ['正在重连', 'Reconnecting'], offline: ['网络断开', 'Offline'],
    unavailable: ['数据不可用', 'Data unavailable'], demo: ['演示模式', 'Demo mode'],
  }
  return (localized[code] ?? localized.unavailable)[language === 'en-US' ? 1 : 0]
}

export function transportText(transport: string | undefined, language: Language) {
  const localized: Record<string, [string, string]> = {
    push: ['WebSocket 推送', 'WebSocket push'], snapshot: ['接口快照', 'API snapshot'],
    cache: ['缓存行情', 'Cached quote'], demo: ['演示行情', 'Simulated quote'],
  }
  return localized[transport?.toLowerCase() ?? '']?.[language === 'en-US' ? 1 : 0]
}

export function latencyText(quote: Quote | undefined, language: Language) {
  if (!quote || ['demo', 'cache'].includes(quote.transport?.toLowerCase() ?? '')) return undefined
  const localized: Record<string, [string, string]> = {
    delayed: ['延迟行情', 'Delayed upstream'], verified: ['已确认实时行情', 'Verified real-time feed'],
    unknown: ['上游延迟未核实', 'Upstream latency unverified'],
  }
  return (localized[quote.latency?.toLowerCase() ?? ''] ?? localized.unknown)[language === 'en-US' ? 1 : 0]
}

export function sessionText(session: string | null | undefined, language: Language) {
  const localized: Record<string, [string, string]> = {
    premarket: ['盘前交易', 'Pre-market'], regular: ['正常交易', 'Regular session'],
    postmarket: ['盘后交易', 'After-hours'], closed: ['休市', 'Market closed'],
    unknown: ['交易时段未确认', 'Session unverified'],
  }
  return (localized[session?.toLowerCase() ?? ''] ?? localized.unknown)[language === 'en-US' ? 1 : 0]
}

export function exchangeZone(market?: string) {
  const zones: Record<string, string> = {
    US: 'America/New_York', HK: 'Asia/Hong_Kong', JP: 'Asia/Tokyo', KR: 'Asia/Seoul', CN: 'Asia/Shanghai',
  }
  return zones[market?.toUpperCase() ?? '']
}

export function marketName(market: string | undefined, language: Language) {
  const code = market?.toUpperCase()
  const words = copy(language)
  return code === 'US' ? words.us : code === 'HK' ? words.hk : code
}

const numberFormats = new Map<string, Intl.NumberFormat>()
const timeFormats = new Map<string, Intl.DateTimeFormat>()

export function numberLabel(value: number | null | undefined, language: Language, signed = false, decimal = true) {
  if (value == null || !Number.isFinite(value)) return copy(language).na
  const digits = decimal ? 2 : 0
  const maxDigits = decimal && value !== 0 && Math.abs(value) < 0.01 ? 4 : digits
  const key = [language, digits, maxDigits, signed].join('/')
  let format = numberFormats.get(key)
  if (!format) {
    format = new Intl.NumberFormat(language, {
      minimumFractionDigits: digits, maximumFractionDigits: maxDigits, signDisplay: signed ? 'exceptZero' : 'auto',
    })
    numberFormats.set(key, format)
  }
  return format.format(value)
}

export function marketTimeFormat(language: Language, timeZone?: string, withDate = false) {
  const key = [language, timeZone, withDate].join('/')
  let format = timeFormats.get(key)
  if (!format) {
    format = new Intl.DateTimeFormat(language, {
      timeZone, month: withDate ? '2-digit' : undefined, day: withDate ? '2-digit' : undefined,
      hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23',
    })
    timeFormats.set(key, format)
  }
  return format
}

export function timeLabel(value: string | null | undefined, language: Language, timeZone?: string) {
  if (!value) return undefined
  const date = new Date(value)
  if (!Number.isFinite(date.valueOf())) return undefined
  return marketTimeFormat(language, timeZone, true).format(date)
}

export function quoteIsStale(quote: Quote | undefined, now: number) {
  if (!quote?.receivedAt || !['push', 'snapshot'].includes(quote.transport?.toLowerCase() ?? '')) return false
  if (quote.session?.toLowerCase() === 'closed') return false
  const received = Date.parse(quote.receivedAt)
  return Number.isFinite(received) && now - received > 5 * 60 * 1000
}
