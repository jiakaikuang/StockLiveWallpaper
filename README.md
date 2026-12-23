<h1 align="center">
  <img src="docs/images/stock-live-wallpaper.png" width="32" height="32" alt="" align="absmiddle">
  Stock Live Wallpaper
</h1>

<p align="center">在 Windows 桌面看美股、港股的分时走势。</p>

<p align="center">
  <strong><a href="https://github.com/jiakaikuang/StockLiveWallpaper/releases/download/v0.1.6/StockLiveWallpaper-0.1.6-win-x64-Setup.exe">下载安装版</a></strong>
  &nbsp;·&nbsp;
  <a href="https://github.com/jiakaikuang/StockLiveWallpaper/releases/download/v0.1.6/StockLiveWallpaper-0.1.6-win-x64-Portable.zip">便携版 ZIP</a>
  &nbsp;·&nbsp;
  <a href="https://github.com/jiakaikuang/StockLiveWallpaper/releases/tag/v0.1.6">v0.1.6</a>
</p>

![专业终端实机截图，左侧为英伟达分时走势，右侧为 12 只美股和港股的自选行情，使用演示数据](docs/images/terminal-0.1.6.png)

<p align="center"><strong>专业终端</strong> · 演示行情 · <a href="docs/images/terminal-0.1.6.png">查看 4K 原图</a></p>

## 第一次使用

壁纸运行在主显示器的桌面图标下方。你可以照常打开文件、使用右键菜单，或从系统托盘切换布局。

1. **选择版本。** Windows 11 x64 推荐使用[安装版（55.7 MiB）](https://github.com/jiakaikuang/StockLiveWallpaper/releases/download/v0.1.6/StockLiveWallpaper-0.1.6-win-x64-Setup.exe)，安装后从开始菜单打开。也可以下载[便携版（74.1 MiB）](https://github.com/jiakaikuang/StockLiveWallpaper/releases/download/v0.1.6/StockLiveWallpaper-0.1.6-win-x64-Portable.zip)，完整解压到可写目录后运行 `StockLiveWallpaper.exe`。
2. **选一只股票做主图。** 在「自选股票」里按名称或代码搜索，添加后选中它，依次点击「设为主图」和「应用设置」。首次使用已有 20 只默认自选股，列表最多支持 50 只。
3. **给桌面图标留位置。** 在「壁纸外观」中调整左侧预留空间和涨跌颜色，点击「应用设置」。关闭设置窗口后壁纸继续运行，双击系统托盘图标即可重新打开设置。

默认连接 Gate CrossEx。第一次打开时，分时线会随着报价到达逐步延伸。想立即预览完整曲线，可以在「行情数据源」中选择「演示 · 模拟行情」。本页两张截图均在 Windows 11 上运行 v0.1.6 时截取，使用内置演示行情。

## 只看一只股票

右键点击托盘图标，选择「切换壁纸」→「极简行情」，即可隐藏自选列表。下图把左侧 10% 留给桌面图标，右侧留白。切回「专业终端」后，自选顺序保持不变。

![极简行情实机截图，左侧给桌面图标留出空间，主图显示小米集团的港币报价和分时走势，使用演示数据](docs/images/minimal-0.1.6.png)

<p align="center"><strong>极简行情</strong> · 演示行情 · <a href="docs/images/minimal-0.1.6.png">查看 4K 原图</a></p>

## 桌面被遮挡时

| 主屏状态 | 壁纸如何更新 |
| --- | --- |
| 桌面可见 | 每 200 毫秒合并一次行情变化，无变化时跳过更新。 |
| 窗口合计遮挡至少 95% 的工作区 | 行情画面最多每 2 秒更新一次，暂停自选翻页和价格动效。可见的预览窗口仍正常刷新。 |
| 全屏游戏或视频 | 自动暂停壁纸绘制，后台继续接收行情并更新缓存。退出全屏后补发最新快照。 |

程序约每 650 毫秒检查一次主屏窗口，连续两次检测到全屏后暂停。手动暂停、锁屏和系统休眠优先。也可以从托盘手动暂停、恢复或彻底退出。

## 安装、升级与行情说明

<details>
<summary><strong>系统要求、文件校验和旧版升级</strong></summary>

- **运行环境**　Windows 11 x64 和 Microsoft Edge WebView2 Evergreen Runtime。安装版检测到缺少 WebView2 时会联网运行 Microsoft 官方引导程序。Windows 10 19041 及以上为兼容目标，桌面嵌入仍待实机验证。
- **安装与启动**　安装到当前用户，无需管理员权限。开机启动默认关闭，可从设置或托盘开启。桌面嵌入失败时，普通启动会打开预览并继续尝试恢复。
- **文件校验**　本版应用和安装包尚未进行代码签名。可使用 PowerShell 的 `Get-FileHash` 核对[更新说明中的 SHA-256](https://github.com/jiakaikuang/StockLiveWallpaper/releases/tag/v0.1.6)。
- **覆盖升级**　先在设置中导出 JSON 备份，再从托盘退出旧版。安装版覆盖到原目录，便携版保留原来的 `data` 目录和 `portable.flag`。升级会沿用设置、自选排序和主图。
- **数据位置**　安装版的设置、缓存和轮转日志位于 `%LOCALAPPDATA%\StockLiveWallpaper`，便携版保存在同级 `data` 目录。卸载保留用户配置和缓存。

</details>

<details>
<summary><strong>分时线颜色、盘前报价和 N/A 的含义</strong></summary>

- **涨跌颜色**　可切换红涨绿跌或绿涨红跌，也可切换中文或英文界面。主图和自选迷你线优先比较最新价与昨收。缺少可靠昨收时，线色比较本交易日保留的首末分时点，主图注明「线色 · 相对分时首点」。首末持平或数据不足时显示灰色。
- **自选走势**　每只股票最多展示最近 40 个有效分钟点。列表高度不足时每 12 秒自动翻页。
- **盘前报价**　美股盘前价与最新价分开显示。只有 Gate 确认交易时段、报价时间符合纽约盘前时段时才记录，开盘后可查看最近一次记录。没有可核实记录时保留等待提示。
- **交易时间**　主图下方显示美股交易日的常规开盘时间。纽约时间 09:30 对应的北京时间随夏令时变化，节假日请参考 [NYSE 交易日历](https://www.nyse.com/trade/hours-calendars)。
- **行情来源**　默认使用 Gate Stock 目录和 CrossEx 公共规则交叉确认代码。美股显示 USD，港股显示 HKD。ETF 保留基金身份，暂不提供指数点位。请遵守 [Gate 用户协议](https://www.gate.com/legal/user-agreement)及适用的地域和数据使用限制。
- **数据缺失**　`ticker` 提供报价，活跃的 `kline_1m` 可补充同一标的一分钟 K 线的收盘值。界面标明来源和更新时间。缺少可靠昨收、日涨跌幅或成交量时显示 `N/A`。连接状态和上游数据延迟分别显示。演示行情和 Gate 缓存分开保存。

</details>

## 开发与测试

<details>
<summary><strong>从源码运行、构建安装包和便携版</strong></summary>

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

自行构建的单文件版包含 .NET Windows Desktop Runtime 和网页资源，仍需系统提供 WebView2。v0.1.6 关闭了单文件程序集压缩，EXE 因此更大。安装包和便携 ZIP 仍使用压缩。

</details>

<details>
<summary><strong>在本机测试性能和行情连接</strong></summary>

先从托盘退出运行中的壁纸。下面的命令使用独立数据目录启动发布版，默认连接 Gate。每次采样请使用新目录。对比版本时请保持分辨率、自选列表、窗口遮挡情况和采样时长一致，并确认两次均收到有效行情。报告留在本机，不应提交日志、用户配置或原始行情数据。

```powershell
.\tools\Measure-Wallpaper.ps1 -Executable .\artifacts\StockLiveWallpaper.exe -OutputDirectory .\artifacts\measure-016 -Seconds 60
```

在 `app.json` 中核对行情接收和渲染状态，在 `processes.json` 中查看宿主及关联 WebView2 进程的采样结果。工作集求和可能重复计入共享页面，专用提交量与实际驻留内存也有区别。GPU 字段合计各引擎计数器，不能直接与任务管理器的整卡百分比比较。采样会开启诊断回执，日常使用默认关闭。

</details>

[项目架构](ARCHITECTURE.md) · [更新记录](CHANGELOG.md) · [已知问题](KNOWN_ISSUES.md) · [第三方许可证](THIRD_PARTY_NOTICES.md) · [所有版本](https://github.com/jiakaikuang/StockLiveWallpaper/releases)
