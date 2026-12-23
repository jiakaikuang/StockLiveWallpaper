using Wallpaper.Core;

namespace Wallpaper.Tests;

public sealed class MarketRenderingTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-04T10:00:00Z");
    private static readonly WallpaperSettings Settings = new() { Watchlist = ["NVDA", "AMD"] };

    private static QuoteEvent Price(string symbol, int minute, decimal price, int second = 0)
    {
        var at = Start.AddMinutes(minute).AddSeconds(second);
        return new QuoteEvent(new Quote(symbol, price, null, null, at, at,
            GateQuoteSources.Ticker, "push", "unknown", "regular"));
    }

    [Fact]
    public void SuspendedMarketKeepsOnlyRollingHistoryAndStillFlushesTheCache()
    {
        var state = new MarketState();
        var generation = state.Begin(Settings, null);
        var initial = Assert.IsType<BrowserSnapshot>(state.Drain());
        state.Apply(generation, Price("NVDA", 0, 1));
        state.SetRenderingSuspended(true);
        state.Apply(generation, new ConnectionEvent("connected", "test"));
        for (var i = 1; i <= 600; i++)
            state.Apply(generation, Price("NVDA", i, i + 1));
        Assert.Null(state.Drain());
        Assert.Null(state.Drain(requestSnapshot: true));
        var cache = Assert.IsType<MarketCacheChanges>(state.GetCacheChanges());
        var cached = Assert.Single(cache.Series);
        Assert.Equal(480, cached.Points.Length);
        Assert.Equal(Start.AddMinutes(121).ToUnixTimeSeconds(), cached.KeepFrom);
        Assert.Equal(601m, Assert.Single(cache.Quotes).Price);
        state.ConfirmCacheChanges(cache);
        Assert.False(state.HasCacheChanges);

        state.Apply(generation, Price("NVDA", 600, 602m, 10));
        state.Apply(generation, new SessionsEvent(new Dictionary<string, string?> { ["NVDA"] = "postmarket" }));
        state.SetRenderingSuspended(false);
        Assert.True(state.HasCacheChanges);
        var resumed = Assert.IsType<BrowserSnapshot>(state.Drain());
        Assert.Equal(initial.Sequence + 1, resumed.Sequence);
        Assert.Equal("connected", resumed.Connection.Code);
        Assert.Equal("postmarket", Assert.Single(resumed.Quotes).Session);
        Assert.Equal(480, resumed.Series.Length);
        Assert.Equal(122m, resumed.Series[0].Price);
        Assert.Equal(122m, resumed.TrendStarts!["NVDA"]);
        Assert.Equal(602m, resumed.Series[^1].Price);
        Assert.Equal(40, resumed.Trends!["NVDA"].Length);
        Assert.Equal(562m, resumed.Trends["NVDA"][0]);
        Assert.Equal(602m, resumed.Trends["NVDA"][^1]);
        Assert.Null(state.Drain());
        state.Apply(generation, Price("NVDA", 600, 603m, 20));
        Assert.Equal(603m, Assert.Single(Assert.IsType<BrowserDelta>(state.Drain()).Points).Price);
    }

    [Fact]
    public void ResumingAcrossAProviderRestartAndDayBoundaryPublishesOnlyLatestDay()
    {
        var state = new MarketState(new Clock(Start.AddDays(1)));
        var original = state.Begin(Settings, null);
        state.Apply(original, Price("NVDA", 0, 35));
        state.Drain();
        state.SetRenderingSuspended(true);
        var next = state.Begin(Settings, null);
        state.Apply(next, Price("NVDA", 1440, 45));
        state.Apply(original, Price("NVDA", 1441, 1000));
        state.SetRenderingSuspended(true);
        Assert.Null(state.Drain(true));
        state.SetRenderingSuspended(false);
        var snapshot = Assert.IsType<BrowserSnapshot>(state.Drain());
        Assert.Equal(45m, Assert.Single(snapshot.Series).Price);
        Assert.Equal(45m, Assert.Single(snapshot.Quotes).Price);
        state.SetRenderingSuspended(false);
        Assert.Null(state.Drain());
    }

    [Fact]
    public void SortingAndChangingPrimaryReusesTheSameMarketGenerationAndHistory()
    {
        var state = new MarketState();
        var generation = state.Begin(Settings, null);
        state.Apply(generation, Price("NVDA", 0, 10));
        state.Apply(generation, Price("AMD", 0, 20));
        state.Drain();
        state.SetSettings(Settings with { Watchlist = ["AMD", "NVDA"], PrimarySymbol = "AMD" });
        state.Apply(generation, Price("AMD", 1, 21));
        var updated = Assert.IsType<BrowserSnapshot>(state.Drain());
        Assert.Equal(["AMD", "NVDA"], updated.Settings.Watchlist);
        Assert.Equal([20m, 21m], updated.Series.Select(p => p.Price));
        Assert.Equal(10m, Assert.Single(updated.Trends!["NVDA"]));
        Assert.Null(state.Drain());
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
