namespace Wallpaper.Core;

public sealed record ChartPoint(long Time, decimal Price);
public sealed record CachedSeries(string Symbol, ChartPoint[] Points);
public sealed record MarketCache(Instrument[] Instruments, Quote[] Quotes, CachedSeries[] Series,
    IReadOnlyDictionary<string, PreMarketQuote>? PreMarketHistory = null);
public sealed record CachedSeriesChanges(string Symbol, ChartPoint[] Points, long? KeepFrom);
public sealed record MarketCacheChanges(Instrument[]? Instruments, Quote[] Quotes, CachedSeriesChanges[] Series);
public sealed record BrowserSnapshot(string Type, long Sequence, WallpaperSettings Settings, ConnectionEvent Connection,
    Instrument[] Instruments, Quote[] Quotes, ChartPoint[] Series, Dictionary<string, decimal[]>? Trends = null,
    Dictionary<string, decimal>? TrendStarts = null);
public sealed record BrowserDelta(string Type, long Sequence, ConnectionEvent? Connection, Quote[] Quotes, ChartPoint[] Points,
    Dictionary<string, decimal[]>? Trends = null, Dictionary<string, decimal>? TrendStarts = null);

public sealed class MarketState(TimeProvider? time = null)
{
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    private static readonly TimeZoneInfo HongKong = TimeZoneInfo.FindSystemTimeZoneById("Asia/Hong_Kong");
    internal static readonly TimeSpan MaximumFutureOffset = TimeSpan.FromSeconds(30);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly Dictionary<string, Quote> _quotes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _sessions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usCatalog = new(StringComparer.Ordinal);
    // Retain observed US pre-market quotes if a user removes a symbol and later adds it again.
    private readonly Dictionary<string, PreMarketQuote> _gatePreMarket = new(StringComparer.Ordinal);
    // Minute histories usually append or replace their last value. Indexed access also
    // keeps the first-price lookup and the last 40 points independent of history size.
    private const int HistoryLimit = 480;
    private const int TrendLength = 40;
    private readonly Dictionary<string, SortedList<long, ChartPoint>> _series = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Quote> _changedQuotes = new(StringComparer.Ordinal);
    private readonly SortedList<long, ChartPoint> _changedPoints = [];
    private readonly HashSet<string> _changedTrends = [];
    private Instrument[] _instruments = [];
    private WallpaperSettings _settings = new();
    private HashSet<string> _watchlist = [];
    private ConnectionEvent _connection = new("connecting", "");
    private long _generation;
    private long _sequence;
    private readonly Dictionary<string, Quote> _dirtyQuotes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingSeries> _dirtySeries = new(StringComparer.Ordinal);
    private Instrument[]? _dirtyCatalog;
    private MarketCache? _gateCacheWhileInDemo;
    private bool _snapshotNeeded = true;
    private bool _renderingSuspended;
    private bool _connectionChanged;

    public ConnectionEvent Connection
    {
        get { lock (_gate) return _connection; }
    }

    public Instrument[] GetCatalog()
    {
        lock (_gate)
            return _instruments.ToArray();
    }

    public long Begin(WallpaperSettings settings, MarketCache? cache)
    {
        lock (_gate)
        {
            var wasGate = _settings.Provider == "gate";
            SetSettings(settings);
            _generation++;
            _connection = new("connecting", "");
            _sessions.Clear();
            if (settings.Provider != "gate")
            {
                if (wasGate && (_instruments.Length != 0 || _quotes.Count != 0 || _series.Count != 0))
                    _gateCacheWhileInDemo = new MarketCache(_instruments, _quotes.Values.ToArray(),
                        _series.Select(x => new CachedSeries(x.Key, x.Value.Values.ToArray())).ToArray());
                else if (cache is not null)
                    _gateCacheWhileInDemo = cache;
                ClearMarketData();
            }
            else if (!wasGate || cache is not null)
            {
                ClearMarketData();
                var restored = cache ?? _gateCacheWhileInDemo;
                _gateCacheWhileInDemo = null;
                if (restored is not null)
                {
                    SetCatalog(restored.Instruments);
                    var now = _time.GetUtcNow();
                    if (restored.PreMarketHistory is { } history)
                        foreach (var (symbol, observation) in history)
                            RememberPreMarket(symbol, observation, now);
                    foreach (var quote in restored.Quotes.Where(q => _watchlist.Contains(q.Symbol) && CanRestore(q, now)))
                    {
                        if (quote.PreMarket is { } saved) RememberPreMarket(quote.Symbol, saved, quote.ReceivedAt);
                        // Legacy Session is display metadata and could have changed after the price arrived.
                        _quotes[quote.Symbol] = quote with
                        {
                            Transport = "cache", Session = null, PreMarket = _gatePreMarket.GetValueOrDefault(quote.Symbol)
                        };
                    }
                    var latestAllowedMinute = now.ToUnixTimeSeconds() + (long)MaximumFutureOffset.TotalSeconds;
                    foreach (var series in restored.Series.Where(s => _watchlist.Contains(s.Symbol)))
                    {
                        var quoteMinute = QuoteMinute(_quotes.GetValueOrDefault(series.Symbol));
                        foreach (var point in series.Points)
                        {
                            if (point.Price > 0 && point.Time > 0 && point.Time <= latestAllowedMinute &&
                                (quoteMinute is null || point.Time < quoteMinute))
                                AddPoint(series.Symbol, point, persist: false);
                        }
                    }
                    foreach (var quote in _quotes.Values)
                        if (QuoteMinute(quote) is { } minute)
                            AddPoint(quote.Symbol, new ChartPoint(minute, quote.Price), persist: false);
                }
            }
            else
            {
                var now = _time.GetUtcNow();
                foreach (var symbol in _quotes.Keys.ToArray())
                {
                    var quote = _quotes[symbol];
                    if (!_watchlist.Contains(symbol) || !CanRestore(quote, now)) _quotes.Remove(symbol);
                    else _quotes[symbol] = quote with { Transport = "cache", Session = null };
                }
                foreach (var symbol in _series.Keys.Where(symbol => !_watchlist.Contains(symbol)).ToArray())
                    _series.Remove(symbol);
            }
            return _generation;
        }
    }

    private void ClearMarketData()
    {
        _quotes.Clear();
        _series.Clear();
        SetCatalog([]);
    }

    private void SetCatalog(Instrument[] instruments)
    {
        _instruments = instruments;
        _usCatalog.Clear();
        foreach (var instrument in instruments)
            if (instrument.Market == "US" && instrument.Currency == "USD")
                _usCatalog.Add(instrument.Symbol);
    }

    public void SetSettings(WallpaperSettings settings)
    {
        lock (_gate)
        {
            _settings = settings;
            if (!_watchlist.SetEquals(settings.Watchlist))
                _watchlist = settings.Watchlist.ToHashSet(StringComparer.Ordinal);
            RequireSnapshot();
        }
    }

    public void SetRenderingSuspended(bool suspended)
    {
        lock (_gate)
        {
            if (_renderingSuspended == suspended) return;
            _renderingSuspended = suspended;
            // Keep ingesting market events and writing the independent cache. No
            // browser delta can be useful until the first full frame on resume.
            if (suspended) RequireSnapshot();
        }
    }

    public void StopUpdates()
    {
        lock (_gate) _generation++;
    }

    public void Apply(long generation, MarketEvent marketEvent)
    {
        lock (_gate)
        {
            if (generation != _generation)
                return;

            switch (marketEvent)
            {
                case ConnectionEvent connection when connection != _connection:
                    _connection = connection;
                    _connectionChanged = !_snapshotNeeded;
                    break;
                case CatalogEvent catalog when !_instruments.SequenceEqual(catalog.Instruments):
                    SetCatalog(catalog.Instruments.ToArray());
                    RequireSnapshot();
                    if (_settings.Provider == "gate")
                        _dirtyCatalog = _instruments;
                    break;
                case QuoteEvent entry when _watchlist.Contains(entry.Quote.Symbol):
                    ApplyQuote(entry.Quote);
                    break;
                case SessionsEvent sessions:
                    ApplySessions(sessions.Sessions);
                    break;
                case CandleEvent { Interval: "1m" } entry when _watchlist.Contains(entry.Symbol) && entry.Candle.Close > 0:
                    var candleMinute = Minute(entry.Candle.Time);
                    var quoteMinute = QuoteMinute(_quotes.GetValueOrDefault(entry.Symbol));
                    if ((quoteMinute is null || candleMinute < quoteMinute) &&
                        _series.GetValueOrDefault(entry.Symbol)?.ContainsKey(candleMinute) != true)
                        AddPoint(entry.Symbol, new ChartPoint(candleMinute, entry.Candle.Close));
                    break;
            }
        }
    }

    public object? Drain(bool requestSnapshot = false)
    {
        lock (_gate)
        {
            if (_renderingSuspended) return null;
            if (requestSnapshot || _snapshotNeeded)
            {
                var instruments = _instruments.Where(x => _watchlist.Contains(x.Symbol))
                    .DistinctBy(x => x.Symbol).ToDictionary(x => x.Symbol, StringComparer.Ordinal);
                foreach (var fallback in WallpaperSettings.Defaults)
                {
                    if (_watchlist.Contains(fallback.Symbol))
                    {
                        instruments.TryAdd(fallback.Symbol, fallback);
                        if (_settings.Language == "zh-CN")
                            instruments[fallback.Symbol] = instruments[fallback.Symbol] with { Name = fallback.Name };
                    }
                }
                var (trends, starts) = ReadTrends(_watchlist);
                var snapshot = new BrowserSnapshot("snapshot", ++_sequence, _settings, _connection,
                    instruments.Values.ToArray(),
                    _quotes.Values.Where(q => _watchlist.Contains(q.Symbol)).ToArray(),
                    VisibleSeries(_settings.PrimarySymbol)?.Values.ToArray() ?? [], trends, starts);
                _snapshotNeeded = false;
                ClearChanges();
                return snapshot;
            }

            if (!_connectionChanged && _changedQuotes.Count == 0 && _changedPoints.Count == 0 && _changedTrends.Count == 0)
                return null;

            var (changedTrends, changedStarts) = ReadTrends(_changedTrends);
            var delta = new BrowserDelta("delta", ++_sequence, _connectionChanged ? _connection : null,
                _changedQuotes.Values.ToArray(), _changedPoints.Values.ToArray(), changedTrends, changedStarts);
            ClearChanges();
            return delta;
        }
    }

    private (Dictionary<string, decimal[]>? Trends, Dictionary<string, decimal>? Starts) ReadTrends(HashSet<string> symbols)
    {
        if (_settings.Theme == "minimal" || symbols.Count == 0) return (null, null);
        var result = new Dictionary<string, decimal[]>(symbols.Count, StringComparer.Ordinal);
        var starts = new Dictionary<string, decimal>(symbols.Count, StringComparer.Ordinal);
        foreach (var symbol in symbols)
        {
            if (VisibleSeries(symbol) is not { Count: > 0 } series) continue;
            starts[symbol] = series.GetValueAtIndex(0).Price;
            var prices = new decimal[Math.Min(TrendLength, series.Count)];
            var start = series.Count - prices.Length;
            for (var i = 0; i < prices.Length; i++)
                prices[i] = series.GetValueAtIndex(start + i).Price;
            result[symbol] = prices;
        }
        return (result, starts);
    }

    // Old minute-close cache entries can lack both a trade time and a bucket time.
    // Keep their history until the next timed quote gives us a verifiable endpoint.
    private SortedList<long, ChartPoint>? VisibleSeries(string symbol) =>
        _quotes.TryGetValue(symbol, out var quote) && QuoteMinute(quote) is null ? null : _series.GetValueOrDefault(symbol);

    public bool HasCacheChanges
    {
        get { lock (_gate) return _dirtyCatalog is not null || _dirtyQuotes.Count != 0 || _dirtySeries.Count != 0; }
    }

    public MarketCacheChanges? GetCacheChanges()
    {
        lock (_gate)
        {
            if (_dirtyCatalog is null && _dirtyQuotes.Count == 0 && _dirtySeries.Count == 0)
                return null;
            return new MarketCacheChanges(_dirtyCatalog, _dirtyQuotes.Values.ToArray(),
                _dirtySeries.Select(x => new CachedSeriesChanges(x.Key, x.Value.Points.Values.ToArray(), x.Value.KeepFrom)).ToArray());
        }
    }

    public void ConfirmCacheChanges(MarketCacheChanges saved)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_dirtyCatalog, saved.Instruments)) _dirtyCatalog = null;
            foreach (var quote in saved.Quotes)
            {
                if (_dirtyQuotes.GetValueOrDefault(quote.Symbol) == quote)
                    _dirtyQuotes.Remove(quote.Symbol);
            }
            foreach (var series in saved.Series)
            {
                if (!_dirtySeries.TryGetValue(series.Symbol, out var pending))
                    continue;
                if (pending.KeepFrom == series.KeepFrom)
                    pending.KeepFrom = null;
                foreach (var point in series.Points)
                {
                    if (pending.Points.GetValueOrDefault(point.Time) == point)
                        pending.Points.Remove(point.Time);
                }
                if (pending.Points.Count == 0 && pending.KeepFrom is null)
                    _dirtySeries.Remove(series.Symbol);
            }
        }
    }

    private void MarkCachePruned(string symbol, long keepFrom)
    {
        if (_settings.Provider != "gate")
            return;
        var pending = GetPendingSeries(symbol);
        pending.KeepFrom = Math.Max(keepFrom, pending.KeepFrom ?? keepFrom);
        foreach (var minute in pending.Points.Keys.Where(time => time < pending.KeepFrom).ToArray())
            pending.Points.Remove(minute);
    }

    private PendingSeries GetPendingSeries(string symbol)
    {
        if (!_dirtySeries.TryGetValue(symbol, out var pending))
            _dirtySeries[symbol] = pending = new PendingSeries();
        return pending;
    }

    private sealed class PendingSeries
    {
        public Dictionary<long, ChartPoint> Points { get; } = [];
        public long? KeepFrom { get; set; }
    }

    private void ApplyQuote(Quote quote)
    {
        if (quote.Price <= 0 || !HasValidQuoteTimes(quote))
            return;

        var previous = _quotes.GetValueOrDefault(quote.Symbol);
        if (previous is not null && !CanReplace(quote, previous)) return;

        // Capture only the session attached to the price. A later REST-only status update
        // can change the badge but cannot retrospectively turn a regular quote into a pre-market price.
        quote = TrackPreMarket(quote);
        if (_sessions.TryGetValue(quote.Symbol, out var session) && session != quote.Session)
            quote = quote with { Session = session };
        if (previous is not null && quote.MarketTime == previous.MarketTime &&
            quote.ObservationTime == previous.ObservationTime && quote with { ReceivedAt = previous.ReceivedAt } == previous) return;

        _quotes[quote.Symbol] = quote;
        if (!_snapshotNeeded) _changedQuotes[quote.Symbol] = quote;
        if (_settings.Provider == "gate")
            _dirtyQuotes[quote.Symbol] = quote;
        if (QuoteMinute(quote) is { } minute)
        {
            if (QuoteMinute(previous) is null && _series.TryGetValue(quote.Symbol, out var history))
            {
                var oldCount = history.Count;
                while (history.Count > 0 && history.GetKeyAtIndex(history.Count - 1) > minute)
                    history.RemoveAt(history.Count - 1);
                if (previous is not null || oldCount != history.Count)
                {
                    if (quote.Symbol == _settings.PrimarySymbol) RequireSnapshot();
                    else if (!_snapshotNeeded && _settings.Theme != "minimal") _changedTrends.Add(quote.Symbol);
                }
            }
            AddPoint(quote.Symbol, new ChartPoint(minute, quote.Price));
        }
        else if (_series.ContainsKey(quote.Symbol))
        {
            RequireSnapshot();
        }
    }

    private Quote TrackPreMarket(Quote quote)
    {
        if (_settings.Provider != "gate" || !_usCatalog.Contains(quote.Symbol))
            return quote.PreMarket is null ? quote : quote with { PreMarket = null };

        var asOf = quote.Source switch
        {
            GateQuoteSources.Ticker => quote.MarketTime,
            GateQuoteSources.MinuteCandle => quote.ChartTime,
            _ => null
        };
        if (quote.Session == "premarket" && quote.Latency is "unknown" or "verified" &&
            quote.Transport is "push" or "snapshot" && asOf.HasValue &&
            (!_sessions.TryGetValue(quote.Symbol, out var current) || current == "premarket"))
        {
            var received = TimeZoneInfo.ConvertTime(quote.ReceivedAt, NewYork);
            var exchange = TimeZoneInfo.ConvertTime(asOf.Value, NewYork);
            // Ticker observations must be close enough to the current REST session reading.
            // Minute close observations allow the minute itself and the provider's 75 s delivery grace.
            var maximumAge = quote.Source == GateQuoteSources.Ticker ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(135);
            if (received.Date == exchange.Date && received - exchange <= maximumAge && IsPreMarketTime(received))
                RememberPreMarket(quote.Symbol, new(quote.Price, asOf.Value, quote.Source, quote.PreviousClose), quote.ReceivedAt);
        }
        var preMarket = _gatePreMarket.GetValueOrDefault(quote.Symbol);
        return quote.PreMarket == preMarket ? quote : quote with { PreMarket = preMarket };
    }

    private void RememberPreMarket(string symbol, PreMarketQuote observed, DateTimeOffset received)
    {
        if (!_usCatalog.Contains(symbol) || observed.Price <= 0 || observed.Source is not (GateQuoteSources.Ticker or GateQuoteSources.MinuteCandle) ||
            !IsReasonableFeedTime(observed.AsOf, received) || !IsPreMarketTime(TimeZoneInfo.ConvertTime(observed.AsOf, NewYork)))
            return;
        if (_gatePreMarket.TryGetValue(symbol, out var previous) && previous.AsOf > observed.AsOf) return;
        _gatePreMarket[symbol] = observed.PreviousClose is <= 0 ? observed with { PreviousClose = null } : observed;
    }

    private static bool IsPreMarketTime(DateTimeOffset eastern) =>
        eastern.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) &&
        eastern.TimeOfDay >= TimeSpan.FromHours(4) && eastern.TimeOfDay < TimeSpan.FromMinutes(570);

    private void ApplySessions(IReadOnlyDictionary<string, string?> sessions)
    {
        foreach (var (symbol, session) in sessions)
        {
            if (!_watchlist.Contains(symbol)) continue;
            _sessions[symbol] = session;
            if (!_quotes.TryGetValue(symbol, out var quote) || quote.Session == session) continue;

            var updated = quote with { Session = session };
            _quotes[symbol] = updated;
            if (!_snapshotNeeded) _changedQuotes[symbol] = updated;
        }
    }

    public static bool HasValidQuoteTimes(Quote quote) =>
        IsReasonableFeedTime(quote.MarketTime, quote.ReceivedAt) &&
        IsReasonableFeedTime(quote.ObservationTime, quote.ReceivedAt) &&
        IsReasonableFeedTime(quote.ChartTime, quote.ReceivedAt);

    public static bool IsReasonableFeedTime(DateTimeOffset? time, DateTimeOffset receivedAt) =>
        time is null || time.Value - receivedAt <= MaximumFutureOffset;

    private static bool CanRestore(Quote quote, DateTimeOffset now) => quote.Price > 0 && HasValidQuoteTimes(quote) &&
        IsReasonableFeedTime(quote.ReceivedAt, now) && IsReasonableFeedTime(quote.MarketTime, now) &&
        IsReasonableFeedTime(quote.ObservationTime, now) && IsReasonableFeedTime(quote.ChartTime, now);

    private static bool CanReplace(Quote quote, Quote previous)
    {
        if (!HasValidQuoteTimes(previous)) return true;
        var minute = QuoteMinute(quote);
        var previousMinute = QuoteMinute(previous);
        if (minute is not null && previousMinute is null && previous.Transport == "cache") return true;
        if (minute is not null && previousMinute is not null && minute != previousMinute)
            return minute > previousMinute;

        var observed = quote.ObservationTime ?? quote.MarketTime ?? quote.ReceivedAt;
        var previousObserved = previous.ObservationTime ?? previous.MarketTime ?? previous.ReceivedAt;
        if (observed != previousObserved) return observed > previousObserved;
        if (previous.Transport == "cache") return true;
        if (quote.MarketTime != previous.MarketTime)
            return quote.MarketTime is { } market && (previous.MarketTime is not { } before || market > before);
        return quote.Price == previous.Price;
    }

    private static long? QuoteMinute(Quote? quote) => (quote?.ChartTime ?? quote?.MarketTime) is { } time ? Minute(time) : null;

    private void AddPoint(string symbol, ChartPoint point, bool persist = true)
    {
        if (!_series.TryGetValue(symbol, out var points))
            _series[symbol] = points = [];
        var zone = symbol.EndsWith(".HK", StringComparison.Ordinal) ? HongKong : NewYork;
        var localDay = MarketDay(zone, point.Time);
        var lastMinute = points.Count == 0 ? 0 : points.GetKeyAtIndex(points.Count - 1);
        var dayOrder = points.Count == 0 ? 0 : localDay.CompareTo(MarketDay(zone, lastMinute));
        if (dayOrder < 0)
            return;
        if (dayOrder > 0)
            points.Clear();
        if (points.TryGetValue(point.Time, out var previous) && previous == point)
            return;

        var reordersSeries = points.Count > 0 && point.Time < lastMinute;
        points[point.Time] = point;
        var visiblePointsExpired = points.Count > HistoryLimit;
        if (visiblePointsExpired) points.RemoveAt(0);

        if (!_snapshotNeeded && symbol == _settings.PrimarySymbol && VisibleSeries(symbol) is not null)
        {
            if (dayOrder > 0 || reordersSeries || visiblePointsExpired) RequireSnapshot();
            else _changedPoints[point.Time] = point;
        }
        if (!_snapshotNeeded && _settings.Theme != "minimal") _changedTrends.Add(symbol);
        if (!persist || _settings.Provider != "gate")
            return;
        if (dayOrder > 0)
            MarkCachePruned(symbol, new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localDay, zone)).ToUnixTimeSeconds());
        if (visiblePointsExpired)
            MarkCachePruned(symbol, points.GetKeyAtIndex(0));
        if (points.ContainsKey(point.Time))
            GetPendingSeries(symbol).Points[point.Time] = point;
    }

    private static DateTime MarketDay(TimeZoneInfo zone, long minute) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(minute), zone).Date;

    private static long Minute(DateTimeOffset time)
    {
        var seconds = time.ToUnixTimeSeconds();
        return seconds - seconds % 60;
    }

    private void RequireSnapshot()
    {
        _snapshotNeeded = true;
        ClearChanges();
    }

    private void ClearChanges()
    {
        _changedTrends.Clear();
        _connectionChanged = false;
        _changedQuotes.Clear();
        _changedPoints.Clear();
    }
}
