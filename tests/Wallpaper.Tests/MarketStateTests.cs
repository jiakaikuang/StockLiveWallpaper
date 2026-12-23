using Wallpaper.Core;
using Wallpaper.Storage;

namespace Wallpaper.Tests;

public sealed class MarketStateTests
{
    private static readonly DateTimeOffset MarketTime = DateTimeOffset.Parse("2026-12-04T05:40:00Z");

    [Fact]
    public void AnUpdateOnlySendsAffectedQuoteAndPrimarySeriesPoint()
    {
        var state = new MarketState();
        var generation = state.Begin(new WallpaperSettings(), null);
        Assert.IsType<BrowserSnapshot>(state.Drain());

        state.Apply(generation, new QuoteEvent(TestQuote(110m)));
        var delta = Assert.IsType<BrowserDelta>(state.Drain());
        Assert.Equal("NVDA", Assert.Single(delta.Quotes).Symbol);
        Assert.Equal(110m, Assert.Single(delta.Points).Price);
        Assert.Null(delta.Connection);
        Assert.Null(state.Drain());
    }

    [Fact]
    public void DuplicateOlderAndCancelledGenerationFramesAreIgnored()
    {
        var state = new MarketState();
        var generation = state.Begin(new WallpaperSettings(), null);
        var quote = TestQuote(111m);
        state.Apply(generation, new QuoteEvent(quote));
        state.Drain();
        state.Apply(generation, new QuoteEvent(quote with { ReceivedAt = quote.ReceivedAt.AddSeconds(2) }));
        state.Apply(generation, new QuoteEvent(quote with { MarketTime = MarketTime.AddSeconds(-1), Price = 109m }));
        state.Apply(generation - 1, new QuoteEvent(quote with { Price = 105m }));
        Assert.Null(state.Drain());
    }

    [Fact]
    public void AnObservedCandleUpdateDoesNotBecomeALastTradeTimestamp()
    {
        var state = new MarketState();
        var generation = state.Begin(new WallpaperSettings(), null);
        state.Apply(generation, new QuoteEvent(TestQuote(111m)));
        state.Drain();
        state.Apply(generation, new QuoteEvent(TestQuote(112m) with
        {
            MarketTime = null, ObservationTime = MarketTime.AddSeconds(10), ChartTime = MarketTime, Source = "Gate 1m OHLC"
        }));

        var delta = Assert.IsType<BrowserDelta>(state.Drain());
        Assert.Null(Assert.Single(delta.Quotes).MarketTime);
        Assert.Equal(112m, Assert.Single(delta.Points).Price);
        Assert.Equal(MarketTime.ToUnixTimeSeconds(), Assert.Single(delta.Points).Time);
    }

    [Fact]
    public void OlderTickerAndHistoricalCandleCannotUndoAcceptedLivePriceOrPoint()
    {
        var state = new MarketState();
        var generation = state.Begin(new WallpaperSettings(), null);
        state.Apply(generation, new QuoteEvent(TestQuote(111m)));
        var candle = TestQuote(115m) with { MarketTime = null, ChartTime = MarketTime, ObservationTime = MarketTime.AddSeconds(15) };
        state.Apply(generation, new QuoteEvent(candle));
        state.Drain();

        state.Apply(generation, new QuoteEvent(TestQuote(113m) with { ObservationTime = MarketTime.AddSeconds(5) }));
        state.Apply(generation, new CandleEvent("NVDA", "1m", new Candle(MarketTime, 110m, 114m, 110m, 113m, null)));
        state.Apply(generation, new QuoteEvent(candle with { ChartTime = MarketTime.AddMinutes(-1), ObservationTime = MarketTime.AddSeconds(20) }));

        Assert.Null(state.Drain());
        var snapshot = Assert.IsType<BrowserSnapshot>(state.Drain(requestSnapshot: true));
        Assert.Equal(115m, Assert.Single(snapshot.Quotes).Price);
        Assert.Equal(115m, Assert.Single(snapshot.Series).Price);
    }

    [Fact]
    public void LaterTickerReplacesCandlePriceAndChartPointTogether()
    {
        var state = new MarketState();
        var generation = state.Begin(new WallpaperSettings(), null);
        var candle = TestQuote(115m) with { MarketTime = null, ChartTime = MarketTime, ObservationTime = MarketTime.AddSeconds(5) };
        state.Apply(generation, new QuoteEvent(candle));
        state.Drain();

        state.Apply(generation, new QuoteEvent(TestQuote(117m) with
        {
            MarketTime = MarketTime.AddSeconds(10), ReceivedAt = MarketTime.AddSeconds(11)
        }));

        var delta = Assert.IsType<BrowserDelta>(state.Drain());
        Assert.Equal(117m, Assert.Single(delta.Quotes).Price);
        Assert.Equal(117m, Assert.Single(delta.Points).Price);
    }

    [Theory]
    [InlineData("NVDA", "2026-12-03T20:59:00Z", "2026-12-04T14:30:00Z")]
    [InlineData("0700.HK", "2026-12-04T07:59:00Z", "2026-12-05T01:30:00Z")]
    public void ChartStartsOverWhenExchangeLocalDateAdvances(string symbol, string previous, string current)
    {
        var state = new MarketState();
        var generation = state.Begin(new WallpaperSettings { PrimarySymbol = symbol }, null);
        var oldTime = DateTimeOffset.Parse(previous);
        var newTime = DateTimeOffset.Parse(current);
        var oldQuote = TestQuote(111m) with { Symbol = symbol, MarketTime = oldTime, ReceivedAt = oldTime };
        state.Apply(generation, new QuoteEvent(oldQuote));
        state.Drain();
        state.Apply(generation, new QuoteEvent(oldQuote with { Price = 118m, MarketTime = newTime, ReceivedAt = newTime }));
        state.Apply(generation, new CandleEvent(symbol, "1m", new Candle(oldTime.AddMinutes(1), 110m, 110m, 110m, 110m, null)));

        var snapshot = Assert.IsType<BrowserSnapshot>(state.Drain());
        Assert.Equal(118m, Assert.Single(snapshot.Series).Price);
        Assert.Equal(118m, snapshot.TrendStarts![symbol]);
        Assert.Equal(newTime.ToUnixTimeSeconds(), Assert.Single(snapshot.Series).Time);
    }

    [Fact]
    public void FutureTimestampsCannotPoisonLiveOrderingOrRestore()
    {
        var state = new MarketState(new FrozenTime(MarketTime));
        var future = MarketTime.AddHours(25);
        var badQuote = TestQuote(999m) with { MarketTime = future, ObservationTime = future };
        var cache = new MarketCache([], [badQuote], [new CachedSeries("NVDA", [new ChartPoint(future.ToUnixTimeSeconds(), 999m)])]);
        var generation = state.Begin(new WallpaperSettings(), cache);
        state.Apply(generation, new QuoteEvent(badQuote));
        state.Apply(generation, new QuoteEvent(TestQuote(111m)));

        var snapshot = Assert.IsType<BrowserSnapshot>(state.Drain());
        Assert.Equal(111m, Assert.Single(snapshot.Quotes).Price);
        Assert.Equal(111m, Assert.Single(snapshot.Series).Price);
    }

    [Fact]
    public void SessionEventsOnlyChangeMetadataAndDoNotAdvanceQuoteReceiptTime()
    {
        var state = new MarketState();
        var generation = state.Begin(new WallpaperSettings(), null);
        var original = TestQuote(111m) with { Session = "premarket" };
        state.Apply(generation, new QuoteEvent(original));
        state.Drain();

        state.Apply(generation, new SessionsEvent(new Dictionary<string, string?> { ["NVDA"] = "regular" }));

        var delta = Assert.IsType<BrowserDelta>(state.Drain());
        Assert.Equal(original with { Session = "regular" }, Assert.Single(delta.Quotes));
        Assert.Empty(delta.Points);
    }

    [Fact]
    public void ChartHistoryIsSortedWhenAnEarlierCandleArrives()
    {
        var state = new MarketState();
        var generation = state.Begin(new WallpaperSettings(), null);
        state.Apply(generation, new QuoteEvent(TestQuote(111m)));
        state.Drain();
        state.Apply(generation, new CandleEvent("NVDA", "1m", new Candle(MarketTime.AddMinutes(-1), 110m, 110m, 110m, 110m, null)));
        var snapshot = Assert.IsType<BrowserSnapshot>(state.Drain());
        Assert.Equal([110m, 111m], snapshot.Series.Select(x => x.Price));
        Assert.Equal(snapshot.Series[0].Price, snapshot.TrendStarts!["NVDA"]);
    }

    [Fact]
    public void ShortWatchlistLinesCarryTheFirstRetainedPointEvenWhenOutsideTheirFortySamples()
    {
        var state = new MarketState();
        var settings = new WallpaperSettings { Watchlist = ["NVDA", "AMD"] };
        var generation = state.Begin(settings, null);
        for (var minute = 0; minute < 50; minute++)
        {
            var at = MarketTime.AddMinutes(minute);
            state.Apply(generation, new QuoteEvent(TestQuote(100m + minute) with { MarketTime = at, ReceivedAt = at }));
        }
        state.Apply(generation, new QuoteEvent(TestQuote(50m) with { Symbol = "AMD" }));
        var snapshot = Assert.IsType<BrowserSnapshot>(state.Drain());
        Assert.Equal(40, snapshot.Trends!["NVDA"].Length);
        Assert.Equal(110m, snapshot.Trends["NVDA"][0]);
        Assert.Equal(100m, snapshot.TrendStarts!["NVDA"]);
        Assert.Equal(snapshot.Series[0].Price, snapshot.TrendStarts["NVDA"]);

        var later = MarketTime.AddMinutes(50);
        state.Apply(generation, new QuoteEvent(TestQuote(140m) with { MarketTime = later, ReceivedAt = later }));
        var delta = Assert.IsType<BrowserDelta>(state.Drain());
        Assert.Equal(100m, Assert.Single(delta.TrendStarts!).Value);
        Assert.Equal(111m, Assert.Single(delta.Trends!).Value[0]);

        state.SetSettings(settings with { Theme = "minimal" });
        var minimal = Assert.IsType<BrowserSnapshot>(state.Drain());
        Assert.Null(minimal.Trends);
        Assert.Null(minimal.TrendStarts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HistoryOnlyFillsMinutesBeforeTheCurrentQuoteRegardlessOfArrivalOrder(bool historyFirst)
    {
        var state = new MarketState();
        var gen = state.Begin(new WallpaperSettings(), null);
        void History(int offset, decimal close) => state.Apply(gen, new CandleEvent("NVDA", "1m",
            new Candle(MarketTime.AddMinutes(offset), close, close, close, close, null)));
        void Price() => state.Apply(gen, new QuoteEvent(TestQuote(111m)));

        if (!historyFirst) Price();
        History(-1, 100m);
        History(0, 107m);
        History(5, 120m);
        if (historyFirst)
        {
            var before = Assert.IsType<BrowserSnapshot>(state.Drain(true));
            Assert.Empty(before.Quotes);
            Assert.Equal(120m, before.Series.Last().Price);
            Price();
        }
        var snapshot = Assert.IsType<BrowserSnapshot>(state.Drain());
        Assert.Equal([100m, 111m], snapshot.Series.Select(point => point.Price));
        Assert.Equal(snapshot.Series.Last().Price, Assert.Single(snapshot.Quotes).Price);
        Assert.Equal([100m, 111m], snapshot.Trends!["NVDA"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoringLegacySeriesUsesOnlyVerifiableQuoteTimesAndReconcilesTheFirstLivePrice(bool timed)
    {
        var state = new MarketState(new FrozenTime(MarketTime.AddMinutes(10)));
        var quote = TestQuote(111m) with
        {
            MarketTime = timed ? MarketTime : null, ReceivedAt = MarketTime.AddMinutes(9)
        };
        var minute = MarketTime.ToUnixTimeSeconds();
        var cached = new MarketCache([], [quote], [new CachedSeries("NVDA",
            [new(minute - 60, 99m), new(minute, 97m), new(minute + 300, 120m)])]);
        var gen = state.Begin(new WallpaperSettings(), cached);
        var restored = Assert.IsType<BrowserSnapshot>(state.Drain());
        Assert.Equal(111m, Assert.Single(restored.Quotes).Price);
        Assert.Equal(timed, restored.TrendStarts!.ContainsKey("NVDA"));
        if (timed) Assert.Equal([99m, 111m], restored.Series.Select(point => point.Price));
        else Assert.Empty(restored.Series);

        state.Apply(gen, new QuoteEvent(TestQuote(112m) with { MarketTime = MarketTime.AddSeconds(20), ReceivedAt = MarketTime.AddSeconds(21) }));
        var live = Assert.IsType<BrowserSnapshot>(state.Drain(true));
        Assert.Equal(112m, Assert.Single(live.Quotes).Price);
        Assert.Equal([99m, 112m], live.Series.Select(point => point.Price));
        Assert.Equal([99m, 112m], live.Trends!["NVDA"]);
        Assert.Equal(99m, live.TrendStarts!["NVDA"]);
    }

    [Fact]
    public void RestoredQuotesAreCacheAndAreNeverShownInDemo()
    {
        var state = new MarketState(new FrozenTime(MarketTime));
        var cache = new MarketCache([], [TestQuote(111m)], []);
        state.Begin(new WallpaperSettings(), cache);
        Assert.Equal("cache", Assert.Single(Assert.IsType<BrowserSnapshot>(state.Drain()).Quotes).Transport);
        state.Begin(new WallpaperSettings { Provider = "demo" }, cache);
        Assert.Empty(Assert.IsType<BrowserSnapshot>(state.Drain()).Quotes);
    }

    [Fact]
    public void SettingsNormalizeAndSurviveAtomicJsonWrite()
    {
        using var directory = new TestDirectory();
        var storage = new LocalStorage(directory.Path);
        storage.WriteSettings(new WallpaperSettings { Watchlist = [" nvda ", "NVDA", "0700.hk", "BAD/INPUT"], PrimarySymbol = "missing", IconSpace = 99 });
        var settings = storage.ReadSettings();
        Assert.Equal(["NVDA", "0700.HK"], settings.Watchlist);
        Assert.Equal("NVDA", settings.PrimarySymbol);
        Assert.Equal(30, settings.IconSpace);
        Assert.Single(Directory.GetFiles(directory.Path));
    }

    [Fact]
    public void AnUpdatedSqliteCacheCanBeLoadedAfterClosingAllHandles()
    {
        using var directory = new TestDirectory();
        var storage = new LocalStorage(directory.Path);
        Assert.Null(storage.ReadCache());
        storage.WriteCache(new MarketCacheChanges(null, [TestQuote(111m)], []));
        storage.WriteCache(new MarketCacheChanges(null, [TestQuote(119m)], []));
        Assert.Equal(119m, Assert.Single(storage.ReadCache()!.Quotes).Price);
    }

    private static Quote TestQuote(decimal price) => new("NVDA", price, null, null, MarketTime,
        MarketTime.AddMilliseconds(11), "Gate CrossEx", "push", "unknown");

    private sealed class FrozenTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("wallpaper-test-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
