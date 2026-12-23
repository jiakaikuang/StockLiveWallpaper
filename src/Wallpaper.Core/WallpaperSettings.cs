namespace Wallpaper.Core;

public sealed record WallpaperSettings
{
    public static readonly IReadOnlyList<Instrument> Defaults = Array.AsReadOnly<Instrument>([
        new("NVDA", "英伟达", "US", "USD"), new("INTC", "英特尔", "US", "USD"),
        new("AMD", "超威半导体", "US", "USD"), new("TSLA", "特斯拉", "US", "USD"),
        new("AAPL", "苹果", "US", "USD"), new("MSFT", "微软", "US", "USD"),
        new("GOOGL", "谷歌", "US", "USD"), new("META", "Meta", "US", "USD"),
        new("AMZN", "亚马逊", "US", "USD"), new("AVGO", "博通", "US", "USD"),
        new("TSM", "台积电", "US", "USD"), new("MU", "美光科技", "US", "USD"),
        new("1810.HK", "小米集团", "HK", "HKD"), new("9866.HK", "蔚来", "HK", "HKD"),
        new("2015.HK", "理想汽车", "HK", "HKD"), new("9868.HK", "小鹏汽车", "HK", "HKD"),
        new("0700.HK", "腾讯控股", "HK", "HKD"), new("9988.HK", "阿里巴巴", "HK", "HKD"),
        new("1211.HK", "比亚迪", "HK", "HKD"), new("0981.HK", "中芯国际", "HK", "HKD")
    ]);

    public string[] Watchlist { get; init; } = Defaults.Select(x => x.Symbol).ToArray();
    public string PrimarySymbol { get; init; } = "NVDA";
    public string Theme { get; init; } = "terminal";
    public string Palette { get; init; } = "china";
    public string Language { get; init; } = "zh-CN";
    public int IconSpace { get; init; } = 14;
    public string Provider { get; init; } = "gate";

    public WallpaperSettings Normalize()
    {
        var symbols = (Watchlist ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().ToUpperInvariant())
            .Where(x => x.Length <= 24 && x.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))
            .Distinct(StringComparer.Ordinal)
            .Take(50)
            .ToArray();
        var primary = PrimarySymbol?.Trim().ToUpperInvariant();
        return this with
        {
            Watchlist = symbols,
            PrimarySymbol = symbols.Contains(primary) ? primary! : symbols.FirstOrDefault() ?? "",
            Theme = Theme == "minimal" ? "minimal" : "terminal",
            Palette = Palette == "international" ? "international" : "china",
            Language = Language == "en-US" ? "en-US" : "zh-CN",
            IconSpace = Math.Clamp(IconSpace, 0, 30),
            Provider = Provider == "demo" ? "demo" : "gate"
        };
    }
}
