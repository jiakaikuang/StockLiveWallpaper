# 第三方许可证

程序使用以下独立依赖。发行包中的 `licenses` 目录保留对应许可文本及 NOTICE，单文件版从托盘菜单“第三方许可证”打开相同内容。

| 依赖 | 发行版本 | 许可证与来源 |
| --- | --- | --- |
| Microsoft .NET、WPF、Windows Forms | 10.0.15 | MIT 及各自附带的第三方声明。[.NET](https://github.com/dotnet/runtime/tree/v10.0.15)、[WPF](https://github.com/dotnet/wpf/tree/v10.0.15)、[Windows Forms](https://github.com/dotnet/winforms/tree/v10.0.15) |
| Microsoft Edge WebView2 SDK | 1.0.4370.26 | [NuGet 包许可及声明](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4370.26/License)。Evergreen Runtime 使用独立 Microsoft 许可，由 Microsoft 安装程序提供。[运行时分发](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution) |
| Microsoft.Data.Sqlite | 10.0.15 | MIT。[EF Core](https://github.com/dotnet/efcore/blob/v10.0.15/LICENSE.txt) |
| SQLitePCLRaw | 2.1.13 | Apache-2.0。[授权](https://github.com/ericsink/SQLitePCL.raw/blob/main/LICENSE.TXT) · [NOTICE](https://github.com/ericsink/SQLitePCL.raw/blob/main/NOTICE.TXT) |
| SQLite | SQLitePCLRaw 随附构建 | 公有领域。[SQLite 版权声明](https://sqlite.org/copyright.html) |
| Serilog、Serilog.Sinks.File | 4.2.0、7.0.0 | Apache-2.0。[Serilog](https://github.com/serilog/serilog)、[文件接收器](https://github.com/serilog/serilog-sinks-file) |
| React、React DOM、Scheduler | 19.3.1、19.3.1、0.28.0 | MIT。[React](https://github.com/facebook/react/blob/main/LICENSE) |
| Lightweight Charts、Fancy Canvas | 5.3.0、2.1.0 | Apache-2.0 加 NOTICE、MIT。图表面板保留 TradingView 署名。[Lightweight Charts](https://github.com/tradingview/lightweight-charts/tree/v5.3.0)、[Fancy Canvas](https://github.com/tradingview/fancy-canvas/blob/master/LICENSE) |
| Inno Setup | 6.4.3 | Inno Setup 许可证。[许可原文](https://github.com/jrsoftware/issrc/blob/is-6_4_3/license.txt) |

源码的构建和测试依赖由 `package-lock.json` 与项目文件列出，主要包含 MIT 的 Vite、Vitest、xUnit 和 Microsoft.NET.Test.Sdk，以及 Apache-2.0 的 TypeScript。

Lively Wallpaper、WebDesk、Stocks Widget、TradingView Widgets 和 Steam Market Board 仅用作架构或布局研究。随附二进制使用本项目编写的桌面、行情和呈现代码。Gate 数据的访问及使用依其自身条款。[Gate 用户协议](https://www.gate.com/legal/user-agreement)
