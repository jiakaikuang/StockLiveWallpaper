using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Wallpaper.Core;

namespace Wallpaper.Providers.Gate;

public sealed class GateMarketDataProvider : IMarketDataProvider
{
    private const int MaxResponseBytes = 20 * 1024 * 1024;
    private static readonly Uri PublicMarketSocket = new("wss://api.gateio.ws/ws/crossex/public");
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    });
    private static readonly TimeSpan CatalogLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SessionRefreshInterval = TimeSpan.FromMinutes(2);
    private readonly HttpClient http;
    private readonly Uri marketSocket;
    private readonly TimeProvider time;
    private Catalog? catalog;

    public GateMarketDataProvider(HttpClient? httpClient = null) : this(httpClient ?? SharedHttp, PublicMarketSocket) { }

    internal GateMarketDataProvider(HttpClient http, Uri marketSocket, TimeProvider? time = null)
    {
        this.http = http;
        this.marketSocket = marketSocket;
        this.time = time ?? TimeProvider.System;
    }

    public string Name => "Gate CrossEx";

    public async Task RunAsync(IReadOnlyList<string> watchlist, Action<MarketEvent> publish,
        CancellationToken cancellationToken)
    {
        var wanted = watchlist.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var failures = 0;
        var catalogPublished = false;
        publish(new ConnectionEvent("connecting", "Gate public stock market data"));

        while (!cancellationToken.IsCancellationRequested)
        {
            var activeSince = DateTimeOffset.MaxValue;
            try
            {
                var snapshot = Volatile.Read(ref catalog);
                if (snapshot is null || time.GetUtcNow() - snapshot.At >= CatalogLifetime)
                {
                    snapshot = await LoadCatalogAsync(cancellationToken);
                    Volatile.Write(ref catalog, snapshot);
                    catalogPublished = false;
                }

                if (!catalogPublished)
                {
                    publish(new CatalogEvent(snapshot.Items.Select(row => row.Instrument).ToArray()));
                    catalogPublished = true;
                }

                var symbols = snapshot.Items.Where(row => wanted.Contains(row.Instrument.Symbol))
                    .Take(1000).ToDictionary(row => row.Instrument.ProviderSymbol!, StringComparer.Ordinal);
                if (symbols.Count == 0)
                {
                    var detail = wanted.Count == 0 ? "Add a stock from the supported catalog." :
                        "No selected symbols are available in the Gate stock and ETF catalog.";
                    publish(new ConnectionEvent("unavailable", detail));
                    return;
                }

                await PumpAsync(snapshot.At, symbols, publish, () => activeSince = time.GetUtcNow(), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error) when (error is not OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error) when (error is WebSocketException or HttpRequestException or IOException or JsonException
                or InvalidDataException or TimeoutException or OperationCanceledException or InvalidOperationException or KeyNotFoundException)
            {
                if (time.GetUtcNow() - activeSince >= TimeSpan.FromMinutes(1)) failures = 0;
                var seconds = Math.Min(60, Math.Pow(2, Math.Min(failures++, 6))) + Random.Shared.NextDouble();
                var delay = TimeSpan.FromSeconds(seconds);
                if (error is GateHttpException { RetryAfter: { } retryAfter } && retryAfter > delay) delay = retryAfter;
                publish(new ConnectionEvent("reconnecting", $"Gate: {DisplayError(error)} · {Math.Ceiling(delay.TotalSeconds)} s"));
                try { await Task.Delay(delay, cancellationToken); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
            }
        }
    }

    private async Task<Catalog> LoadCatalogAsync(CancellationToken cancellationToken)
    {
        // Only the verified mapping is needed while paging through the stock lists.
        Dictionary<(string Market, string Type, string Symbol), string> rules;
        using (var rulesData = await GetJsonAsync("crossex/rule/symbols", cancellationToken))
            rules = GatePayload.ReadRules(rulesData.RootElement);
        if (rules.Count == 0) throw new InvalidDataException("No Gate stock or ETF rules found.");

        var items = new Dictionary<string, GateInstrument>(StringComparer.OrdinalIgnoreCase);
        foreach (var market in new[] { "US", "HK" })
        {
            var totalPages = 1;
            for (var page = 1; page <= totalPages; page++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
                var path = $"stock/symbols?exchange={market.ToLowerInvariant()}&page_size=500&page={page}";
                using var stockData = await GetJsonAsync(path, cancellationToken);
                var (pages, rows) = GatePayload.ReadStocks(stockData.RootElement, market, rules);
                if (pages is < 0 or > 100) throw new InvalidDataException("Invalid stock catalog page count.");
                foreach (var row in rows) items.TryAdd(row.Instrument.Symbol, row);
                totalPages = pages;
            }
        }
        if (items.Count == 0) throw new InvalidDataException("No cross-verified Gate stock or ETF symbols found.");
        return new Catalog(time.GetUtcNow(), items.Values.OrderBy(row => row.Instrument.Symbol).ToArray());
    }

    private async Task<JsonDocument> GetJsonAsync(string path, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"https://api.gateio.ws/api/v4/{path}"));
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode)
        {
            var retryAt = response.Headers.RetryAfter;
            var retryAfter = retryAt?.Delta ?? (retryAt?.Date - time.GetUtcNow());
            throw new GateHttpException(response.StatusCode, retryAfter);
        }

        if (response.Content.Headers.ContentLength > MaxResponseBytes)
            throw new HttpRequestException("Gate response exceeds the size limit.");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var limited = new LimitedReadStream(stream, MaxResponseBytes);
        return await JsonDocument.ParseAsync(limited, cancellationToken: timeout.Token);
    }

    // JsonDocument buffers its input. Limit the actual decompressed bytes even for
    // chunked responses, without also retaining a full HttpContent buffer.
    // The caller owns the source stream and the request timeout.
    internal sealed class LimitedReadStream(Stream source, int remaining) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) =>
            Account(source.Read(buffer, offset, Math.Min(count, remaining + 1)));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Account(await source.ReadAsync(buffer[..Math.Min(buffer.Length, remaining + 1)], cancellationToken));

        private int Account(int bytes)
        {
            // Read at most one byte beyond the limit to distinguish exact EOF.
            if (bytes > remaining) throw new HttpRequestException("Gate response exceeds the size limit.");
            remaining -= bytes;
            return bytes;
        }
    }

    private async Task PumpAsync(DateTimeOffset catalogAt, IReadOnlyDictionary<string, GateInstrument> symbols,
        Action<MarketEvent> publish, Action connected, CancellationToken cancellationToken)
    {
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(8);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var readToken = deadline.Token;
        await socket.ConnectAsync(marketSocket, readToken);

        foreach (var channel in new[] { "ticker", "kline_1m" })
        {
            var request = JsonSerializer.SerializeToUtf8Bytes(new
            {
                time = time.GetUtcNow().ToUnixTimeSeconds(), @event = "subscribe", channel,
                payload = symbols.Keys.ToArray()
            });
            await socket.SendAsync(request.AsMemory(), WebSocketMessageType.Text, true, readToken);
        }

        using var heartbeatStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var heartbeat = SendTextHeartbeatAsync(socket, heartbeatStop.Token);
        var sessionValues = new Dictionary<string, string?>(StringComparer.Ordinal);
        var sessionRefresh = RefreshSessionsAsync(catalogAt, symbols.Values, values =>
        {
            Volatile.Write(ref sessionValues, values);
            publish(new SessionsEvent(values));
        }, heartbeatStop.Token);
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        var tickerStates = new Dictionary<string, Quote>(StringComparer.Ordinal);
        var candleStates = new Dictionary<string, CandleState>(StringComparer.Ordinal);
        bool tickerAcknowledged = false, candlesAcknowledged = false, candlesAvailable = false;
        try
        {
            while (!readToken.IsCancellationRequested)
            {
                var frame = await socket.ReceiveAsync(buffer.AsMemory(), readToken);
                if (frame.MessageType == WebSocketMessageType.Close)
                    throw new IOException("WebSocket closed.");
                if (frame.MessageType != WebSocketMessageType.Text) continue;
                message.Write(buffer, 0, frame.Count);
                if (message.Length > 1024 * 1024) throw new InvalidDataException("WebSocket message exceeds 1 MiB.");
                if (!frame.EndOfMessage) continue;

                var bytes = message.GetBuffer().AsMemory(0, (int)message.Length);
                message.SetLength(0);
                if (bytes.Span.SequenceEqual("pong"u8)) continue;
                using var json = ParseFrame(bytes);
                if (json is null) continue;
                var root = json.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("result", out var result) ||
                    result.ValueKind != JsonValueKind.Object) continue;

                var channel = GatePayload.Text(root, "channel");
                var eventName = GatePayload.Text(root, "event");
                if (eventName == "subscribe")
                {
                    var success = GatePayload.Text(result, "status") == "success";
                    if (channel == "ticker")
                    {
                        if (!success) throw new InvalidDataException($"Ticker subscription rejected ({ErrorCode(root)}).");
                        tickerAcknowledged = true;
                    }
                    else if (channel == "kline_1m")
                    {
                        candlesAcknowledged = true;
                        candlesAvailable = success;
                    }

                    if (tickerAcknowledged && candlesAcknowledged)
                    {
                        deadline.CancelAfter(Timeout.InfiniteTimeSpan);
                        connected();
                        var detail = candlesAvailable ? $"Gate CrossEx · {symbols.Count} symbols" : "Gate ticker connected · chart feed unavailable";
                        publish(new ConnectionEvent("connected", detail));
                    }
                    continue;
                }

                var id = GatePayload.Text(result, "s");
                if (eventName != "update" || id is null || !symbols.TryGetValue(id, out var row)) continue;
                var receivedAt = time.GetUtcNow();
                var frameTime = GatePayload.Milliseconds(root, "time_ms");
                if (!MarketState.IsReasonableFeedTime(frameTime, receivedAt)) frameTime = null;
                var symbol = row.Instrument.Symbol;
                var session = Volatile.Read(ref sessionValues).GetValueOrDefault(symbol);

                if (channel == "ticker")
                {
                    var previous = tickerStates.GetValueOrDefault(id);
                    var quote = GatePayload.ReadTicker(result, symbol, receivedAt, frameTime, session, previous is null);
                    if (quote is null || previous is not null && (quote.MarketTime < previous.MarketTime ||
                        quote.MarketTime == previous.MarketTime && quote.Price == previous.Price)) continue;
                    tickerStates[id] = quote;
                    publish(new QuoteEvent(quote));
                }
                else if (channel == "kline_1m" && GatePayload.ReadCandle(result) is { } update)
                {
                    var (candle, end, closed) = update;
                    var observation = frameTime ?? receivedAt;
                    if (candle.Time > observation.AddSeconds(10) || !MarketState.IsReasonableFeedTime(candle.Time, receivedAt))
                        continue;
                    var previous = candleStates.GetValueOrDefault(id);
                    if (previous is not null && (candle.Time < previous.Candle.Time || observation < previous.At ||
                        candle.Time == previous.Candle.Time && previous.Closed && !closed)) continue;

                    candleStates[id] = new CandleState(candle, observation, closed);
                    if (previous?.Candle == candle && previous.Closed == closed) continue;
                    // Older candles only fill missing chart points. Fresh ones carry their chart bucket with the quote.
                    if (end < observation.AddSeconds(-75))
                    {
                        publish(new CandleEvent(symbol, "1m", candle));
                        continue;
                    }
                    publish(new QuoteEvent(new Quote(symbol, candle.Close, null, null, null, receivedAt,
                        GatePayload.CandleSource, "push", "unknown", session, frameTime, candle.Time)));
                }
            }
            readToken.ThrowIfCancellationRequested();
        }
        finally
        {
            await heartbeatStop.CancelAsync();
            await Task.WhenAll(heartbeat, sessionRefresh);
        }
    }

    private async Task RefreshSessionsAsync(DateTimeOffset catalogAt, IEnumerable<GateInstrument> symbols,
        Action<Dictionary<string, string?>> publish, CancellationToken cancellationToken)
    {
        var markets = symbols.GroupBy(row => row.Instrument.Market)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var nextPoll = markets.ToDictionary(market => market.Key, _ => catalogAt + SessionRefreshInterval);
        var observations = markets.ToDictionary(market => market.Key, market => new SessionReading(catalogAt,
            market.Value.ToDictionary(row => row.Instrument.Symbol, row => row.Session, StringComparer.Ordinal)));
        Dictionary<string, string?>? lastPublished = null;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        try
        {
            do
            {
                PublishChanges(time.GetUtcNow());
                foreach (var (market, instruments) in markets)
                {
                    if (time.GetUtcNow() < nextPoll[market]) continue;

                    var codes = Uri.EscapeDataString(string.Join(',', instruments.Select(row => row.NativeCode)));
                    var path = $"stock/symbols?exchange={market.ToLowerInvariant()}&symbols={codes}&page_size={instruments.Length}";
                    nextPoll[market] = time.GetUtcNow() + SessionRefreshInterval;
                    try
                    {
                        using var data = await GetJsonAsync(path, cancellationToken);
                        observations[market] = new SessionReading(time.GetUtcNow(), GatePayload.ReadSessions(data.RootElement, instruments));
                    }
                    catch (GateHttpException error) when (error.RetryAfter is { } retryAfter && retryAfter > SessionRefreshInterval)
                    {
                        nextPoll[market] = time.GetUtcNow() + retryAfter;
                    }
                    catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
                        error is HttpRequestException or IOException or JsonException or InvalidOperationException or
                            KeyNotFoundException or OperationCanceledException)
                    {
                        // Keep the last verified reading only until its normal expiry. The socket remains available.
                    }
                }
                PublishChanges(time.GetUtcNow());
            }
            while (await timer.WaitForNextTickAsync(cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }

        void PublishChanges(DateTimeOffset now)
        {
            var current = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var observation in observations.Values)
            {
                var fresh = now - observation.At < SessionLifetime;
                foreach (var (symbol, session) in observation.Values)
                    current[symbol] = fresh ? session : null;
            }
            if (lastPublished is not null && current.All(pair => lastPublished[pair.Key] == pair.Value)) return;
            lastPublished = current;
            publish(current);
        }
    }

    private static async Task SendTextHeartbeatAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
                await socket.SendAsync("ping"u8.ToArray().AsMemory(), WebSocketMessageType.Text, true, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error) when (error is WebSocketException or IOException or InvalidOperationException) { socket.Abort(); }
    }

    private static JsonDocument? ParseFrame(ReadOnlyMemory<byte> data)
    {
        try { return JsonDocument.Parse(data); }
        catch (JsonException) { return null; }
    }

    private static string ErrorCode(JsonElement root) => root.TryGetProperty("error", out var error) &&
        error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var code) &&
        code.ValueKind == JsonValueKind.Number ? code.ToString() : "unknown";

    private static string DisplayError(Exception error) => error switch
    {
        GateHttpException httpError => $"HTTP {(int?)httpError.StatusCode}",
        OperationCanceledException or TimeoutException => "connection timed out",
        WebSocketException socketError => $"WebSocket {socketError.WebSocketErrorCode}",
        HttpRequestException httpError => $"HTTP {httpError.HttpRequestError}",
        InvalidDataException data => data.Message,
        JsonException or InvalidOperationException or KeyNotFoundException => "unexpected API response",
        _ => "network connection closed"
    };

    private sealed record Catalog(DateTimeOffset At, IReadOnlyList<GateInstrument> Items);
    private sealed record SessionReading(DateTimeOffset At, Dictionary<string, string?> Values);
    private sealed record CandleState(Candle Candle, DateTimeOffset At, bool Closed);
    private sealed class GateHttpException(HttpStatusCode status, TimeSpan? retryAfter) : HttpRequestException(null, null, status)
    {
        internal TimeSpan? RetryAfter { get; } = retryAfter;
    }
}
