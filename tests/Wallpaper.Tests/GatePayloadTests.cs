using System.Text.Json;
using Wallpaper.Providers.Gate;
using Xunit;

namespace Wallpaper.Tests;

public sealed class GatePayloadTests
{
    [Fact]
    public void JoinsNativeStockCatalogToExactReturnedCrossExSymbol()
    {
        using var rules = JsonDocument.Parse("""
            [
              {"symbol":"HK_STOCK_01810_USDT","exchange_type":"HK","business_type":"STOCK","state":"live"},
              {"symbol":"HK_FUTURE_09866_USDT","exchange_type":"HK","business_type":"FUTURE","state":"live"},
              {"symbol":"HK_STOCK_00700_USDT","exchange_type":"HK","business_type":"STOCK","state":"suspend"},
              {"symbol":"HK_STOCK_09988_USDT","exchange_type":"HK","business_type":"STOCK","state":"live"}
            ]
            """);
        using var stocks = JsonDocument.Parse("""
            {"data":{"total_page":1,"list":[
              {"symbol":"01810","exchange":"hk","asset_type":"STOCK","quote_currency":"HKD","symbol_desc":"Xiaomi","trade_status":"open"},
              {"symbol":"09866","exchange":"hk","asset_type":"STOCK","quote_currency":"HKD"},
              {"symbol":"00700","exchange":"hk","asset_type":"STOCK","quote_currency":"HKD"},
              {"symbol":"09988","exchange":"hk","asset_type":"STOCK","quote_currency":"USDT"}
            ]}}
            """);
        var (_, rows) = GatePayload.ReadStocks(stocks.RootElement, "HK", GatePayload.ReadRules(rules.RootElement));
        var row = Assert.Single(rows);
        Assert.Equal("1810.HK", row.Instrument.Symbol);
        Assert.Equal("HK_STOCK_01810_USDT", row.Instrument.ProviderSymbol);
        Assert.Equal("HKD", row.Instrument.Currency);
        Assert.Equal("regular", row.Session);
    }

    [Fact]
    public void TickerDoesNotUseOpenPriceOrRollingVolumeAsSessionMetrics()
    {
        using var payload = JsonDocument.Parse("""
            {"s":"US_STOCK_NVDA_USDT","lp":"110.25","o":"109.0","v":"420","ts":1795392000000}
            """);
        var received = DateTimeOffset.FromUnixTimeMilliseconds(1795392000030);
        var quote = Assert.IsType<Wallpaper.Core.Quote>(GatePayload.ReadTicker(payload.RootElement, "NVDA", received,
            null, "premarket", initial: true));
        Assert.Equal(110.25m, quote.Price);
        Assert.Null(quote.PreviousClose);
        Assert.Null(quote.Volume);
        Assert.Equal("snapshot", quote.Transport);
        Assert.Equal("unknown", quote.Latency);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1795392000000), quote.MarketTime);
    }

    [Fact]
    public void CandleParsesBucketTimeAndNativeCloseWithOptionalVolume()
    {
        using var payload = JsonDocument.Parse("""
            {"s":"HK_STOCK_01810_USDT","o":"41","h":"43","l":"40","c":"42.10","v":"","t":1795392000000,"T":1795392059999,"x":true}
            """);
        var update = GatePayload.ReadCandle(payload.RootElement);
        Assert.NotNull(update);
        Assert.Equal(42.10m, update.Value.Candle.Close);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1795392000000), update.Value.Candle.Time);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1795392059999), update.Value.End);
        Assert.Null(update.Value.Candle.Volume);
        Assert.True(update.Value.Closed);
    }

    [Fact]
    public void SessionPollMatchesNativeMarketAndLeavesUndocumentedStatusesUnknown()
    {
        using var payload = JsonDocument.Parse("""
            {"data":{"list":[
                {"symbol":"01810","exchange":"hk","quote_currency":"HKD","trade_status":"open"},
                {"symbol":"09866","exchange":"hk","quote_currency":"HKD","trade_status":"gt_lp"},
                {"symbol":"00700","exchange":"hk","quote_currency":"USDT","trade_status":"open"}
            ]}}
            """);
        GateInstrument[] instruments =
        [
            new(new("1810.HK", "Xiaomi", "HK", "HKD"), "01810", null),
            new(new("9866.HK", "NIO", "HK", "HKD"), "09866", null),
            new(new("0700.HK", "Tencent", "HK", "HKD"), "00700", null)
        ];

        var sessions = GatePayload.ReadSessions(payload.RootElement, instruments);
        Assert.Equal("regular", sessions["1810.HK"]);
        Assert.Null(sessions["9866.HK"]);
        Assert.Null(sessions["0700.HK"]);
    }

    [Fact]
    public void RejectsMateriallyFutureTickerTimestampBeforeTheProviderCanUseItForOrdering()
    {
        using var payload = JsonDocument.Parse("""{"lp":"110.25","ts":1795395600000}""");
        var received = DateTimeOffset.FromUnixTimeMilliseconds(1795392000000);
        Assert.Null(GatePayload.ReadTicker(payload.RootElement, "NVDA", received, null, null, initial: false));
    }

    [Theory]
    [InlineData("{\"lp\":\"0\",\"ts\":1795392000000}")]
    [InlineData("{\"lp\":\"2.15\",\"ts\":1795392000}")]
    public void InvalidPriceOrWrongTimeUnitCannotPublishAQuote(string message)
    {
        using var payload = JsonDocument.Parse(message);
        Assert.Null(GatePayload.ReadTicker(payload.RootElement, "NVDA", DateTimeOffset.UtcNow, null, null, initial: false));
    }
}
