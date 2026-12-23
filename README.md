# Stock Live Wallpaper 0.1.6

Stock Live Wallpaper 是一款 Windows 美股和港股动态壁纸。它在桌面图标下方运行 WebView2 页面，持续接收 Gate CrossEx 的公开行情，在原页面更新主图及自选股。可以在托盘暂停、恢复或退出壁纸，通过独立设置窗口管理 20 个默认自选股、主图和外观。

## 下载 v0.1.6 · Windows x64

| 版本 | 直接下载 | 使用方式 |
| --- | --- | --- |
| **安装版（推荐）** | [下载安装包 EXE · 55.7 MiB](https://github.com/jiakaikuang/StockLiveWallpaper/releases/download/v0.1.6/StockLiveWallpaper-0.1.6-win-x64-Setup.exe) | 双击安装，完成后从开始菜单打开 Stock Live Wallpaper。 |
| 便携版 | [下载便携版 ZIP · 74.1 MiB](https://github.com/jiakaikuang/StockLiveWallpaper/releases/download/v0.1.6/StockLiveWallpaper-0.1.6-win-x64-Portable.zip) | 完整解压到可写目录，运行 `StockLiveWallpaper.exe`。 |

[查看更新说明和 SHA-256 校验值](https://github.com/jiakaikuang/StockLiveWallpaper/releases/tag/v0.1.6) · [所有版本](https://github.com/jiakaikuang/StockLiveWallpaper/releases)

如果只想使用壁纸，下载上方任一版本即可，无需编译源码。升级步骤见[画面与升级](#画面与升级)。

## 运行

适用于 Windows 11 x64，需要 Microsoft Edge WebView2 Evergreen Runtime。Windows 10 19041 及以上为兼容目标，桌面嵌入尚缺实机验证。

- **安装版** `StockLiveWallpaper-0.1.6-win-x64-Setup.exe` 安装到当前用户，创建开始菜单快捷方式。没有 WebView2 时，它会运行包内的 Microsoft 官方 Evergreen 在线引导程序，需要联网。
- **自行构建的单文件版** `StockLiveWallpaper-0.1.6.exe` 含 .NET Windows Desktop Runtime 和网页资源，需要系统提供 WebView2。本次 Release 提供安装版和便携版。
- **便携版** `StockLiveWallpaper-0.1.6-win-x64-Portable.zip` 完整解压到可写目录，启动其中的 EXE。保留 `portable.flag` 后，数据存到同级 `data` 目录。正常退出后可整体移动。

首次普通启动打开设置窗口，也同时尝试把壁纸嵌入桌面。关闭设置窗口后壁纸继续在托盘运行。通过托盘菜单可以重新打开设置、切换布局、打开预览、重连行情、暂停、恢复、打开日志或彻底退出。自启默认关闭，可在设置中开启，无需管理员身份。发生嵌入失败时，软件打开可关闭的预览，并继续尝试恢复桌面宿主。

设置按名称或代码搜索目录，支持添加、移除和排序，设置主图，切换中文/英文及红涨绿跌/绿涨红跌，调整左侧留白，导入或导出 JSON。每日轮转日志和行情缓存保存在 `%LOCALAPPDATA%\StockLiveWallpaper`，便携版保存在随包目录。卸载保留用户配置和缓存。本版应用和安装包尚未进行代码签名。可使用 PowerShell 的 `Get-FileHash` 核对发布页列出的 SHA-256。

## 画面与升级

终端和极简壁纸使用白底、浅灰点状网格和深色文字。自选主图用深色细框标识。涨跌使用鲜红和青绿，数字采用更深的色调。涨跌方向沿用设置中的红涨绿跌或绿涨红跌。分时线和自选迷你线优先按最新报价相对昨收的方向着色。Gate 缺少可靠昨收时，线色比较本交易日已保留分时数据的首点与末点，主图标明“线色 · 相对分时首点”。首点可能是启动或恢复后的第一笔记录。首末持平或缺少可比较的分钟点时用中性灰色，日涨跌在缺少昨收时显示 N/A。

自选列表用两行区分证券名称和市场代码，右侧依次显示最近最多 40 个有效分钟点的走势、原币价格和相对昨收的日涨跌幅。日涨跌缺少昨收时显示 N/A。列表高度不足时每 12 秒自动翻页。主图下方显示美股交易日的常规开盘，纽约时间 09:30，北京时间按纽约夏令时自动换算。节假日休市。行情来源位于主报价状态行。交易时间依据 [NYSE 交易时段](https://www.nyse.com/trade/hours-calendars)。

美股盘前价独立于最新价。仅收录由 Gate 确认为盘前、且报价时间属于同一纽约盘前交易日的真实观测，记录原币价格、日期、纽约时间与来源。正常开盘后可查看最近一次已记录的盘前价。可靠昨收缺失时日涨跌幅显示 N/A。首次安装或本地没有可核实记录时，盘前栏等待有效报价。

升级前可通过设置导出 JSON 备份。从托盘退出旧版后，将新版安装至原目录。便携版升级时请保留原来的 `data` 目录和 `portable.flag`。程序沿用当前设置、自选排序和主图，并在首次读取时迁移旧行情缓存。

## 自动暂停和降频

| 主显示器状态 | 壁纸行为 |
| --- | --- |
| 桌面可见 | 每 200 毫秒合并一次变化，无行情变化时跳过行情推送。 |
| 其他窗口合计遮挡至少 95% 的工作区 | 行情画面每 2 秒最多更新一次，暂停自选翻页和价格提示，时钟每 15 秒刷新。打开可见预览时保持正常更新。 |
| 游戏、视频等占满全屏 | 隐藏壁纸，暂停向页面发送行情并请求 WebView2 挂起。 |

程序约每 650 毫秒检查一次主屏窗口，连续两次检测到全屏后才暂停。退出全屏后按当前遮挡情况恢复，补发一份最新行情快照。手动暂停、锁屏或系统休眠期间保持暂停。全屏或遮挡时，后台仍接收 Gate 行情并维护本地缓存。

单文件 EXE 关闭 .NET 程序集压缩，文件体积会较大。安装包和便携 ZIP 仍使用压缩。实际内存和显卡占用随屏幕分辨率、行情活跃度、WebView2 版本及预览窗口状态变化。

## 行情行为

- Gate 默认启用。股票代码来自原生 Stock 目录与 CrossEx 公共规则的交叉确认。美股展示 USD，港股展示 HKD，ETF 保留真实资产身份。指数点位暂不可用。
- `ticker` 提供首次报价及供应商后续的有效更新。活跃的 `kline_1m` 可补充同一原生标的的一分钟 K 线收盘值，界面分别显示其来源和更新时间。分时轨迹记录收到的有效数据及本机可用缓存，开箱时可能只有一个点。
- 数据源延迟、WebSocket 传输状态、交易时段与本地收包时间分别展示。无可靠交易时段时显示未知，缺少可靠昨收、成交量或涨跌幅时显示 `N/A`。因为供应商休市或缺少行情而出现空值时，仍可从设置手动进入显式标注的演示模式。演示行情与 Gate 缓存分开保存和展示。
- Gate 访问范围、地区与使用方式受供应商条款约束。请查阅 [Gate 用户协议](https://www.gate.com/legal/user-agreement)。

## 从源码构建

在 Windows x64 上准备 .NET SDK 10.0.404（见 `global.json`）、Node.js 26、npm 11 和 Microsoft 官方 [WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)，在源码根目录打开 PowerShell 7。

```powershell
Push-Location .\src\Wallpaper.Web
npm.cmd ci
npm.cmd run build
npm.cmd test
Pop-Location
dotnet build .\StockLiveWallpaper.slnx -c Release
dotnet test .\StockLiveWallpaper.slnx -c Release
dotnet run --project .\src\Wallpaper.Settings -c Release
```

在已安装 Edge 的 Windows 上，可在前端构建后运行以下离线渲染测试。测试用独立的模拟数据，覆盖两套涨跌方向、盘前、缺昨收、持平、屏幕尺寸和极简模式。截图及结果写入 `artifacts/light-qa`。

```powershell
npm.cmd ci --prefix tests/web-smoke
node tests/web-smoke/light-qa.mjs
```

生成自包含 EXE 和便携版。

```powershell
.\packaging\Build-Release.ps1
```

同时生成安装包时，将 Inno Setup 6.4.3 的 `ISCC.exe` 路径传入 `-Iscc`。下面示例假定 `ISCC.exe` 已加入 PATH。构建脚本验证 WebView2 引导程序的 Microsoft 签名。发布结果默认保存在 `artifacts`。

```powershell
.\packaging\Build-Release.ps1 -Iscc (Get-Command ISCC.exe).Source
```

## 在本机复测

先从托盘退出运行中的壁纸。下面的命令使用独立数据目录启动发布版，默认连接 Gate。每次采样请使用新目录。对比版本时请保持分辨率、自选列表、窗口遮挡情况和采样时长一致，并确认两次均收到有效行情。报告留在本机，不应提交日志、用户配置或原始行情数据。

```powershell
.\tools\Measure-Wallpaper.ps1 -Executable .\artifacts\StockLiveWallpaper.exe -OutputDirectory .\artifacts\measure-016 -Seconds 60
```

在 `app.json` 中核对行情接收和渲染状态，在 `processes.json` 中查看宿主及关联 WebView2 进程的采样结果。工作集求和可能重复计入共享页面，专用提交量与实际驻留内存也有区别。GPU 字段合计各引擎计数器，不能直接与任务管理器的整卡百分比比较。采样会开启诊断回执，日常使用默认关闭。

[架构](ARCHITECTURE.md) · [更新记录](CHANGELOG.md) · [已知问题](KNOWN_ISSUES.md) · [第三方许可证](THIRD_PARTY_NOTICES.md)
