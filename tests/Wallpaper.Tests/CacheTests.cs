using System.Text.Json;
using Microsoft.Data.Sqlite;
using Wallpaper.Core;
using Wallpaper.Storage;

namespace Wallpaper.Tests;

public sealed class CacheTests : IDisposable
{
    private static readonly DateTimeOffset Time = DateTimeOffset.Parse("2025-12-04T17:20:00Z");
    private static readonly long Minute = Time.ToUnixTimeSeconds();
    private static readonly Instrument Nvidia = new("NVDA", "NVIDIA", "US", "USD", "provider-nvda");
    private static readonly Instrument Intel = new("INTC", "Intel", "US", "USD", "provider-intc");
    private readonly string _directory = Directory.CreateTempSubdirectory("wallpaper-cache-test-").FullName;

    [Fact]
    public void MigratesLegacyCacheAndUpdatesOnlyChangedSymbolsAndMinutes()
    {
        using (var connection = Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE market_cache (id INTEGER PRIMARY KEY CHECK(id = 1), payload TEXT NOT NULL);
                INSERT INTO market_cache (id, payload) VALUES (1, $payload);
                """;
            command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(
                new MarketCache([Nvidia, Intel], [QuoteAt("NVDA", 100m), QuoteAt("INTC", 22m)],
                    [new CachedSeries("NVDA", [new ChartPoint(Minute - 60, 98m), new ChartPoint(Minute, 100m)]),
                     new CachedSeries("INTC", [new ChartPoint(Minute, 22m)])]), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            command.ExecuteNonQuery();
        }

        var storage = new LocalStorage(_directory);
        var filtered = storage.ReadCache(["NVDA"])!;
        Assert.Equal(2, filtered.Instruments.Length);
        Assert.Null(Assert.Single(filtered.Quotes).Session);
        Assert.Equal(2, Assert.Single(filtered.Series).Points.Length);

        const decimal exactPrice = 101.2345678901234567890123456m;
        storage.WriteCache(new MarketCacheChanges(null, [QuoteAt("NVDA", exactPrice)],
            [new CachedSeriesChanges("NVDA", [new ChartPoint(Minute, exactPrice), new ChartPoint(Minute + 60, 102m)], Minute)]));

        var restored = new LocalStorage(_directory).ReadCache()!;
        Assert.Equal([Nvidia, Intel], restored.Instruments);
        Assert.Equal(exactPrice, restored.Quotes.Single(x => x.Symbol == "NVDA").Price);
        Assert.Equal(22m, restored.Quotes.Single(x => x.Symbol == "INTC").Price);
        Assert.Equal([new ChartPoint(Minute, exactPrice), new ChartPoint(Minute + 60, 102m)],
            restored.Series.Single(x => x.Symbol == "NVDA").Points);
        Assert.Equal(new ChartPoint(Minute, 22m), Assert.Single(restored.Series.Single(x => x.Symbol == "INTC").Points));
        using var check = Open();
        using var noLegacy = check.CreateCommand();
        noLegacy.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'market_cache'";
        Assert.Equal(0L, noLegacy.ExecuteScalar());
    }

    [Fact]
    public void AWriteFailureRollsBackTheWholeBatch()
    {
        var storage = new LocalStorage(_directory);
        storage.WriteCache(new MarketCacheChanges([Nvidia], [QuoteAt("NVDA", 100m)], []));
        using var connection = Open();
        using var trigger = connection.CreateCommand();
        trigger.CommandText = """
            CREATE TRIGGER reject_point BEFORE INSERT ON market_points
            BEGIN SELECT RAISE(ABORT, 'injected write failure'); END;
            """;
        trigger.ExecuteNonQuery();

        Assert.Throws<SqliteException>(() => storage.WriteCache(new MarketCacheChanges([Nvidia, Intel], [QuoteAt("NVDA", 101m)],
            [new CachedSeriesChanges("NVDA", [new ChartPoint(Minute, 101m)], null)])));

        var restored = storage.ReadCache()!;
        Assert.Equal(Nvidia, Assert.Single(restored.Instruments));
        Assert.Equal(100m, Assert.Single(restored.Quotes).Price);
        Assert.Empty(restored.Series);
    }

    [Fact]
    public void CommitKeepsNewerPendingUpdatesAndOnlySavesTheLatestMinuteRevision()
    {
        var state = new MarketState();
        var generation = state.Begin(new WallpaperSettings(), null);
        state.Apply(generation, new CatalogEvent([Nvidia, Intel]));
        state.Apply(generation, new QuoteEvent(QuoteAt("NVDA", 100m)));
        state.Apply(generation, new QuoteEvent(QuoteAt("INTC", 20m)));
        var writing = state.GetCacheChanges()!;

        state.Apply(generation, new QuoteEvent(QuoteAt("NVDA", 101m) with { ObservationTime = Time.AddSeconds(1) }));
        state.Apply(generation, new QuoteEvent(QuoteAt("NVDA", 102m) with { ObservationTime = Time.AddSeconds(2) }));
        state.ConfirmCacheChanges(writing);

        var pending = state.GetCacheChanges()!;
        Assert.Null(pending.Instruments);
        Assert.Equal(102m, Assert.Single(pending.Quotes).Price);
        Assert.Equal(102m, Assert.Single(Assert.Single(pending.Series).Points).Price);
        state.ConfirmCacheChanges(pending);
        Assert.False(state.HasCacheChanges);
        Assert.Null(state.GetCacheChanges());
    }

    [Fact]
    public void RestartReusesGateDataAndNeverMarksRestoredOrDemoDataForWrite()
    {
        var state = new MarketState();
        var settings = new WallpaperSettings();
        var cache = new MarketCache([Nvidia], [QuoteAt("NVDA", 100m)], [new CachedSeries("NVDA", [new ChartPoint(Minute, 100m)])]);
        state.Begin(settings, cache);
        Assert.False(state.HasCacheChanges);
        state.Begin(settings, null);
        Assert.Equal("cache", Assert.Single(Assert.IsType<BrowserSnapshot>(state.Drain()).Quotes).Transport);

        var demo = state.Begin(settings with { Provider = "demo" }, null);
        state.Apply(demo, new QuoteEvent(QuoteAt("NVDA", 300m) with { Transport = "demo" }));
        Assert.False(state.HasCacheChanges);
        state.Begin(settings, null);
        var restored = Assert.IsType<BrowserSnapshot>(state.Drain());
        Assert.Equal(100m, Assert.Single(restored.Quotes).Price);
        Assert.Equal(100m, Assert.Single(restored.Series).Price);
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_directory, "market-cache.sqlite3"), Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    private static Quote QuoteAt(string symbol, decimal price) => new(symbol, price, null, null, Time, Time.AddSeconds(1),
        "Gate CrossEx", "push", "unknown");

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
