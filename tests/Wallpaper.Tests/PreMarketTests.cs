using System.Text.Json;
using Wallpaper.Core;
using Wallpaper.Storage;

namespace Wallpaper.Tests;

public sealed class PreMarketTests
{
    private static readonly Instrument Nvidia = new("NVDA", "Nvidia", "US", "USD", "US_STOCK_NVDA_USDT");
    private static readonly Instrument Xiaomi = new("1810.HK", "Xiaomi", "HK", "HKD", "HK_STOCK_01810_USDT");
    private static readonly DateTimeOffset Friday = DateTimeOffset.Parse("2026-12-04T14:29:00Z");
    private static readonly DateTimeOffset Monday = DateTimeOffset.Parse("2026-12-07T13:00:00Z");
    private const string Source = "Gate CrossEx · ticker";

    [Fact]
    public void TickerSnapshotAndPushRemainAvailableAfterOpenAndOutOfOrderFrames()
    {
        var (state, gen) = Start();
        state.Apply(gen, new QuoteEvent(Tick(100m, Friday) with { Transport = "snapshot" }));
        state.Apply(gen, new QuoteEvent(Tick(103m, Friday.AddSeconds(15)) with { PreviousClose = 98m }));
        state.Apply(gen, new QuoteEvent(Tick(30m, Friday.AddSeconds(5))));
        state.Apply(gen, new QuoteEvent(Tick(111m, Friday.AddMinutes(1)) with { Session = "regular", PreviousClose = 108m }));
        var quote = Snapshot(state);
        Assert.Equal(111m, quote.Price);
        Assert.Equal(new PreMarketQuote(103m, Friday.AddSeconds(15), Source, 98m), quote.PreMarket);
        Assert.Equal(quote.PreMarket, Assert.Single(state.GetCacheChanges()!.Quotes).PreMarket);
    }

    [Theory]
    [InlineData("2026-12-04T08:59:59Z", false)]
    [InlineData("2026-12-04T09:00:00Z", true)]
    [InlineData("2026-12-04T14:29:59Z", true)]
    [InlineData("2026-12-04T14:30:00Z", false)]
    [InlineData("2026-07-06T08:00:00Z", true)]
    [InlineData("2026-07-06T13:30:00Z", false)]
    [InlineData("2026-12-05T13:00:00Z", false)]
    public void ExchangeTimestampAndReceiptMustFallWithinTheNewYorkWindow(string utc, bool expected)
    {
        var at = DateTimeOffset.Parse(utc);
        var (state, gen) = Start();
        state.Apply(gen, new QuoteEvent(Tick(100m, at)));
        Assert.Equal(expected, Snapshot(state).PreMarket is not null);
    }

    [Fact]
    public void MetadataMissingTimestampsNonUsAndAnOldSnapshotCannotCreateObservations()
    {
        var (state, gen) = Start();
        state.Apply(gen, new QuoteEvent(Tick(90m, Friday) with { Session = null }));
        state.Apply(gen, new SessionsEvent(new Dictionary<string,string?> { ["NVDA"] = "premarket" }));
        Assert.Null(Snapshot(state).PreMarket);
        state.Apply(gen, new QuoteEvent(Tick(92m, Friday.AddSeconds(5)) with { Session = null }));
        Assert.Null(Snapshot(state).PreMarket);
        state.Apply(gen, new QuoteEvent(Tick(94m, Friday.AddSeconds(10)) with { MarketTime = null }));
        Assert.Null(Snapshot(state).PreMarket);
        state.Apply(gen, new QuoteEvent(Tick(97m, Friday.AddSeconds(25)) with { ReceivedAt = Monday, Transport = "snapshot" }));
        Assert.Null(Snapshot(state).PreMarket);
        state.Apply(gen, new QuoteEvent(Tick(25m, Friday) with { Symbol = "1810.HK" }));
        Assert.All(((BrowserSnapshot)state.Drain(true)!).Quotes, q => Assert.Null(q.PreMarket));
    }

    [Fact]
    public void FreshMinuteCandleKeepsItsOwnBucketTimeAndSource()
    {
        var (state, gen) = Start();
        state.Apply(gen, new QuoteEvent(Tick(101m, Friday.AddSeconds(30)) with
        {
            Source = "Gate CrossEx · 1m K线", MarketTime = null, ChartTime = Friday, PreviousClose = 0m
        }));
        var quote = Snapshot(state);
        Assert.Null(quote.MarketTime);
        Assert.Equal(new PreMarketQuote(101m, Friday, "Gate CrossEx · 1m K线", null), quote.PreMarket);
    }

    [Fact]
    public void StoresPriceWithItsOwnTradingDateAndIsolatesDemoFromGate()
    {
        var (state, gen) = Start();
        state.Apply(gen, new QuoteEvent(Tick(102m, Friday)));
        state.Apply(gen, new QuoteEvent(Tick(202m, Monday) with { Session = "unknown" }));
        Assert.Equal(Friday, Snapshot(state).PreMarket!.AsOf);
        state.Apply(gen, new QuoteEvent(Tick(205m, Monday.AddMinutes(1))));
        var monday = Snapshot(state).PreMarket!;
        Assert.Equal(205m, monday.Price);
        var demoGen = state.Begin(new WallpaperSettings { Provider = "demo" }, null);
        state.Apply(demoGen, new CatalogEvent([Nvidia]));
        state.Apply(demoGen, new QuoteEvent(Tick(4m, Monday.AddMinutes(2)) with { Transport = "demo" }));
        Assert.Null(Snapshot(state).PreMarket);
        state.Begin(new WallpaperSettings(), null);
        Assert.Equal(monday, Snapshot(state).PreMarket);
    }

    [Fact]
    public void LegacySessionLabelCannotBackfillAnObservation()
    {
        const string oldQuote = """
            {"symbol":"NVDA","price":100,"previousClose":null,"volume":null,"marketTime":"2026-12-04T14:29:00Z",
             "receivedAt":"2026-12-04T14:29:00Z","source":"Gate CrossEx · ticker","transport":"push",
             "latency":"unknown","session":"premarket"}
            """;
        var legacy = JsonSerializer.Deserialize<Quote>(oldQuote, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var state = new MarketState(new FixedTime());
        state.Begin(new WallpaperSettings(), new MarketCache([Nvidia], [legacy], []));
        var quote = Snapshot(state);
        Assert.Equal("cache", quote.Transport);
        Assert.Null(quote.Session);
        Assert.Null(quote.PreMarket);
        Assert.False(state.HasCacheChanges);
    }

    [Theory]
    [InlineData("Gate CrossEx · ticker", "unknown", 301)]
    [InlineData("Gate CrossEx · 1m K线", "unknown", 136)]
    [InlineData("Gate CrossEx · ticker", "delayed", 1)]
    [InlineData("Gate derivatives", "verified", 1)]
    public void DelayedOrUnverifiedSourceCannotCreateAnObservation(string source, string latency, int delaySeconds)
    {
        var (state, gen) = Start();
        var at = Friday.AddMinutes(-10);
        var tick = Tick(100m, at) with { Source = source, Latency = latency, ReceivedAt = at.AddSeconds(delaySeconds) };
        if (source == GateQuoteSources.MinuteCandle)
            tick = tick with { MarketTime = null, ChartTime = at };
        state.Apply(gen, new QuoteEvent(tick));
        Assert.Null(Snapshot(state).PreMarket);
    }

    [Fact]
    public void ConfirmedObservationSurvivesSqliteRestartAndRemovingAndReaddingTheSymbol()
    {
        var (state, firstGeneration) = Start();
        state.Apply(firstGeneration, new QuoteEvent(Tick(100m, Friday)));
        var expected = Snapshot(state).PreMarket!;
        var settings = new WallpaperSettings();
        var folder = Directory.CreateTempSubdirectory("stock-premarket-test-");
        try
        {
            var storage = new LocalStorage(folder.FullName);
            storage.WriteCache(state.GetCacheChanges()!);
            var selected = new MarketState(new FixedTime());
            selected.Begin(settings, storage.ReadCache(settings.Watchlist));
            Assert.Equal(expected, Snapshot(selected).PreMarket);
            var reopened = new MarketState(new FixedTime());
            reopened.Begin(settings with { Watchlist = ["AMD"] }, storage.ReadCache(["AMD"]));
            Assert.Empty(((BrowserSnapshot)reopened.Drain(true)!).Quotes);
            var gen = reopened.Begin(settings, null);
            reopened.Apply(gen, new QuoteEvent(Tick(106m, Monday) with { Session = "regular" }));
            Assert.Equal(expected, Snapshot(reopened).PreMarket);
        }
        finally { folder.Delete(recursive: true); }
    }

    private static (MarketState State, long Generation) Start()
    {
        var state = new MarketState(new FixedTime());
        var gen = state.Begin(new WallpaperSettings(), null);
        state.Apply(gen, new CatalogEvent([Nvidia, Xiaomi]));
        return (state, gen);
    }

    private static Quote Tick(decimal price, DateTimeOffset at) =>
        new("NVDA", price, null, null, at, at, Source, "push", "unknown", "premarket");
    private static Quote Snapshot(MarketState state) => Assert.Single(((BrowserSnapshot)state.Drain(true)!).Quotes);
    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Monday.AddHours(2);
    }
}
