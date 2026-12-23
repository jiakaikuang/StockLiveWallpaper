import { performance } from 'node:perf_hooks';
import { writeFile } from 'node:fs/promises';
import { setTimeout as wait } from 'node:timers/promises';
import WebSocket from 'ws';

const restBase = 'https://api.gateio.ws/api/v4';
const socketUrl = 'wss://api.gateio.ws/ws/crossex/public';
const targets = ['NVDA', 'INTC', 'AMD', 'AAPL', '1810.HK', '9866.HK', '0700.HK', 'SPY'];
const channels = ['ticker', 'market_list', ...['1m', '5m', '15m', '30m', '1h', '4h', '1d'].map(interval => `kline_${interval}`)];
const seconds = Number(process.argv[2] ?? 45);
if (!Number.isInteger(seconds) || seconds < 5 || seconds > 300) throw Error('Specify a sampling duration between 5 and 300 seconds.');

const evidence = { start: new Date().toISOString(), seconds, node: process.version, rest: [], catalog: {}, mapping: [], websocket: {} };
let nextStockRequestAt = 0;

async function get(path, query = {}) {
  const uri = new URL(restBase + path);
  uri.search = new URLSearchParams(query);
  if (path.startsWith('/stock/')) {
    const now = performance.now();
    const startAt = Math.max(now, nextStockRequestAt);
    nextStockRequestAt = startAt + 250;
    if (startAt > now) await wait(startAt - now);
  }
  const start = performance.now();
  const record = { request: uri.pathname + uri.search };
  evidence.rest.push(record);
  try {
    const response = await fetch(uri, { headers: { Accept: 'application/json' }, signal: AbortSignal.timeout(20_000) });
    record.http = response.status;
    record.durationMs = Math.round(performance.now() - start);
    record.headers = Object.fromEntries([...response.headers].filter(([name]) => /retry-after|ratelimit|^date$/.test(name)));
    const body = await response.json();
    if (!response.ok) record.error = { label: body.label, message: body.message };
    return response.ok ? body : null;
  } catch (error) {
    record.error = `${error.message}${error.cause ? ` / ${error.cause.code ?? error.cause.message}` : ''}`;
    return null;
  }
}

function displaySymbol(market, code) {
  if (market === 'US') return code.toUpperCase();
  return `${market === 'HK' ? code.replace(/^0+(?=\d)/, '').padStart(4, '0') : code}.${market}`;
}

async function stockCatalog(market) {
  const rows = [];
  let totalPages = 1;
  for (let page = 1; page <= totalPages && page <= 30; page++) {
    const body = await get('/stock/symbols', { exchange: market.toLowerCase(), page_size: '500', page: String(page) });
    if (!Array.isArray(body?.data?.list)) break;
    rows.push(...body.data.list);
    totalPages = body.data.total_page;
  }
  evidence.catalog[market] = { pages: totalPages, count: rows.length, types: tally(rows.map(row => row.asset_type)), currencies: [...new Set(rows.map(row => row.quote_currency))] };
  return rows;
}

function tally(values) {
  const counts = {};
  for (const value of values) counts[value] = (counts[value] ?? 0) + 1;
  return counts;
}

function timestamp(value) {
  const ms = Number(value);
  return Number.isFinite(ms) && ms > 0 && ms < 8.64e15 ? new Date(ms).toISOString() : null;
}

async function sample(symbols) {
  const record = evidence.websocket;
  record.symbols = symbols;
  record.channels = channels;
  record.ack = {};
  record.updates = {};
  record.pongMs = [];
  record.textPongMs = [];
  record.errors = [];
  if (symbols.length === 0) {
    record.skipped = 'No tradable, REST-confirmed stock or ETF mapping was available.';
    return;
  }
  const reportStart = performance.now();
  let lastPing = 0;
  let textPingAt = 0;
  let timer;
  let pinger;
  await new Promise(resolve => {
    const client = new WebSocket(socketUrl, { handshakeTimeout: 15_000, maxPayload: 1_048_576 });
    const send = (channel, payload) => client.send(JSON.stringify({ time: Math.floor(Date.now() / 1000), event: 'subscribe', channel, payload }));
    const ping = () => {
      if (client.readyState !== WebSocket.OPEN) return;
      lastPing = performance.now();
      client.ping();
    };
    client.on('open', () => {
      record.handshakeMs = Math.round(performance.now() - reportStart);
      record.openedAt = new Date().toISOString();
      for (const channel of channels) send(channel, symbols);
      send('ticker', []);
      ping();
      textPingAt = performance.now();
      client.send('ping');
      pinger = setInterval(ping, 20_000);
      timer = setTimeout(() => client.close(1000, 'probe complete'), seconds * 1000);
    });
    client.on('unexpected-response', (_request, response) => {
      record.errors.push({ http: response.statusCode });
      response.resume();
      client.terminate();
    });
    client.on('pong', () => record.pongMs.push(Math.round(performance.now() - lastPing)));
    client.on('error', error => record.errors.push(error.message));
    client.on('close', (code) => {
      clearTimeout(timer);
      clearInterval(pinger);
      record.closeCode = code;
      record.finishedAt = new Date().toISOString();
      resolve();
    });
    client.on('message', (bytes, binary) => {
      if (binary) return;
      const text = bytes.toString();
      if (text === 'pong') {
        record.textPongMs.push(Math.round(performance.now() - textPingAt));
        return;
      }
      let message;
      try { message = JSON.parse(text); } catch { return; }
      const { channel, event, result, error, payload } = message;
      if (event === 'subscribe') {
        if (result?.status === 'success') record.ack[channel] = payload;
        else record.errors.push({ channel, ...error });
      }
      if (event !== 'update' || !result || !channels.includes(channel)) return;
      const symbol = result.s ?? result.symbol;
      if (!symbols.includes(symbol)) return;
      const now = Date.now();
      const [seenAt, receivedAt] = [performance.now(), new Date(now).toISOString()];
      const summaries = record.updates[channel] ??= {};
      const update = summaries[symbol] ??= {
        count: 0, changed: 0, validPrices: 0, firstReceiveAt: receivedAt, keys: [], gapsMs: [], marketAgeMs: [], serverAgeMs: [], fieldPresence: {},
      };
      const price = result.lp ?? result.last_price ?? result.c;
      if (Number(price) > 0) update.validPrices++;
      if (update.count > 0 && price !== update.previousPrice) update.changed++;
      if (update.previousReceive !== undefined) update.gapsMs.push(Math.round(seenAt - update.previousReceive));
      update.count++;
      update.lastReceiveAt = receivedAt;
      update.previousReceive = seenAt;
      update.previousPrice = price;
      update.keys = [...new Set([...update.keys, ...Object.keys(result)])].sort();
      for (const name of ['bp', 'bs', 'ap', 'as', 'v', 'q']) {
        const value = result[name];
        if (value === undefined) continue;
        const kind = value === null || value === '' ? 'missing' : Number(value) === 0 ? 'zero' : 'populated';
        const counts = update.fieldPresence[name] ??= {};
        counts[kind] = (counts[kind] ?? 0) + 1;
      }
      if (timestamp(result.ts)) {
        update.lastMarketAt = timestamp(result.ts);
        update.marketAgeMs.push(now - Number(result.ts));
      }
      if (timestamp(message.time_ms)) {
        update.lastServerAt = timestamp(message.time_ms);
        update.serverAgeMs.push(now - Number(message.time_ms));
      }
      if (timestamp(result.t)) {
        update.lastCandleStart = timestamp(result.t);
        update.lastCandleEnd = timestamp(result.T);
        update.candleStarts = [...new Set([...(update.candleStarts ?? []), update.lastCandleStart])];
      }
    });
  });
  for (const channel of Object.values(record.updates)) {
    for (const data of Object.values(channel)) {
      delete data.previousReceive;
      delete data.previousPrice;
      for (const field of ['gapsMs', 'marketAgeMs', 'serverAgeMs']) {
        const sorted = data[field].sort((a, b) => a - b);
        data[field] = sorted.length ? { min: sorted[0], median: sorted[Math.floor(sorted.length / 2)], max: sorted.at(-1) } : null;
      }
    }
  }
}

const rulesPromise = get('/crossex/rule/symbols');
const authProbe = get('/crossex/market/tickers');
const rows = [];
for (const group of [['US', 'HK'], ['JP', 'KR']]) {
  for (const result of await Promise.all(group.map(stockCatalog))) rows.push(...result);
}
const rules = await rulesPromise;
await authProbe;
const stocks = (Array.isArray(rules) ? rules : []).filter(rule => ['STOCK', 'ETF'].includes(rule.business_type) && ['US', 'HK', 'JP', 'KR'].includes(rule.exchange_type));
evidence.ruleCounts = tally(stocks.map(rule => `${rule.exchange_type} ${rule.business_type}`));
for (const target of targets) {
  const stock = rows.find(row => typeof row.exchange === 'string' && typeof row.symbol === 'string' && displaySymbol(row.exchange.toUpperCase(), row.symbol) === target);
  const rule = stocks.find(row => typeof row.symbol === 'string' && row.symbol.split('_').length === 4 && displaySymbol(row.exchange_type, row.symbol.split('_')[2]) === target && row.business_type === stock?.asset_type);
  evidence.mapping.push({ target, stock: stock?.symbol ?? null, currency: stock?.quote_currency ?? null, type: stock?.asset_type ?? null, tradeStatus: stock?.trade_status ?? null, tradeMode: stock?.trade_mode ?? null, rule: rule?.symbol ?? null, ruleState: rule?.state ?? null });
}
const confirmedSymbols = evidence.mapping.filter(row => row.rule && row.ruleState === 'live').map(row => row.rule);
const details = [];
for (const exchange of ['US', 'HK']) {
  const symbols = evidence.mapping.filter(row => row.stock && (exchange === 'HK') === row.target.endsWith('.HK')).map(row => row.stock);
  if (symbols.length) details.push(get('/stock/symbols/detail', { exchange: exchange.toLowerCase(), symbols: symbols.join(','), page_size: '30' }));
}
const [, results] = await Promise.all([sample(confirmedSymbols), Promise.all(details)]);
evidence.detail = results.flatMap(body => (body?.data?.list ?? []).map(row => ({ symbol: row.symbol, keys: Object.keys(row).sort(), tradeStatus: row.trade_status, quoteCurrency: row.quote_currency })));
evidence.end = new Date().toISOString();
const output = JSON.stringify(evidence, null, 2) + '\n';
if (process.argv[3]) await writeFile(process.argv[3], output);
else console.log(output);
console.error(`Gate probe complete, ${confirmedSymbols.length} mapped securities, ${Object.keys(evidence.websocket.updates ?? {}).length} channels with updates.`);
