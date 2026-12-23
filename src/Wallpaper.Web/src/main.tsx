import { Component, memo, useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore, type CSSProperties, type ReactNode } from 'react'
import { createRoot } from 'react-dom/client'
import { connectDashboard, dashboard, productChange, reportDashboardReady, reportRenderFailure, type Instrument } from './dashboard'
import { IntradayChart } from './IntradayChart'
import {
  copy, exchangeZone, latencyText, marketName, marketTimeFormat, numberLabel, quoteIsStale, sessionText, statusText,
  timeLabel, transportText, usOpenInBeijing, preMarketView, priceDirection, observedDirection, type Language, type PriceDirection,
} from './presentation'
import './style.css'

function useQuote(symbol: string) {
  const subscribe = useCallback((listener: () => void) => dashboard.subscribeQuote(symbol, listener), [symbol])
  const getQuote = useCallback(() => dashboard.getQuote(symbol), [symbol])
  return useSyncExternalStore(subscribe, getQuote)
}

function useVisibility() {
  return useSyncExternalStore(dashboard.subscribeVisibility, dashboard.getVisibility)
}

function useClock(period: number) {
  const [now, setNow] = useState(Date.now)
  const visibility = useVisibility()
  useEffect(() => {
    if (visibility === 'paused') return
    // Refresh immediately after the desktop becomes visible, even after sleep.
    const refresh = () => setNow(Date.now())
    refresh()
    const timer = window.setInterval(refresh, visibility === 'covered' ? Math.max(15_000, period) : period)
    return () => window.clearInterval(timer)
  }, [period, visibility])
  return now
}

function Status({ language }: { language: Language }) {
  const { code, detail } = useSyncExternalStore(dashboard.subscribeConnection, dashboard.getConnection)
  const words = copy(language)
  return (
    <div className="feed-status" data-status={code}>
      <div className="feed-status-label"><span className="status-dot" />{statusText(code, language)}</div>
      {detail && code !== 'demo' && <div className="feed-detail" title={detail}>{detail}</div>}
      {code === 'demo' && <div className="feed-detail">{words.demoBanner}</div>}
    </div>
  )
}

function ExchangeClock({ instrument, language }: { instrument?: Instrument; language: Language }) {
  const now = useClock(1_000)
  const zone = exchangeZone(instrument?.market)
  if (!zone) return null
  const clock = marketTimeFormat(language, zone).format(now)
  return <p className="market-clock"><span>{marketName(instrument?.market, language)}</span><time>{clock}</time></p>
}

function WatchRow({ symbol, selected, instrument, language, now, visible }: {
  symbol: string; selected: boolean; instrument?: Instrument; language: Language; now: number; visible: boolean
}) {
  const subscribe = useCallback((listener: () => void) => dashboard.subscribeQuote(symbol, listener), [symbol])
  const selectRow = useMemo(() => dashboard.watchSelector(symbol), [symbol])
  const { quote, trend, trendStart } = useSyncExternalStore(subscribe, selectRow)
  const change = productChange(quote)
  const priceElement = useRef<HTMLSpanElement>(null)
  const previousPrice = useRef<number | null>(null)
  const nextHint = useRef(0)
  const price = quote?.price ?? null
  const direction = priceDirection(change?.percent)
  const observed = observedDirection(trendStart ?? trend?.[0], trend?.at(-1), trend?.length ?? 0)
  const words = copy(language)
  const transport = transportText(quote?.transport, language)
  const pre = instrument?.market === 'US' ? preMarketView(quote, now, language) : null

  useEffect(() => {
    const previous = previousPrice.current
    previousPrice.current = visible ? price : null
    const cell = priceElement.current
    if (!visible || !cell || price === null || previous === null || price === previous || performance.now() < nextHint.current) return
    if (window.matchMedia('(prefers-reduced-motion: reduce)').matches) return
    // Two paints per hint instead of animating backgroundColor at monitor refresh rate.
    nextHint.current = performance.now() + 2_000
    cell.style.backgroundColor = `var(--${direction}-glow)`
    const clear = () => cell.style.removeProperty('background-color')
    const timer = window.setTimeout(clear, 160)
    return () => { window.clearTimeout(timer); clear() }
  }, [price, direction, visible])

  return (
    <li className="watch-row" data-selected={selected || undefined} data-has-pre={pre ? true : undefined}>
      <div className="watch-instrument" title={instrument?.name}>
        <strong className="watch-name">{instrument?.name || symbol}</strong>
        <span className="watch-symbol">{instrument?.market && <b className="market-tag">{language === 'zh-CN' ? ({ US: '美', HK: '港' }[instrument.market] ?? instrument.market) : instrument.market}</b>}{symbol}</span>
      </div>
      <MiniTrend values={trend} direction={change ? direction : observed ?? 'neutral'}
        basis={change ? words.lineDaily : observed ? words.lineObserved : words.lineWaiting} language={language} />
      <span className="watch-price" ref={priceElement} data-direction={direction} title={transport}>
        <span>{numberLabel(price, language)}</span>
        <small>{instrument?.currency}</small>
      </span>
      <span className="watch-change-col">
        <span className="watch-change" data-direction={direction} title={copy(language).dayChange}>{change ? `${numberLabel(change.percent, language, true)}%` : 'N/A'}</span>
      </span>
      {pre && <div className="watch-pre">
        <div className="watch-pre-meta">
          <span>{pre.label}</span>
          {pre.time && <><time>{pre.time}</time><span className="pre-source" title={pre.fullSource}>{pre.source}</span></>}
        </div>
        {pre.price && <>
          <span className="watch-pre-price" data-direction={priceDirection(pre.percent)}>{pre.price}</span>
          <span className="watch-pre-change" data-direction={priceDirection(pre.percent)}>{pre.percent == null ? 'N/A' : `${numberLabel(pre.percent, language, true)}%`}</span>
        </>}
      </div>}
    </li>
  )
}

const MiniTrend = memo(function MiniTrend({ values, direction, basis, language }: {
  values?: number[]; direction: PriceDirection; basis: string; language: Language
}) {
  if (!values || values.length < 2) return <span className="mini-empty" title={copy(language).noSeries}>—</span>
  const min = Math.min(...values), max = Math.max(...values)
  const points = values.map((v, i) => `${(2 + 76*i/(values.length-1)).toFixed(1)},${(max === min ? 13 : 23-20*(v-min)/(max-min)).toFixed(1)}`).join(' ')
  return <svg className="mini-trend" viewBox="0 0 80 26" preserveAspectRatio="none" data-direction={direction} role="img" aria-label={`${copy(language).chart} · ${basis}`}>
    <title>{basis}</title>
    <polygon points={`2,26 ${points} 78,26`} fill="currentColor" opacity=".12" />
    <polyline points={points} fill="none" stroke="currentColor" strokeWidth="1.5" vectorEffect="non-scaling-stroke" strokeLinejoin="round" />
  </svg>
})

function Watchlist({ watchlist, primarySymbol, instruments, language }: {
  watchlist: string[]; primarySymbol: string; instruments: Map<string, Instrument>; language: Language
}) {
  const words = copy(language)
  const area = useRef<HTMLUListElement>(null)
  const now = useClock(60_000)
  const desktopVisible = useVisibility() === 'visible'
  const [capacity, setCapacity] = useState(20)
  const [page, setPage] = useState(0)
  useLayoutEffect(() => {
    const list = area.current
    if (!list) return
    const measure = () => {
      const rowHeight = parseFloat(getComputedStyle(list).getPropertyValue('--minimum-row')) || 40
      setCapacity(Math.max(1, Math.floor(list.clientHeight / rowHeight)))
    }
    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(list)
    return () => observer.disconnect()
  }, [watchlist.length])
  const pages = Math.max(1, Math.ceil(watchlist.length/capacity))
  useEffect(() => { setPage(0) }, [pages, watchlist])
  useEffect(() => {
    if (pages <= 1 || !desktopVisible) return
    const timer = window.setInterval(() => setPage(p => (p+1)%pages), 12_000)
    return () => window.clearInterval(timer)
  }, [pages, desktopVisible])
  const start = (page % pages)*capacity
  const visible = watchlist.slice(start, start+capacity)
  const layout = { '--watch-rows': Math.max(1, Math.min(watchlist.length, capacity)) } as CSSProperties
  return (
    <aside className="panel watchlist" aria-label={words.watchlist}>
      <div className="watch-header"><h2>{words.watchlist}</h2><span>{pages > 1 && `${page % pages + 1}/${pages} · `}{watchlist.length} {words.instruments}</span></div>
      <div className="watch-labels" aria-hidden="true"><span>{words.symbol}</span><span>{words.chart}</span><span>{words.last}</span><span>{words.change}</span></div>
      {watchlist.length ? <ul className="watch-rows" ref={area} style={layout}>
        {visible.map(symbol => <WatchRow key={symbol} symbol={symbol} selected={symbol === primarySymbol} instrument={instruments.get(symbol)} language={language} now={now} visible={desktopVisible} />)}
      </ul> : <p className="watch-empty">{words.noWatchlist}</p>}
    </aside>
  )
}

function QuoteHeader({ symbol, instrument, language }: { symbol: string; instrument?: Instrument; language: Language }) {
  const quote = useQuote(symbol)
  const change = productChange(quote)
  const words = copy(language)
  const market = marketName(instrument?.market, language)
  const session = sessionText(quote?.session, language)
  const now = useClock(20_000)
  const pre = instrument?.market === 'US' ? preMarketView(quote, now, language) : null
  const transport = transportText(quote?.transport, language)
  const latency = latencyText(quote, language)

  return (
    <div className="instrument-header">
      <div className="instrument-topline">
        <div className="instrument-identity">
          <h1>{symbol || words.waiting}</h1>
          {instrument?.name && instrument.name !== symbol && <span className="instrument-name">{instrument.name}</span>}
        </div>
        {market && <span className="instrument-market">{market}</span>}
      </div>
      <div className="instrument-quote">
        <div className="price-primary">
          <span className={quote?.price != null ? '' : 'missing-price'} data-direction={priceDirection(change?.percent)}>{numberLabel(quote?.price, language)}</span>
          <small>{instrument?.currency}</small>
        </div>
        <div className="day-change" data-direction={priceDirection(change?.percent)}>
          <div>{change ? `${numberLabel(change.amount, language, true)}  (${numberLabel(change.percent, language, true)}%)` : 'N/A'}</div>
          <span>{words.dayChange}</span>
        </div>
      </div>
      {pre && <div className="primary-pre">
        <span>{pre.label}</span>
        {pre.price && <>
          <strong data-direction={priceDirection(pre.percent)}>{pre.price} {instrument?.currency}</strong>
          <span data-direction={priceDirection(pre.percent)}>{pre.percent == null ? 'N/A' : `${numberLabel(pre.percent, language, true)}%`}</span>
          <time>{pre.time}</time><span title={pre.fullSource}>{pre.source}</span>
        </>}
      </div>}
      <div className="instrument-status">
        {quote?.price == null ? <span>{words.noQuote}</span> : <><span className="session"><span className="status-dot" />{session}</span>
          {transport && <span>{quote?.source && <>{quote.source} · </>}{transport}</span>}
          {latency && <span>{latency}</span>}
          {quoteIsStale(quote, now) && <span className="stale-warning">{words.lateUpdate}</span>}
        </>}
      </div>
    </div>
  )
}

function QuoteFacts({ symbol, instrument, language }: { symbol: string; instrument?: Instrument; language: Language }) {
  const quote = useQuote(symbol)
  const words = copy(language)
  const market = timeLabel(quote?.marketTime, language, exchangeZone(instrument?.market))
  const received = timeLabel(quote?.receivedAt, language)

  return (
    <dl className="quote-facts">
      <div><dt>{words.previousClose}</dt><dd>{numberLabel(quote?.previousClose, language)}</dd></div>
      <div><dt>{words.volume}</dt><dd>{numberLabel(quote?.volume, language, false, false)}</dd></div>
      <div><dt>{market ? words.marketTime : words.received}</dt><dd>{market ?? received ?? 'N/A'}</dd></div>
      <UsOpen language={language} />
    </dl>
  )
}

const UsOpen = memo(function UsOpen({ language }: { language: Language }) {
  const now = useClock(60_000)
  const zh = language === 'zh-CN'
  return <div className="us-open" title={zh ? '美股交易日常规开盘，节假日休市' : 'Regular open on U.S. equity trading days'}>
    <dt>{zh ? '美股常规开盘' : 'U.S. regular open'}</dt>
    <dd><span>09:30 <small>{zh ? '纽约' : 'New York'}</small></span><span>{usOpenInBeijing(now)} <small>{zh ? '北京' : 'Beijing'}</small></span></dd>
  </div>
})

function App() {
  const { settings, instruments } = useSyncExternalStore(dashboard.subscribeMetadata, dashboard.getMetadata)
  const { language, watchlist, primarySymbol } = settings
  const words = copy(language)
  const primary = instruments.get(primarySymbol)
  const iconSpace = Number.isFinite(settings.iconSpace) ? Math.min(30, Math.max(0, settings.iconSpace)) : 14
  const inset = { '--icon-space': `${iconSpace}vw`, '--icon-portrait-space': `${iconSpace * 0.62}vw` } as CSSProperties

  useEffect(() => { document.documentElement.lang = language }, [language])
  useLayoutEffect(() => {
    // Native windows remain hidden until this commit. Animation frames can be paused at that point.
    queueMicrotask(reportDashboardReady)
  }, [])

  return (
    <main className="wallpaper" data-theme={settings.theme} data-palette={settings.palette} style={inset}>
      <div className="terminal">
        <header className="masthead">
          <div className="brand"><span className="brand-icon" aria-hidden="true"><i /><i /><i /></span><span>Stock Live Wallpaper</span></div>
          <div className="header-right"><ExchangeClock instrument={primary} language={language} /><Status language={language} /></div>
        </header>
        <div className="terminal-content">
          <section className="panel primary-panel">
            <QuoteHeader symbol={primarySymbol} instrument={primary} language={language} />
            <IntradayChart market={primary?.market} currency={primary?.currency} language={language} symbol={primarySymbol} palette={settings.palette} />
            <QuoteFacts symbol={primarySymbol} instrument={primary} language={language} />
          </section>
          {settings.theme !== 'minimal' && <Watchlist watchlist={watchlist} primarySymbol={primarySymbol} instruments={instruments} language={language} />}
        </div>
        <footer className="terminal-footer">
          <span>{words.noIndex}</span>
          <a href="https://www.tradingview.com/" target="_blank" rel="noreferrer" className="attribution">TradingView Lightweight Charts™ · © 2025 TradingView, Inc.</a>
        </footer>
      </div>
    </main>
  )
}

class DashboardErrorBoundary extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false }

  static getDerivedStateFromError() {
    return { failed: true }
  }

  componentDidCatch() {
    reportRenderFailure()
  }

  render() {
    if (!this.state.failed) return this.props.children
    const english = dashboard.getMetadata().settings.language === 'en-US'
    return (
      <main className="render-failure" role="alert">
        <h1>{english ? 'Wallpaper rendering failed' : '壁纸渲染出现问题'}</h1>
        <p>{english ? 'You can reopen the preview from Settings.' : '可在设置中重新打开预览。'}</p>
      </main>
    )
  }
}

const container = document.getElementById('root')
if (container !== null) {
  connectDashboard()
  createRoot(container).render(<DashboardErrorBoundary><App /></DashboardErrorBoundary>)
}
