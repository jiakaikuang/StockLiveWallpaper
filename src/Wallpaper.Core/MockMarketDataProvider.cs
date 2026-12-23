namespace Wallpaper.Core;

public sealed class MockMarketDataProvider : IMarketDataProvider
{
    public string Name => "Demo";

    public async Task RunAsync(IReadOnlyList<string> watchlist, Action<MarketEvent> publish, CancellationToken cancellationToken)
    {
        publish(new CatalogEvent(WallpaperSettings.Defaults));
        publish(new ConnectionEvent("demo", "demo"));
        var now = DateTimeOffset.UtcNow;
        var instruments = WallpaperSettings.Defaults.Select((instrument, index) => (instrument.Symbol, Index: index))
            .Where(entry => watchlist.Contains(entry.Symbol)).ToArray();
        foreach (var (symbol, index) in instruments)
        {
            for (var minute = 70; minute >= 1; minute--)
            {
                var previous = now.AddMinutes(-minute);
                var price = DemoPrice(index, previous.ToUnixTimeSeconds());
                publish(new CandleEvent(symbol, "1m", new Candle(previous, price, price, price, price, null)));
            }
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            now = DateTimeOffset.UtcNow;
            foreach (var (symbol, index) in instruments)
            {
                publish(new QuoteEvent(new Quote(symbol, DemoPrice(index, now.ToUnixTimeSeconds()), Baseline(index),
                    null, now, now, Name, "demo", "demo", "unknown")));
            }
        }
        while (await timer.WaitForNextTickAsync(cancellationToken));
    }

    private static decimal Baseline(int index) => 18m + (index * 379 % 810) / 4m;

    private static decimal DemoPrice(int index, long time)
    {
        var phase = time % 8_643 + index * 230;
        var cycle = Math.Sin(phase / 714d) * 1.8 + Math.Sin(phase / 152d) * 0.42;
        return decimal.Round(Baseline(index) * (1m + (decimal)cycle / 100m), 2);
    }
}
