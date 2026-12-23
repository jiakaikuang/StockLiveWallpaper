using Wallpaper.Core;

namespace Wallpaper.Settings;

// Observe the same batches sent to WebView2, only during an explicit verification run.
internal sealed class LiveFrameCheck
{
    private ChartPoint? _lastPoint;
    private DateTimeOffset? _connectedAt;
    private DateTimeOffset? _lastReceipt;
    private Quote? _displayedQuote;
    public int SourceQuotes { get; private set; }
    public int PriceAndChartChecks { get; private set; }
    public int PriceAndChartDifferences { get; private set; }
    public int QuotesAfterFiveMinutes { get; private set; }
    public int KnownSessionsAfterFiveMinutes { get; private set; }
    public string? LastSession { get; private set; }
    public decimal? LastPrice => _displayedQuote?.Price;
    public DateTimeOffset? LastPriceTime => _displayedQuote?.MarketTime ?? _displayedQuote?.ChartTime;
    public DateTimeOffset? LastPreMarketTime => _displayedQuote?.PreMarket?.AsOf;

    public void Observe(object frame, string primary)
    {
        Quote[] quotes;
        ConnectionEvent? connection;
        bool chartChanged;
        if (frame is BrowserSnapshot snapshot)
        {
            quotes = snapshot.Quotes;
            connection = snapshot.Connection;
            _lastPoint = snapshot.Series.LastOrDefault();
            _displayedQuote = null;
            chartChanged = true;
        }
        else if (frame is BrowserDelta delta)
        {
            quotes = delta.Quotes;
            connection = delta.Connection;
            chartChanged = delta.Points.Length > 0;
            if (chartChanged) _lastPoint = delta.Points[^1];
        }
        else return;

        if (connection?.Code == "connected") _connectedAt ??= DateTimeOffset.UtcNow;
        else if (connection is not null) _connectedAt = null;
        var primaryQuote = quotes.FirstOrDefault(q => q.Symbol == primary);
        if (primaryQuote is not null) _displayedQuote = primaryQuote;
        if ((primaryQuote is not null || chartChanged) && _displayedQuote is { } displayed && _lastPoint is not null)
        {
            PriceAndChartChecks++;
            if (displayed.Price != _lastPoint.Price) PriceAndChartDifferences++;
        }
        if (primaryQuote is null) return;
        LastSession = primaryQuote.Session;
        if (primaryQuote.Transport is not ("push" or "snapshot") || primaryQuote.ReceivedAt == _lastReceipt) return;
        _lastReceipt = primaryQuote.ReceivedAt;
        SourceQuotes++;
        if (_connectedAt.HasValue && primaryQuote.ReceivedAt - _connectedAt.Value >= TimeSpan.FromMinutes(5))
        {
            QuotesAfterFiveMinutes++;
            if (primaryQuote.Session is not null) KnownSessionsAfterFiveMinutes++;
        }
    }
}
