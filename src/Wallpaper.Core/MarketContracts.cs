namespace Wallpaper.Core;

public interface IMarketDataProvider
{
    string Name { get; }

    Task RunAsync(IReadOnlyList<string> watchlist, Action<MarketEvent> publish, CancellationToken cancellationToken);
}

public abstract record MarketEvent;
public sealed record ConnectionEvent(string Code, string Detail) : MarketEvent;
public sealed record CatalogEvent(IReadOnlyList<Instrument> Instruments) : MarketEvent;
public sealed record SessionsEvent(IReadOnlyDictionary<string, string?> Sessions) : MarketEvent;
public sealed record QuoteEvent(Quote Quote) : MarketEvent;
public sealed record CandleEvent(string Symbol, string Interval, Candle Candle) : MarketEvent;

public sealed record Instrument(string Symbol, string Name, string Market, string Currency, string? ProviderSymbol = null);

public static class GateQuoteSources
{
    public const string Ticker = "Gate CrossEx · ticker";
    public const string MinuteCandle = "Gate CrossEx · 1m K线";
}

public sealed record PreMarketQuote(decimal Price, DateTimeOffset AsOf, string Source, decimal? PreviousClose);

public sealed record Quote(
    string Symbol,
    decimal Price,
    decimal? PreviousClose,
    decimal? Volume,
    DateTimeOffset? MarketTime,
    DateTimeOffset ReceivedAt,
    string Source,
    string Transport,
    string Latency,
    string? Session = null,
    DateTimeOffset? ObservationTime = null,
    DateTimeOffset? ChartTime = null,
    PreMarketQuote? PreMarket = null);

public sealed record Candle(DateTimeOffset Time, decimal Open, decimal High, decimal Low, decimal Close, decimal? Volume);
