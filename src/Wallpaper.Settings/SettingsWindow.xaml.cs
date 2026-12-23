using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using Wallpaper.Core;
using Wallpaper.Storage;

namespace Wallpaper.Settings;

public partial class SettingsWindow : Window
{
    private readonly WallpaperApp _app;
    private readonly ObservableCollection<Instrument> _watch = [];
    private Instrument[] _catalog = [];
    private string _primary = "";
    private string _language = "zh-CN";
    private bool _loaded;

    internal SettingsWindow(WallpaperApp app)
    {
        _app = app;
        InitializeComponent();
        Watchlist.ItemsSource = _watch;
        LoadDraft(app.Settings);
        RunAtLogin.IsChecked = StartupRegistration.IsEnabled();
        _loaded = true;
        RefreshCatalog(app.Catalog);
        SetStatus(app.DesktopStatus, app.ConnectionCode);
    }

    internal void SetStatus(string desktopStatus, string connection)
    {
        DeskStatus.Text = desktopStatus switch
        {
            "attached" => T("桌面壁纸已启用", "Desktop wallpaper active"),
            "preview" => T("预览模式", "Preview mode"),
            "paused" => T("桌面更新已暂停", "Desktop updates paused"),
            "auto-paused" => T("桌面已自动暂停", "Desktop automatically paused"),
            "covered" => T("桌面被遮挡，已降频", "Desktop covered, updates slowed"),
            "render-failed" => T("渲染已中断，请从托盘重新连接桌面", "Rendering stopped. Reconnect from the tray."),
            _ => T("正在寻找桌面渲染环境", "Waiting for the desktop host")
        };
        MarketStatus.Text = connection switch
        {
            "connected" => T("Gate 行情已连接", "Gate feed connected"),
            "reconnecting" => T("行情正在重连", "Reconnecting to feed"),
            "offline" => T("行情网络不可达", "Feed network unavailable"),
            "unavailable" => T("数据不可用", "Market data unavailable"),
            "demo" => T("演示模式", "Demo mode"),
            _ => T("正在连接行情", "Connecting to feed")
        };
    }

    internal void RefreshCatalog(Instrument[] catalog)
    {
        _catalog = catalog.Concat(WallpaperSettings.Defaults).DistinctBy(x => x.Symbol).ToArray();
        var selected = (Watchlist.SelectedItem as Instrument)?.Symbol;
        for (var index = 0; index < _watch.Count; index++)
        {
            var match = _catalog.FirstOrDefault(x => x.Symbol == _watch[index].Symbol);
            if (match is not null && match != _watch[index])
                _watch[index] = match;
        }
        Watchlist.SelectedItem = _watch.FirstOrDefault(x => x.Symbol == selected);
        UpdateSearch();
    }

    private string T(string zh, string en) => _language == "en-US" ? en : zh;

    private void LoadDraft(WallpaperSettings settings)
    {
        _language = settings.Language;
        _primary = settings.PrimarySymbol;
        _watch.Clear();
        foreach (var symbol in settings.Watchlist)
            _watch.Add(GetInstrument(symbol));

        ThemeBox.ItemsSource = new[] { new Option("terminal", T("专业终端", "Market terminal")), new("minimal", T("极简行情", "Minimal")) };
        PaletteBox.ItemsSource = new[] { new Option("china", T("中国模式 · 红涨绿跌", "China · Red rise, green fall")), new("international", T("国际模式 · 绿涨红跌", "International · Green rise, red fall")) };
        LanguageBox.ItemsSource = new[] { new Option("zh-CN", "简体中文"), new("en-US", "English") };
        SourceBox.ItemsSource = new[] { new Option("gate", "Gate CrossEx"), new("demo", T("演示 · 模拟行情", "Demo · Simulated prices")) };
        ThemeBox.SelectedValue = settings.Theme;
        PaletteBox.SelectedValue = settings.Palette;
        LanguageBox.SelectedValue = settings.Language;
        SourceBox.SelectedValue = settings.Provider;
        Icons.Value = settings.IconSpace;
        Subhead.Text = T("桌面壁纸与自选行情设置", "Desktop wallpaper and watchlist settings");
        WatchHeading.Text = T("自选股票", "Watchlist");
        SearchLabel.Text = T("搜索股票名称或代码", "Search by symbol or company");
        LookHeading.Text = T("壁纸外观", "Appearance");
        ThemeLabel.Text = T("壁纸布局", "Wallpaper layout");
        PaletteLabel.Text = T("涨跌颜色", "Price colors");
        LanguageLabel.Text = T("界面语言", "Language");
        SourceHeading.Text = T("行情数据源", "Market data source");
        SourceHint.Text = T("Gate 提供公开行情。可用市场与访问范围以 Gate 官方条款为准。", "Gate supplies public quotes. Market and regional availability are governed by Gate’s terms.");
        TermsButton.Content = T("查看 Gate 条款", "Gate terms");
        RunAtLogin.Content = T("在 Windows 登录后启动", "Start at Windows sign-in");
        ImportButton.Content = T("导入", "Import");
        ExportButton.Content = T("导出", "Export");
        PreviewButton.Content = T("预览", "Preview");
        SaveButton.Content = T("应用设置", "Apply changes");
        AddButton.Content = T("添加", "Add");
        RemoveButton.Content = T("移除", "Remove");
        UpButton.Content = T("上移", "Move up");
        DownButton.Content = T("下移", "Move down");
        PrimaryButton.Content = T("设为主图", "Set as chart");
        UpdateListLabel();
        Icons_Changed(null, null);
    }

    private WallpaperSettings ReadDraft() => new WallpaperSettings
    {
        Watchlist = _watch.Select(x => x.Symbol).ToArray(),
        PrimarySymbol = _primary,
        Theme = ThemeBox.SelectedValue as string ?? "terminal",
        Palette = PaletteBox.SelectedValue as string ?? "china",
        Language = LanguageBox.SelectedValue as string ?? "zh-CN",
        Provider = SourceBox.SelectedValue as string ?? "gate",
        IconSpace = (int)Icons.Value
    }.Normalize();

    private Instrument GetInstrument(string symbol) => _catalog.FirstOrDefault(x => x.Symbol == symbol)
        ?? WallpaperSettings.Defaults.FirstOrDefault(x => x.Symbol == symbol)
        ?? new Instrument(symbol, "", "", "");

    private void UpdateListLabel() => ListLabel.Text = T($"顺序 · {_watch.Count} 只 · 主图 {(_primary == "" ? "—" : _primary)}",
        $"Order · {_watch.Count} instruments · Chart {(_primary == "" ? "—" : _primary)}");

    private void Icons_Changed(object? sender, RoutedPropertyChangedEventArgs<double>? e)
    {
        if (IconLabel is not null && Icons is not null)
            IconLabel.Text = T($"左侧桌面图标预留 · {(int)Icons.Value}%", $"Left-side desktop icon space · {(int)Icons.Value}%");
    }

    private void UpdateSearch()
    {
        if (!_loaded)
            return;

        var term = SearchBox.Text.Trim();
        var items = _catalog.Where(x => !_watch.Any(y => y.Symbol == x.Symbol) &&
                (x.Symbol.Contains(term, StringComparison.OrdinalIgnoreCase) || x.Name.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => x.Symbol.Equals(term, StringComparison.OrdinalIgnoreCase)).Take(35).ToArray();
        Results.ItemsSource = items;
        Results.SelectedIndex = items.Length == 1 ? 0 : -1;
    }

    private void Search_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdateSearch();

    private void Search_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Add_Click(sender, e);
            e.Handled = true;
        }
    }

    private void Results_DoubleClick(object sender, MouseButtonEventArgs e) => Add_Click(sender, e);

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var term = SearchBox.Text.Trim().ToUpperInvariant();
        var instrument = Results.SelectedItem as Instrument ?? _catalog.FirstOrDefault(x => x.Symbol == term);
        if (_watch.Count >= 50 || instrument is null)
        {
            Feedback.Text = _watch.Count >= 50 ? T("自选列表最多支持 50 只。", "The watchlist holds up to 50 symbols.")
                : T("请选择搜索结果中的股票。", "Select a stock from the search results.");
            return;
        }
        if (_watch.Any(x => x.Symbol == instrument.Symbol))
            return;

        _watch.Add(instrument);
        if (_primary == "")
            _primary = instrument.Symbol;
        Watchlist.SelectedItem = instrument;
        Feedback.Text = "";
        UpdateSearch();
        UpdateListLabel();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Watchlist.SelectedItem is not Instrument target)
            return;

        _watch.Remove(target);
        if (_primary == target.Symbol)
            _primary = _watch.FirstOrDefault()?.Symbol ?? "";
        UpdateSearch();
        UpdateListLabel();
    }

    private void Up_Click(object sender, RoutedEventArgs e) => Move(-1);
    private void Down_Click(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int direction)
    {
        var index = Watchlist.SelectedIndex;
        var next = index + direction;
        if (index >= 0 && next >= 0 && next < _watch.Count)
            _watch.Move(index, next);
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        if (Watchlist.SelectedItem is not Instrument target)
            return;

        _primary = target.Symbol;
        UpdateListLabel();
    }

    private async void Preview_Click(object sender, RoutedEventArgs e) => await _app.ShowPreviewAsync();

    private void Terms_Click(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo("https://www.gate.com/legal/user-agreement") { UseShellExecute = true });

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _app.ApplySettings(ReadDraft());
            LoadDraft(_app.Settings);
            StartupRegistration.Set(RunAtLogin.IsChecked == true);
            SetStatus(_app.DesktopStatus, _app.ConnectionCode);
            Feedback.Text = T("设置已保存。", "Changes saved.");
        }
        catch (Exception exception)
        {
            Feedback.Text = exception.Message;
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            LoadDraft(LocalStorage.ReadSettings(dialog.FileName));
            UpdateSearch();
            Feedback.Text = T("配置已载入，点击应用设置后生效。", "Configuration loaded. Apply changes to use it.");
        }
        catch (Exception exception)
        {
            Feedback.Text = exception.Message;
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "stock-wallpaper-settings.json" };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            LocalStorage.WriteSettings(ReadDraft(), dialog.FileName);
            Feedback.Text = T("配置已导出。", "Configuration exported.");
        }
        catch (Exception exception)
        {
            Feedback.Text = exception.Message;
        }
    }

    private sealed record Option(string Value, string Label);
}
