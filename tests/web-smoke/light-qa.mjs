import assert from 'node:assert/strict'
import { mkdir, writeFile } from 'node:fs/promises'
import { join, resolve, sep } from 'node:path'
import { chromium } from 'playwright-core'

const dist = resolve(process.argv[2] || join(import.meta.dirname, '../../src/Wallpaper.Web/dist'))
const out = resolve(import.meta.dirname, '../../artifacts/light-qa')
await mkdir(out, { recursive: true })
const cases = [
  ['china', 1920, 1080], ['international', 1366, 768], ['china', 1080, 1920],
  ['china', 480, 330], ['international', 1920, 1080, 'minimal'],
]
const red = { line: '#f23645', text: '#cc2f3c' }
const green = { line: '#089981', text: '#06806b' }
const neutral = { line: '#707781' }
const now = '2026-12-08T18:15:00Z'
const symbols = ['DEMO.A', 'DEMO.B', 'DEMO.C', 'DEMO.D']
const names = ['上涨样本', '下跌样本', '缺昨收样本', '持平样本']
const instruments = symbols.map((symbol, i) => ({ symbol, name: names[i], market: 'US', currency: 'USD' }))
const quote = (symbol, price, previousClose) => ({
  symbol, price, previousClose, volume: null, session: 'regular', transport: 'demo', source: '演示',
  receivedAt: now, marketTime: now, latency: 'unknown',
  preMarket: { price: 98, previousClose: 100, asOf: '2026-12-08T13:45:00Z', source: '演示' },
})
const quotes = [104, 96, 102, 100].map((price, i) => quote(symbols[i], price, i === 2 ? null : 100))
const start = Date.parse(now) / 1000 - 4200
const series = Array.from({ length: 61 }, (_, i) => ({
  time: start + i * 60,
  price: i === 60 ? 104 : 100 + i * .068 + Math.sin(i * 1.25) * .46 + Math.sin(i * .24),
}))
const trends = Object.fromEntries(quotes.map(q => [q.symbol, [100, 99, 101, 100, 103, q.price]]))

// Check actual plotted pixels separately from the price-axis labels and computed text styles.
function readColors(hex) {
  const expected = hex.slice(1).match(/../g).map(s => parseInt(s, 16))
  const chart = document.querySelector('.plot-canvas')
  const canvases = [...chart.querySelectorAll('canvas')]
  let pixels = 0
  for (const c of canvases) {
    if (c.clientWidth < chart.clientWidth / 2 || c.clientHeight < chart.clientHeight / 2 || !c.width || !c.height) continue
    const { data } = c.getContext('2d').getImageData(0, 0, c.width, c.height)
    for (let i = 0; i < data.length; i += 4) {
      if (data[i + 3] > 248 && expected.every((n, ch) => Math.abs(n - data[i + ch]) <= 1)) pixels++
    }
  }
  const color = (el, field = 'color') => '#' + getComputedStyle(el)[field].match(/\d+/g)
    .slice(0, 3).map(n => Number(n).toString(16).padStart(2, '0')).join('')
  const style = s => color(document.querySelector(s))
  return {
    pixels, heading: document.querySelector('.chart-heading').textContent,
    main: style('.price-primary > span'), day: style('.day-change'), pre: style('.primary-pre strong'),
    rows: [...document.querySelectorAll('.watch-row')].map(row => ({
      mini: color(row.querySelector('.mini-trend')), price: color(row.querySelector('.watch-price')),
      text: row.querySelector('.watch-change').textContent, day: color(row.querySelector('.watch-change')),
      pre: color(row.querySelector('.watch-pre-change')), prePrice: color(row.querySelector('.watch-pre-price')),
    })),
    panels: [...document.querySelectorAll('.panel')].map(p => color(p, 'backgroundColor')),
    fits: [...document.querySelectorAll('.panel,.plot,.terminal-footer')].every(el => {
      const r = el.getBoundingClientRect()
      return r.left >= -.5 && r.top >= -.5 && r.right <= innerWidth + .5 && r.bottom <= innerHeight + .5 && r.height > 0
    }),
    reused: window.before?.every(c => canvases.includes(c)) ?? true,
  }
}

const results = []
const browser = await chromium.launch({ channel: 'msedge', headless: true })
try {
  for (const [palette, width, height, theme = 'terminal'] of cases) {
    const id = [theme, palette, width, height].join('-')
    const [up, down] = palette === 'china' ? [red, green] : [green, red]
    const page = await browser.newPage({ viewport: { width, height }, reducedMotion: 'reduce' })
    const errors = []
    page.on('pageerror', e => errors.push(e.message))
    await page.clock.setFixedTime(new Date(now))
    await page.route('**/*', async route => {
      const url = new URL(route.request().url())
      const file = resolve(dist, url.pathname === '/' ? 'index.html' : '.' + url.pathname)
      if (url.origin !== 'http://wallpaper.test' || !file.startsWith(dist + sep)) return route.abort()
      await route.fulfill({ path: file }).catch(() => route.abort())
    })
    await page.addInitScript(() => {
      const events = new EventTarget()
      window.chrome.webview = { addEventListener: events.addEventListener.bind(events), postMessage(m) {
        if (m.type === 'ready') window.ready = true
        if (m.type === 'rendered') window.ack = m.sequence
        if (m.type === 'render-failed') throw Error('Render failure')
      } }
      window.push = data => events.dispatchEvent(new MessageEvent('message', { data }))
    })
    await page.goto('http://wallpaper.test/')
    await page.waitForFunction(() => window.ready, null, { timeout: 5000 })
    let sequence = 0
    async function send(message, expected, day, basis, text = expected.text) {
      await page.evaluate(m => window.push(m), { ...message, sequence: ++sequence })
      await page.waitForFunction(n => window.ack === n, sequence, { timeout: 5000 })
      await page.evaluate(() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done))))
      const state = await page.evaluate(readColors, expected.line)
      const label = id + ' frame ' + sequence
      assert.ok(state.pixels > 3 && state.reused && state.fits, label + JSON.stringify(state))
      assert.match(state.heading, basis, label)
      assert.deepEqual(state.panels, theme === 'terminal' ? ['#ffffff', '#ffffff'] : ['#ffffff'], label)
      assert.equal(state.pre, down.text, label)
      const row = state.rows[0]
      if (theme === 'terminal') {
        assert.equal(row.mini, expected.line, label)
        assert.equal(row.text, day, label)
        for (const r of state.rows) assert.deepEqual([r.pre, r.prePrice], [down.text, down.text], label)
      } else assert.equal(state.rows.length, 0, label)
      const numbers = [state.main, state.day, ...(row ? [row.price, row.day] : [])]
      for (const value of numbers) {
        if (day === 'N/A' || !text) assert.ok(![up.text, down.text].includes(value), label)
        else assert.equal(value, text, label)
      }
      results.push({ id, sequence, expected: expected.line, ...state })
      return state
    }
    const settings = { theme, palette, language: 'zh-CN', watchlist: symbols, primarySymbol: symbols[0], iconSpace: 7 }
    const initial = await send({ type: 'snapshot', settings, connection: { code: 'demo', detail: '' },
      instruments, quotes, series, trends }, up, '+4.00%', /相对昨收/)
    assert.match(await page.locator('.feed-status').innerText(), /模拟行情/)
    const lines = [up.line, down.line, up.line, neutral.line]
    for (const [i, row] of initial.rows.entries()) assert.equal(row.mini, lines[i], id + ' mini ' + i)
    await page.screenshot({ path: join(out, id + '-demo.png') })
    if (theme === 'terminal' && height > 600 && width > height) {
      await page.evaluate(() => { window.before = [...document.querySelectorAll('.plot-canvas canvas')] })
      for (const [price, close, expected, day] of [
        [96, 100, down, '-4.00%'], [102, null, up, 'N/A'], [100, null, neutral, 'N/A'],
        [98, null, down, 'N/A'], [102, 102, neutral, '0.00%'], [104, 110, down, '-5.45%'],
      ]) {
        await send({ type: 'delta', quotes: [quote(symbols[0], price, close)],
          points: [{ price, time: start + (60 + sequence) * 60 }],
          trends: { [symbols[0]]: [104, price] }, trendStarts: { [symbols[0]]: 100 },
        }, expected, day, close == null ? /相对分时首点/ : /相对昨收/)
      }
    }
    assert.deepEqual(errors, [], id)
    console.log(id, sequence, 'frames passed')
    await page.close()
  }
  await writeFile(join(out, 'results.json'), JSON.stringify({ fixture: 'simulated', edge: browser.version(), results }, null, 2))
  console.log('Passed', results.length, 'light theme frames')
} finally { await browser.close() }
