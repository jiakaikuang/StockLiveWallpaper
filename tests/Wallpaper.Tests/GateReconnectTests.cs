using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Wallpaper.Core;
using Wallpaper.Providers.Gate;
using Xunit;

namespace Wallpaper.Tests;

public sealed class GateReconnectTests
{
    [Fact]
    public async Task RestRateLimitAndSocketClosureAreFollowedByAWorkingResubscription()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var rest = new RateLimitedRestFixture();
        using var http = new HttpClient(rest);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var provider = new GateMarketDataProvider(http, new Uri($"ws://127.0.0.1:{port}/market"));
        var connections = new ConcurrentQueue<string>();
        var quoteArrival = new TaskCompletionSource<Quote>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = ServeTwoSessionsAsync(listener, deadline.Token);
        var run = provider.RunAsync(["NVDA"], update =>
        {
            if (update is ConnectionEvent connection) connections.Enqueue(connection.Code);
            if (update is QuoteEvent { Quote.Price: 111m } quote) quoteArrival.TrySetResult(quote.Quote);
        }, deadline.Token);

        try
        {
            var quote = await quoteArrival.Task.WaitAsync(deadline.Token);
            await server.WaitAsync(deadline.Token);
            Assert.Equal("NVDA", quote.Symbol);
            Assert.Equal("snapshot", quote.Transport);
            Assert.Equal(new[] { "connecting", "reconnecting", "connected", "reconnecting", "connected" }, connections.Take(5));
            Assert.Equal(2, rest.RuleRequests);
        }
        finally
        {
            await deadline.CancelAsync();
            await run;
        }
    }

    [Fact]
    public async Task SessionRefreshSurvivesFiveMinutesAndExpiresOnFailedRestWithoutReconnectingSocket()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero));
        using var rest = new SessionRestFixture();
        using var http = new HttpClient(rest);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var provider = new GateMarketDataProvider(http, new Uri($"ws://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/market"), clock);
        var connections = new ConcurrentQueue<string>();
        var sessions = Channel.CreateUnbounded<SessionsEvent>();
        var quote = new TaskCompletionSource<Quote>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = ServeHealthySessionAsync(listener, clock, deadline.Token);
        var run = provider.RunAsync(["NVDA"], update =>
        {
            if (update is ConnectionEvent state) connections.Enqueue(state.Code);
            if (update is SessionsEvent statuses) sessions.Writer.TryWrite(statuses);
            if (update is QuoteEvent entry) quote.TrySetResult(entry.Quote);
        }, deadline.Token);

        try
        {
            Assert.Equal("premarket", (await quote.Task.WaitAsync(deadline.Token)).Session);
            Assert.Equal("premarket", (await sessions.Reader.ReadAsync(deadline.Token)).Sessions["NVDA"]);
            clock.Advance(TimeSpan.FromMinutes(2));
            Assert.Equal("regular", (await sessions.Reader.ReadAsync(deadline.Token)).Sessions["NVDA"]);
            clock.Advance(TimeSpan.FromMinutes(2));
            Assert.Equal("postmarket", (await sessions.Reader.ReadAsync(deadline.Token)).Sessions["NVDA"]);
            clock.Advance(TimeSpan.FromMinutes(2));
            await rest.RateLimited.Task.WaitAsync(deadline.Token);
            Assert.False(sessions.Reader.TryRead(out _));
            clock.Advance(TimeSpan.FromMinutes(3));
            Assert.Null((await sessions.Reader.ReadAsync(deadline.Token)).Sessions["NVDA"]);

            Assert.Equal(new[] { "connecting", "connected" }, connections);
            Assert.Equal(3, rest.SessionRequests);
        }
        finally
        {
            await deadline.CancelAsync();
            await Task.WhenAll(run, server);
        }
    }

    private static async Task ServeTwoSessionsAsync(TcpListener listener, CancellationToken ct)
    {
        foreach (var price in new[] { 110, 111 })
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            using var socket = await StartSocketAsync(stream, ct);
            await SendTickerAsync(socket, price, DateTimeOffset.UtcNow, ct);
            if (price == 110)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "fixture disconnect", ct);
        }
    }

    private static async Task ServeHealthySessionAsync(TcpListener listener, TimeProvider clock, CancellationToken ct)
    {
        using var client = await listener.AcceptTcpClientAsync(ct);
        using var stream = client.GetStream();
        using var socket = await StartSocketAsync(stream, ct);
        await SendTickerAsync(socket, 110, clock.GetUtcNow(), ct);
        try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private static async Task<WebSocket> StartSocketAsync(NetworkStream stream, CancellationToken ct)
    {
        using var headers = new StreamReader(stream, Encoding.ASCII, false, leaveOpen: true);
        string? key = null;
        while (await headers.ReadLineAsync(ct) is { Length: > 0 } line)
            if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                key = line[(line.IndexOf(':') + 1)..].Trim();

        Assert.False(string.IsNullOrWhiteSpace(key));
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        var response = $"HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Accept: {accept}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), ct);
        var socket = WebSocket.CreateFromStream(stream, true, null, Timeout.InfiniteTimeSpan);
        try
        {
            foreach (var expected in new[] { "ticker", "kline_1m" })
            {
                using var request = await ReadJsonAsync(socket, ct);
                Assert.Equal(expected, request.RootElement.GetProperty("channel").GetString());
                Assert.Equal("US_STOCK_NVDA_USDT", request.RootElement.GetProperty("payload")[0].GetString());
                await SendAsync(socket, new { channel = expected, @event = "subscribe", result = new { status = "success" } }, ct);
            }
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static ValueTask SendTickerAsync(WebSocket socket, int price, DateTimeOffset now, CancellationToken ct) =>
        SendAsync(socket, new
        {
            channel = "ticker", @event = "update", time_ms = now.ToUnixTimeMilliseconds(),
            result = new { s = "US_STOCK_NVDA_USDT", lp = price, ts = now.ToUnixTimeMilliseconds() }
        }, ct);

    private static async Task<JsonDocument> ReadJsonAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[2048];
        using var data = new MemoryStream();
        ValueWebSocketReceiveResult frame;
        do
        {
            frame = await socket.ReceiveAsync(buffer.AsMemory(), ct);
            Assert.Equal(WebSocketMessageType.Text, frame.MessageType);
            data.Write(buffer, 0, frame.Count);
        } while (!frame.EndOfMessage);
        return JsonDocument.Parse(data.ToArray());
    }

    private static ValueTask SendAsync(WebSocket socket, object payload, CancellationToken ct) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(payload).AsMemory(), WebSocketMessageType.Text, true, ct);

    private sealed class RateLimitedRestFixture : HttpMessageHandler
    {
        internal int RuleRequests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/crossex/rule/symbols", StringComparison.Ordinal))
            {
                if (++RuleRequests == 1)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    {
                        Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1)) }
                    });
                return Response("""
                    [{"symbol":"US_STOCK_NVDA_USDT","exchange_type":"US","business_type":"STOCK","state":"live"}]
                    """);
            }
            if (uri.Query.Contains("exchange=us", StringComparison.Ordinal))
                return Response("""
                    {"data":{"total_page":1,"list":[{"symbol":"NVDA","exchange":"us","asset_type":"STOCK","quote_currency":"USD","trade_status":"open"}]}}
                    """);

            return Response("""{"data":{"total_page":1,"list":[]}}""");
        }

    }

    private sealed class SessionRestFixture : HttpMessageHandler
    {
        internal TaskCompletionSource RateLimited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int SessionRequests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/crossex/rule/symbols", StringComparison.Ordinal))
                return Response("""[{"symbol":"US_STOCK_NVDA_USDT","exchange_type":"US","business_type":"STOCK","state":"live"}]""");
            if (uri.Query.Contains("exchange=hk", StringComparison.Ordinal))
                return Response("""{"data":{"total_page":1,"list":[]}}""");

            var status = "pre_market";
            if (uri.Query.Contains("symbols=", StringComparison.Ordinal))
            {
                Assert.Contains("symbols=NVDA", uri.Query);
                var attempt = ++SessionRequests;
                if (attempt >= 3)
                {
                    RateLimited.TrySetResult();
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    {
                        Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(10)) }
                    });
                }
                status = attempt == 1 ? "open" : "post_market";
            }
            return Response($$$"""
                {"data":{"total_page":1,"list":[{"symbol":"NVDA","exchange":"us","asset_type":"STOCK","quote_currency":"USD","trade_status":"{{{status}}}"}]}}
                """);
        }
    }

    private static Task<HttpResponseMessage> Response(string json) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    });

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private long _ticks = start.UtcTicks;
        private ManualTimer? _timer;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(callback, state);
            Volatile.Write(ref _timer, timer);
            return timer;
        }

        internal void Advance(TimeSpan elapsed)
        {
            Interlocked.Add(ref _ticks, elapsed.Ticks);
            Volatile.Read(ref _timer)?.Tick();
        }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state) : ITimer
    {
        private volatile bool _disposed;
        internal void Tick() { if (!_disposed) callback(state); }
        public bool Change(TimeSpan dueTime, TimeSpan period) => !_disposed;
        public void Dispose() => _disposed = true;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
