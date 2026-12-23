# Stock Live Wallpaper 0.1.6 架构

应用以 .NET 10、WPF 和 Win32 管理桌面窗口及行情订阅。WebView2 承载本地 React 页面，使用 Lightweight Charts 绘制主图。数据接收和界面调度独立运行。

```mermaid
flowchart LR
    Catalog[Gate Stock 与 CrossEx REST] --> Gate[Gate 数据供应商]
    Stream[公共 CrossEx WebSocket] --> Gate
    Demo[手动选择的演示供应商] --> State[行情状态]
    Gate --> State
    State --> DB[(SQLite 缓存)]
    DB --> State
    State --> Batch[合并变化并按策略推送]
    Coverage[主屏窗口遮挡和暂停状态] --> Batch
    Batch --> Host[Windows 桌面宿主]
    Host --> Page[WebView2 本地页面]
    Settings[WPF 设置和托盘] --> State
    Settings --> Config[(JSON 配置)]
```

| 模块 | 职责 |
| --- | --- |
| `Wallpaper.Core` | `IMarketDataProvider`、行情事件、运行代次、乱序及重复过滤、有上限的分钟价格序列、演示数据。 |
| `Wallpaper.Providers.Gate` | 原生证券目录映射，WebSocket 订阅和恢复，REST 超时及限流，ticker 与分钟 K 线解析。 |
| `Wallpaper.Windows` | 检测 Explorer 结构，在新版 Progman 分层桌面或旧式 WorkerW 放置非激活窗口，管理 WebView2、本地资源、预览、暂停及宿主丢失恢复。 |
| `Wallpaper.Web` | React、TypeScript、Vite 及 Lightweight Charts。外观、价格卡片、颜色变化、时钟、分时图和行情状态。 |
| `Wallpaper.Settings` | WPF 组合入口、设置和托盘、Windows 唤醒重连、单实例、诊断、JSON 消息桥接。 |
| `Wallpaper.Storage` | 原子 JSON 配置，SQLite 单事务写入缓存。应用在后台线程按批调度写入。 |
| `tests`、`tools` | xUnit、Vitest、真实 Gate 探针、桌面像素探针、正式渲染器探针和短时性能采样。 |

## 行情与界面

启动时交叉比对 Stock REST 标的和 CrossEx 交易规则。只为两边都支持的传统股票和 ETF 建立订阅，禁止按展示代码拼接。`.NET ClientWebSocket` 在一个公共连接上管理选中标的，订阅 ticker 和 1 分钟 K 线。使用指数退避、抖动、REST `Retry-After`、超时及断线重订阅。REST 解析直接从限长响应流读取，WebSocket 在连接内复用消息缓冲区。

供应商发出的行情立即进入线程安全的行情状态。WebView2 就绪、恢复渲染、配置或标的目录变更时发送快照，其余时段合并有变化的标的和分钟点。主图通过 `series.update` 追加或替换最后一分钟点，遇到历史插入或显示区间滚动才重新提供该图数据。交易所时间与本地接收时间各自保留。仅调整外观、主图或自选顺序时复用订阅。切换数据源、修改自选集合或唤醒时取消旧订阅，使用新的运行代次拒收残余旧事件。

行情缓存与本机配置位于独立文件。暂不可用时可以显示有明确标记的缓存，演示模式独立运行。启动 Gate 无需 API Key。界面资源本地打包，导航和原生消息限定在专属虚拟域的本地页面。数据通路不包含账户、下单或遥测。

## Windows 宿主

真实壁纸被嵌入桌面窗口层。新版分层桌面实测使用 Progman 下方的独立分层子窗口，位置在桌面图标的 Shell View 与背景 WorkerW 之间。旧式系统路线寻找图标视图之后的独立 WorkerW。主显示器矩形和工作区域由 Windows 提供，桌面表面不拿输入焦点。退出或用户暂停时移除或隐藏应用表面，原壁纸依旧由 Windows 管理。

Explorer 重建窗口后检测句柄失效，重新定位并绑定。壁纸只嵌入主屏，用户打开预览时额外创建预览页面。

## 主屏可见性与渲染策略

`DesktopVisibility` 约每 650 毫秒在后台检查顶层窗口的可见性和边界，不读取窗口内容。跳过已最小化、被系统隐藏、透明度无法确认的分层窗口及桌面宿主。`DesktopOcclusion` 从主屏工作区减去窗口矩形，重叠区域只统计一次。全屏判定检查窗口边界和客户区是否同时覆盖主屏，排除普通带标题栏的最大化窗口。

`RenderPolicy` 在连续两次采样一致后进入更低更新频率的状态，遮挡解除时直接响应。

- **Active** 每 200 毫秒检查一次增量。没有变化时跳过序列化和推送。
- **Throttled** 主屏工作区至少 95% 被遮挡且无打开的非最小化预览时，每 2 秒检查一次。页面停止自动翻页和价格提示，交易所时钟改为每 15 秒更新。
- **Paused** 全屏、手动暂停、系统锁屏或休眠触发。隐藏宿主窗口并请求 WebView2 挂起，停止积累页面增量。系统仍在运行时继续接收行情、维护连接与缓存。解除全部暂停条件后恢复页面，发送最新快照，跳过中间帧。

宿主在页面就绪后先发送 `renderPolicy` 消息。仅诊断模式请求页面在两次动画帧回调后回传 `rendered`，正常运行无需逐批回执。列表复用未变化的行和迷你图，价格变动提示采用短暂底色，每只证券最多每两秒一次。

## 行情、缓存与首屏

窗口隐藏时加载本地资源。React 提交首个看板后才通知宿主显示窗口，脚本启动超时会销毁失败表面，托盘提供重试。隐藏时的握手无需等待浏览器动画帧。

自选交易时段按市场分批从 Gate Stock REST 刷新，WebSocket 持续订阅。接受同一条报价时一起更新现价和分时末点。交易日按交易所时区划分，每只股票保留最多 480 个分钟点。自选迷你图直接读取最近最多 40 个有效点和首点基准，极简模式省略迷你图数据。

SQLite 为目录、各标的报价和分钟点分别建表。首次打开旧库以事务迁移。后台最多执行一个写任务，事务成功后才确认已落盘的数据。只有收到符合盘前时间和来源条件的美股观测才更新该证券的盘前快照，作为报价 JSON 的可空字段一并写入。
