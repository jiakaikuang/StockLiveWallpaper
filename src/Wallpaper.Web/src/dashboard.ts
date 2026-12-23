export interface Settings {
  watchlist: string[]
  primarySymbol: string
  theme: 'terminal' | 'minimal'
  language: 'zh-CN' | 'en-US'
  palette: 'china' | 'international'
  iconSpace: number
}

export interface Instrument {
  symbol: string
  name: string
  market: string
  currency: string | null
}

export interface Connection {
  code: string
  detail: string
}

export interface Quote {
  symbol: string
  price: number | null
  previousClose: number | null
  volume: number | null
  marketTime: string | null
  receivedAt: string | null
  source: string
  transport: string
  latency: string
  session: string | null
  observationTime?: string | null
  preMarket?: {
    price: number
    asOf: string
    source: string
    previousClose?: number | null
  } | null
}

export interface Point {
  time: number
  price: number
}

interface Metadata {
  settings: Settings
  instruments: Map<string, Instrument>
}

interface Snapshot {
  type: 'snapshot'
  sequence: number
  settings: Settings
  connection: Connection
  instruments: Instrument[]
  quotes: Quote[]
  series: Point[]
  trends?: Record<string, number[]> | null
  trendStarts?: Record<string, number> | null
}

interface Delta {
  type: 'delta'
  sequence: number
  connection?: Connection | null
  quotes?: Quote[]
  points?: Point[]
  trends?: Record<string, number[]> | null
  trendStarts?: Record<string, number> | null
}

type ChartChange = { type: 'replace' | 'update'; points: Point[] }
type Listener = () => void
type RenderPolicy = { type: 'renderPolicy'; covered: boolean; diagnostics: boolean }
type Visibility = 'visible' | 'covered' | 'paused'

// Watchlist rows omit the constantly changing receive/market times, volume and latency.
// The main quote and facts keep subscribing to the complete quote.
type WatchQuote = Pick<Quote, 'price' | 'previousClose' | 'transport' | 'session' | 'preMarket'>
interface WatchRowState {
  quote?: WatchQuote
  trend?: number[]
  trendStart?: number
}

function sameWatchQuote(a?: WatchQuote, b?: WatchQuote) {
  return a === b || (a != null && b != null &&
    a.price === b.price && a.previousClose === b.previousClose &&
    a.transport === b.transport && a.session === b.session &&
    a.preMarket?.price === b.preMarket?.price && a.preMarket?.previousClose === b.preMarket?.previousClose &&
    a.preMarket?.asOf === b.preMarket?.asOf && a.preMarket?.source === b.preMarket?.source)
}

export function productChange(quote: Pick<Quote, 'price' | 'previousClose'> | undefined) {
  if (quote?.price == null || !Number.isFinite(quote.price) || quote.price <= 0 ||
      quote.previousClose == null || !Number.isFinite(quote.previousClose) || quote.previousClose <= 0) return null
  const amount = quote.price - quote.previousClose
  return { amount, percent: amount / quote.previousClose * 100 }
}

function validPoint(point: Point) {
  return Number.isSafeInteger(point.time) && point.time > 0 && Number.isFinite(point.price) && point.price > 0
}

export class DashboardStore {
  private static readonly maxPoints = 2200
  private metadata: Metadata = {
    settings: { watchlist: [], primarySymbol: '', theme: 'terminal', language: 'zh-CN', palette: 'china', iconSpace: 14 },
    instruments: new Map(),
  }
  private connection: Connection = { code: 'connecting', detail: '' }
  private quotes = new Map<string, Quote>()
  private points: Point[] = []
  private trends = new Map<string, number[]>()
  private trendStarts = new Map<string, number>()
  private metadataListeners = new Set<Listener>()
  private connectionListeners = new Set<Listener>()
  private quoteListeners = new Map<string, Set<Listener>>()
  private chartListeners = new Set<(change: ChartChange) => void>()
  private visibilityListeners = new Set<Listener>()
  private covered = false
  private buffered = false
  sequence = -1
  paused = false

  getMetadata = () => this.metadata
  getConnection = () => this.connection
  getQuote = (symbol: string) => this.quotes.get(symbol)
  getPoints = () => this.points
  getTrend = (symbol: string) => this.trends.get(symbol)
  getTrendStart = (symbol: string) => this.trendStarts.get(symbol)
  getVisibility = (): Visibility => this.paused ? 'paused' : this.covered ? 'covered' : 'visible'

  // Cache one selector per mounted row, not one per catalog symbol.
  watchSelector(symbol: string) {
    let current: WatchRowState = {}
    return () => {
      const quote = this.getQuote(symbol)
      const trend = this.getTrend(symbol)
      const trendStart = this.getTrendStart(symbol)
      if (trend !== current.trend || trendStart !== current.trendStart || !sameWatchQuote(current.quote, quote))
        current = { quote, trend, trendStart }
      return current
    }
  }

  subscribeVisibility = (listener: Listener) => {
    this.visibilityListeners.add(listener)
    return () => this.visibilityListeners.delete(listener)
  }

  setCovered(covered: boolean) {
    if (this.covered === covered) return
    this.covered = covered
    if (!this.paused) this.visibilityListeners.forEach(listener => listener())
  }

  subscribeMetadata = (listener: Listener) => {
    this.metadataListeners.add(listener)
    return () => this.metadataListeners.delete(listener)
  }

  subscribeConnection = (listener: Listener) => {
    this.connectionListeners.add(listener)
    return () => this.connectionListeners.delete(listener)
  }

  subscribeQuote = (symbol: string, listener: Listener) => {
    const listeners = this.quoteListeners.get(symbol) ?? new Set<Listener>()
    listeners.add(listener)
    this.quoteListeners.set(symbol, listeners)
    return () => {
      listeners.delete(listener)
      if (listeners.size === 0) this.quoteListeners.delete(symbol)
    }
  }

  subscribeChart = (listener: (change: ChartChange) => void) => {
    this.chartListeners.add(listener)
    return () => this.chartListeners.delete(listener)
  }

  apply(message: Snapshot | Delta) {
    if (!Number.isSafeInteger(message.sequence) || message.sequence <= this.sequence) return false
    this.sequence = message.sequence
    if (this.paused) this.buffered = true
    if (message.type === 'snapshot') {
      this.metadata = {
        settings: message.settings,
        instruments: new Map(message.instruments.map(instrument => [instrument.symbol, instrument])),
      }
      this.connection = message.connection
      this.quotes = new Map(message.quotes.map(quote => [quote.symbol, quote]))
      this.trends = new Map(Object.entries(message.trends ?? {}))
      this.trendStarts = new Map(Object.entries(message.trendStarts ?? {}))
      const byTime = new Map(message.series.filter(validPoint).map(point => [point.time, point]))
      this.points = [...byTime.values()].sort((a, b) => a.time - b.time).slice(-DashboardStore.maxPoints)
      this.notifySnapshot()
      return true
    }

    if (message.connection) {
      this.connection = message.connection
      if (!this.paused) this.connectionListeners.forEach(listener => listener())
    }
    const changedSymbols = new Set<string>()
    for (const [symbol, values] of Object.entries(message.trends ?? {})) {
      const before = this.trends.get(symbol)
      if (before?.length !== values.length || !values.every((value, i) => value === before[i])) {
        this.trends.set(symbol, values)
        changedSymbols.add(symbol)
      }
      if (message.trendStarts?.[symbol] == null && this.trendStarts.delete(symbol)) changedSymbols.add(symbol)
    }
    for (const [symbol, start] of Object.entries(message.trendStarts ?? {})) {
      if (this.trendStarts.get(symbol) === start) continue
      this.trendStarts.set(symbol, start)
      changedSymbols.add(symbol)
    }
    for (const quote of message.quotes ?? []) {
      this.quotes.set(quote.symbol, quote)
      changedSymbols.add(quote.symbol)
    }
    if (!this.paused) changedSymbols.forEach(symbol => this.quoteListeners.get(symbol)?.forEach(listener => listener()))

    const newPoints: Point[] = []
    for (const point of message.points ?? []) {
      if (!validPoint(point)) continue
      const lastPoint = this.points.at(-1)
      if (lastPoint && point.time < lastPoint.time) continue
      if (point.time === lastPoint?.time) {
        if (point.price === lastPoint.price) continue
        this.points[this.points.length - 1] = point
      } else this.points.push(point)
      newPoints.push(point)
    }
    if (this.points.length > DashboardStore.maxPoints) {
      this.points = this.points.slice(-Math.floor(DashboardStore.maxPoints * 0.85))
      if (!this.paused) this.publishChart({ type: 'replace', points: this.points })
    } else if (newPoints.length > 0 && !this.paused) {
      this.publishChart({ type: 'update', points: newPoints })
    }
    return true
  }

  setPaused(paused: boolean) {
    if (this.paused === paused) return false
    this.paused = paused
    this.visibilityListeners.forEach(listener => listener())
    if (!paused && this.buffered) {
      this.buffered = false
      this.notifySnapshot()
      return true
    }
    return false
  }

  private notifySnapshot() {
    if (this.paused) return
    this.metadataListeners.forEach(listener => listener())
    this.connectionListeners.forEach(listener => listener())
    this.quoteListeners.forEach(listeners => listeners.forEach(listener => listener()))
    this.publishChart({ type: 'replace', points: this.points })
  }

  private publishChart(change: ChartChange) {
    this.chartListeners.forEach(listener => listener(change))
  }
}

type WebViewBridge = {
  addEventListener: (name: 'message', handler: (event: MessageEvent<unknown>) => void) => void
  postMessage: (message: object) => void
}

export const dashboard = new DashboardStore()
let renderReady = false
let renderFailed = false

function getWebViewBridge() {
  return (window as typeof window & { chrome?: { webview?: WebViewBridge } }).chrome?.webview
}

export function reportRenderFailure() {
  if (renderFailed) return
  renderFailed = true
  getWebViewBridge()?.postMessage({ type: 'render-failed' })
}

export function reportDashboardReady() {
  if (renderReady || renderFailed) return
  renderReady = true
  getWebViewBridge()?.postMessage({ type: 'ready' })
}

export function connectDashboard() {
  const bridge = getWebViewBridge()
  if (!bridge) return

  // Older hosts and standalone probes expect a render acknowledgment by default.
  let diagnostics = true
  let frame = 0
  const cancelAcknowledgment = () => {
    if (frame !== 0) cancelAnimationFrame(frame)
    frame = 0
  }
  const acknowledgeRender = () => {
    if (!diagnostics || frame !== 0 || dashboard.paused || dashboard.sequence < 0 || renderFailed) return
    frame = requestAnimationFrame(() => {
      frame = requestAnimationFrame(() => {
        frame = 0
        if (diagnostics && !dashboard.paused && !renderFailed) bridge.postMessage({ type: 'rendered', sequence: dashboard.sequence })
      })
    })
  }

  bridge.addEventListener('message', event => {
    if (!event.data || typeof event.data !== 'object') return
    const message = event.data as Snapshot | Delta | RenderPolicy | { type: 'paused'; paused: boolean }
    if (message.type === 'renderPolicy') {
      if (typeof message.covered !== 'boolean' || typeof message.diagnostics !== 'boolean') return
      diagnostics = message.diagnostics
      if (!diagnostics) cancelAcknowledgment()
      dashboard.setCovered(message.covered)
      return
    }
    if (message.type === 'paused') {
      if (typeof message.paused !== 'boolean') return
      if (message.paused) cancelAcknowledgment()
      const restored = dashboard.setPaused(message.paused)
      document.documentElement.classList.toggle('render-paused', message.paused)
      if (restored) acknowledgeRender()
      return
    }
    if ((message.type === 'snapshot' || message.type === 'delta') && dashboard.apply(message)) acknowledgeRender()
  })
}
