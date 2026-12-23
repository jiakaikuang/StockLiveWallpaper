import { AreaSeries, ColorType, CrosshairMode, LineStyle, createChart, type ISeriesApi, type Time, type UTCTimestamp } from 'lightweight-charts'
import { useCallback, useLayoutEffect, useRef, useState, useSyncExternalStore } from 'react'
import { dashboard, productChange, type Point, type Settings } from './dashboard'
import { copy, exchangeZone, observedDirection, priceDirection, type Language, type PriceDirection } from './presentation'

const toChartPoint = ({ time, price }: Point) => ({ time: time as UTCTimestamp, value: price })

export function IntradayChart({ market, currency, language, symbol, palette }: {
  market?: string; currency?: string | null; language: Language; symbol: string; palette: Settings['palette']
}) {
  const graph = useRef<HTMLDivElement>(null)
  const area = useRef<ISeriesApi<'Area'> | null>(null)
  const [availablePoints, setAvailablePoints] = useState(0)
  const [observed, setObserved] = useState<PriceDirection | null>(null)
  const words = copy(language)
  const subscribe = useCallback((notify: () => void) => dashboard.subscribeQuote(symbol, notify), [symbol])
  const getDirection = useCallback(() => {
    const change = productChange(dashboard.getQuote(symbol))
    return change ? priceDirection(change.percent) : null
  }, [symbol])
  const daily = useSyncExternalStore(subscribe, getDirection)
  const direction = daily ?? observed ?? 'neutral'
  const basis = daily ? words.lineDaily : observed ? words.lineObserved : words.lineWaiting

  useLayoutEffect(() => {
    if (graph.current === null) return
    const css = getComputedStyle(graph.current)
    const grid = { color: css.getPropertyValue('--chart-grid').trim(), style: LineStyle.SparseDotted }
    const axis = css.getPropertyValue('--chart-axis').trim()
    const time = new Intl.DateTimeFormat(language, {
      hour: '2-digit', minute: '2-digit', timeZone: exchangeZone(market), hourCycle: 'h23',
    })
    const chart = createChart(graph.current, {
      autoSize: true,
      layout: {
        background: { type: ColorType.Solid, color: 'transparent' },
        textColor: css.getPropertyValue('--chart-text').trim(), fontFamily: 'Segoe UI, Microsoft YaHei UI, sans-serif', fontSize: 12,
        attributionLogo: false,
      },
      grid: { vertLines: grid, horzLines: grid },
      crosshair: { mode: CrosshairMode.Hidden },
      handleScroll: false,
      handleScale: false,
      rightPriceScale: { borderColor: axis, scaleMargins: { top: 0.16, bottom: 0.10 } },
      timeScale: {
        borderColor: axis, timeVisible: true, secondsVisible: false, rightOffset: 3,
        tickMarkFormatter: (value: Time) => typeof value === 'number' ? time.format(value * 1000) : null,
      },
      localization: { locale: language },
    })
    const line = chart.addSeries(AreaSeries, {
      lineWidth: 2, priceLineStyle: LineStyle.Dotted, lastValueVisible: true,
      pointMarkersVisible: false, crosshairMarkerVisible: false,
    })
    area.current = line
    let previousCount = 0
    let fittedCount = 0
    const replace = (points: Point[]) => {
      line.setData(points.map(toChartPoint))
      line.applyOptions({ pointMarkersVisible: points.length === 1, priceLineVisible: points.length > 1 })
      chart.timeScale().fitContent()
      previousCount = fittedCount = points.length
      setObserved(observedDirection(points[0]?.price, points.at(-1)?.price, points.length))
      setAvailablePoints(Math.min(points.length, 2))
    }
    replace(dashboard.getPoints())
    const unsubscribe = dashboard.subscribeChart(change => {
      if (change.type === 'replace') {
        replace(change.points)
        return
      }
      const series = dashboard.getPoints()
      const count = series.length
      setObserved(observedDirection(series[0]?.price, series.at(-1)?.price, count))
      for (const point of change.points) line.update(toChartPoint(point))
      if (Math.min(previousCount, 2) !== Math.min(count, 2)) {
        line.applyOptions({ pointMarkersVisible: count === 1, priceLineVisible: count > 1 })
        setAvailablePoints(Math.min(count, 2))
      }
      if (count !== previousCount && (count <= 2 || count >= fittedCount * 1.15)) {
        chart.timeScale().fitContent()
        fittedCount = count
      }
      previousCount = count
    })
    return () => {
      unsubscribe()
      area.current = null
      chart.remove()
    }
  }, [language, market])

  useLayoutEffect(() => {
    if (!graph.current || !area.current) return
    const variable = direction === 'neutral' ? '--chart-neutral' : `--${direction}`
    const color = getComputedStyle(graph.current).getPropertyValue(variable).trim()
    area.current.applyOptions({
      lineColor: color, priceLineColor: color + 'aa',
      topColor: color + (direction === 'neutral' ? '10' : '20'), bottomColor: color + '00',
    })
  }, [direction, palette, language, market])

  return (
    <>
      <div className="chart-heading"><h2>{words.chart}</h2><span>{basis}{currency && ` · ${currency}`}</span></div>
      <div className={`plot ${availablePoints ? '' : 'plot-empty'}`}>
        <div className="plot-canvas" role="img" aria-label={words.chart} ref={graph} />
        {availablePoints < 2 && <p className="plot-message">{availablePoints === 0 ? words.noSeries : words.onePoint}</p>}
      </div>
    </>
  )
}
