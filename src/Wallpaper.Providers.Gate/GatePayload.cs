using System.Globalization;
using System.Text.Json;
using Wallpaper.Core;

namespace Wallpaper.Providers.Gate;

internal sealed record GateInstrument(Instrument Instrument, string NativeCode, string? Session);

internal static class GatePayload
{
    internal const string TickerSource = GateQuoteSources.Ticker;
    internal const string CandleSource = GateQuoteSources.MinuteCandle;

    internal static Dictionary<(string Market, string Type, string Symbol), string> ReadRules(JsonElement root)
    {
        var rules = new Dictionary<(string, string, string), string>();
        foreach (var row in root.EnumerateArray())
        {
            var market = Text(row, "exchange_type");
            var type = Text(row, "business_type");
            var id = Text(row, "symbol");
            if (market is not ("US" or "HK") || type is not ("STOCK" or "ETF") ||
                id is null || Text(row, "state") != "live")
                continue;

            var parts = id.Split('_');
            if (parts.Length != 4 || parts[0] != market || parts[1] != type ||
                string.IsNullOrEmpty(parts[2]) || parts[3] != "USDT")
                continue;

            rules.TryAdd((market, type, parts[2]), id);
        }
        return rules;
    }

    internal static (int PageCount, IReadOnlyList<GateInstrument> Rows) ReadStocks(JsonElement root,
        string market, IReadOnlyDictionary<(string Market, string Type, string Symbol), string> rules)
    {
        var currency = market == "US" ? "USD" : "HKD";
        var data = root.GetProperty("data");
        var stocks = new List<GateInstrument>();
        foreach (var row in data.GetProperty("list").EnumerateArray())
        {
            var code = Text(row, "symbol");
            var type = Text(row, "asset_type");
            if (code is null || type is null || Text(row, "quote_currency") != currency ||
                !string.Equals(Text(row, "exchange"), market, StringComparison.OrdinalIgnoreCase) ||
                !rules.TryGetValue((market, type, code), out var id))
                continue;

            var symbol = market == "HK" ? $"{code.TrimStart('0').PadLeft(4, '0')}.HK" : code;
            var name = Text(row, "symbol_desc");
            stocks.Add(new(new Instrument(symbol, string.IsNullOrWhiteSpace(name) ? symbol : name,
                market, currency, id), code, ReadSession(row)));
        }
        return (data.GetProperty("total_page").GetInt32(), stocks);
    }

    internal static Dictionary<string, string?> ReadSessions(JsonElement root, IReadOnlyList<GateInstrument> instruments)
    {
        var byCode = instruments.ToDictionary(row => row.NativeCode, StringComparer.Ordinal);
        var sessions = instruments.ToDictionary(row => row.Instrument.Symbol, _ => (string?)null, StringComparer.Ordinal);
        foreach (var row in root.GetProperty("data").GetProperty("list").EnumerateArray())
        {
            var code = Text(row, "symbol");
            if (code is null || !byCode.TryGetValue(code, out var known) ||
                !string.Equals(Text(row, "exchange"), known.Instrument.Market, StringComparison.OrdinalIgnoreCase) ||
                Text(row, "quote_currency") != known.Instrument.Currency)
                continue;
            sessions[known.Instrument.Symbol] = ReadSession(row);
        }
        return sessions;
    }

    private static string? ReadSession(JsonElement row) => Text(row, "trade_status") switch
    {
        "pre_market" => "premarket",
        "open" => "regular",
        "post_market" => "postmarket",
        _ => null
    };

    internal static Quote? ReadTicker(JsonElement result, string symbol, DateTimeOffset received, DateTimeOffset? frameTime,
        string? session, bool initial)
    {
        if (Positive(result, "lp") is not decimal price || Milliseconds(result, "ts") is not { } marketTime ||
            !MarketState.IsReasonableFeedTime(marketTime, received))
            return null;

        // Gate exposes rolling volume on ticker. Do not label it as session volume.
        return new Quote(symbol, price, null, null, marketTime, received, TickerSource,
            initial ? "snapshot" : "push", "unknown", session, frameTime);
    }

    internal static (Candle Candle, DateTimeOffset End, bool Closed)? ReadCandle(JsonElement result)
    {
        if (Milliseconds(result, "t") is not { } start || Milliseconds(result, "T") is not { } end || end < start ||
            Positive(result, "o") is not decimal open || Positive(result, "h") is not decimal high ||
            Positive(result, "l") is not decimal low || Positive(result, "c") is not decimal close ||
            high < Math.Max(open, close) || low > Math.Min(open, close))
            return null;

        var closed = result.TryGetProperty("x", out var flag) &&
            (flag.ValueKind == JsonValueKind.True || flag.ValueKind == JsonValueKind.Number && flag.TryGetInt32(out var number) && number == 1);
        return (new Candle(start, open, high, low, close, Positive(result, "v")), end, closed);
    }

    internal static DateTimeOffset? Milliseconds(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return null;
        var parsed = long.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var epoch);
        if (!parsed || epoch is < 946684800000 or > 4102444800000) return null;
        return DateTimeOffset.FromUnixTimeMilliseconds(epoch);
    }

    internal static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static decimal? Positive(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value) &&
            decimal.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number > 0)
            return number;
        return null;
    }
}
