# TrustSP 项目接手指南

> 编制：2026-12-08　适用接手人：后续接手的人或 AI
> 目的：让你用最短时间知道**项目现在是什么状态、该从哪里下手、哪些坑不能重踩**。
> 配套文档：`抓包定位角色_可执行方案.md`（协议推导全程）、`定位角色代码清单.md`（全部源码）；本文件是**导航 + 避坑**，不重复贴源码。

---

## 零、先记住这三条铁律

1. **DPS 抓包和定位抓包是两条独立的线，不要合并、不要互相"复用优化"。** 用户多次强调"只改定位文件，不要改到 DPS 抓包那边"。定位有自己的 `Services/Position/` 和独立网卡句柄。
2. **没有明确授权不要改源码。** 用户习惯"先分析验证 → 你给出方案 → 他说可以写了 → 才动手"。沟通阶段只读、只写分析脚本（放 `UDP/` 或临时目录），不碰项目源码。
3. **改完必须用户关掉程序才能完整部署。** 程序开着会锁 dll/exe；用 `-p:CopyBuildOutputToOutputDirectory=false` 只是验证编译，不会进 `bin`，用户跑的还是旧代码。

---

## 一、5 分钟上手

### 编译

```bash
# 日常验证编译（不覆盖 bin，程序开着也能跑）
dotnet build "D:/TrustSP/TrustSP.csproj" -v:q --nologo

# 完整部署（必须先让用户关闭程序！否则 dll 被锁 MSB3027/MSB3021）
dotnet build "D:/TrustSP/TrustSP.csproj" -c Debug -p:Platform=x64
```

**输出目录**：`D:/TrustSP/bin/x64/Debug/net8.0-windows10.0.22621.0/win-x64/`
（调试时也见过 `bin/Debug/net8.0-windows10.0.22621.0/win-x64/`，两者都存在；以用户实际启动的那个为准。）

**编译踩坑速查**：
| 现象 | 解法 |
|---|---|
| MSB3030 / CS2001 文件丢失、陈旧缓存 | `dotnet build-server shutdown` + `dotnet clean` 后重建 |
| `--no-restore` 报 NETSDK1004 | 先 `dotnet restore`，或去掉 `--no-restore` |
| WebView2 相关 XAML 报 MC3074/假错误 | 带 restore 重编即消失，不是代码问题 |
|dll 被锁 | 关闭 TrustSP 再编译，别无他法 |

### 功能入口与操作

| 功能 | 位置 |
|---|---|
| 抓包定位开关 | 地图追踪页 →「抓包定位」卡片 → ToggleSwitch |
| 定位地图 | 同卡片「打开地图」按钮，或首帧自动弹出 |
| 逐帧日志 | `Logs/CapturePosition_{yyyyMMdd_HHmmss_fff}.log`（**独立文件，不混通用日志**） |
| 通用/TRACE 日志 | `Logs/Log_*.txt`，带 `[抓包定位]` 和 TRACE 前缀可筛 |

**用户实测操作**：关程序 → 完整编译 → 管理员运行 → 地图追踪页打开抓包定位开关 → **让角色走动**（静止没有坐标包）→ 看红点跟随。

### 验证 dll 里是否真的进了新代码

.NET 字符串是 **UTF-16LE 存储**，`grep -a` 用 UTF-8 搜中文永远失败。正确做法：

```python
s = "要验证的新文案"
print(s.encode("utf-16le") in open(dll_path, "rb").read())
```

---

## 二、从哪下手（按任务类型查入口）

| 你要做的事 | 直接去这里 |
|---|---|
| 改坐标解码 / 位宽 / 新字段 | `Services/Position/PositionDecoder.cs`（`TryDecodeCoordinate`、`BitReader`、`Transport`） |
| 换服探测不出来 / 锁定失败 | `Services/Position/PositionService.cs`（`BuildCandidates`、`RegisterHit`、`OnUdp`） |
| 抓不到包 / 网卡 / 分片问题 | `Services/Position/PositionCaptureSource.cs` |
| 日志格式 / 落盘 | `Services/Position/PositionCaptureLogger.cs` |
| 红点不动 / 地图显示 / 1:1 / 跟随 | `ViewModels/Windows/MapMatchDebugWindowViewModel.cs` + `Views/Windows/MapMatchDebugWindow.xaml(.cs)` |
| 瓦片缺失 / 颜色不对 / 加载慢 | `Views/Controls/TileMapCanvas.cs` + `Assets/NTEMaps/Word_maps/主城瓦片/` |
| 定位卡片 UI / 开关 / 坐标显示 | `ViewModels/Pages/MapTrackingPageViewModel.cs`（定位部分约 100 行）+ `Views/Pages/MapTrackingPage.xaml` |
| 地图坐标换算参数 | `Assets/NTEMaps/map_data/map_meta.json` |
| 银行数据 | `Assets/NTEMaps/Bank_mpas/bank_meta.json` + `bank_coords.json` |
| 重跑视角/协议分析实验 | `UDP/*.py` + `UDP/*.pcapng`（临时脚本，非项目源码） |
| DPS 相关（需另行授权） | `Local/DpsCaptureSource.cs`、`LocalV2/DpsLocalEngineV2.cs`、`DpsCore/` 下的解码器 |

**DI 注册**：`App.xaml.cs` 第 141 行 `services.AddSingleton<PositionService>()`。

---

## 三、系统全景

三块功能，彼此独立：

| 模块 | 状态 | 关键依赖 |
|---|---|---|
| **DPS 伤害统计** | 单机已实测通过；**联机/PVP 不支持**（协议布局不同，见 §7） | field 101(请求)+146(结算) 配对，channel 3 |
| **抓包定位** | ✅ 已实现、已部署、用户实测"定位准确"，换服自适应验证 3 次 | UDP field 87，动态位宽 |
| **地图资产** | 主城 26112² 瓦片(真 1:1) + 银行 7 层 json | 解包工程产出 |

### 数据流（抓包定位）

```
独立 SharpPcap 抓包(filter="udp", Immediate=true, ReadTimeout=100)
  → IPv4 分片重组
  → PositionDecoder.Transport 拆 UE 复制流（自动探测 prefix + 端口）
  → field 87 (OUT 方向) → w=(usedBits-41)/3 → 三轴@bit 8/8+w/8+2w 各读 w 位有符号(cm)
  → world_to_px: px=(X-originX)/scale, py=(Y-originY)/scale
  → PositionChanged 事件（抓包线程）
  → 页面 VM Dispatcher.BeginInvoke → 卡片坐标 + 地图红点
```

**核心常量**（写死的行为，改前要重新抓包验证）：field 编号 `87`、channel `3`、fieldUpper `219`、固定开销 `41` 位、`inbound = srcPort == serverPort`。
**自适应**：prefix 取包内实际值（不遍历）、端口取观察到的 {srcPort,dstPort}、位宽 w 逐帧算 —— 换服 prefix=0/8/16/24、端口 30102/30192/30212/30238/30180/30514 都实测通过。

---

## 四、核心原理（已验证，别重新推导）

### 4.1 坐标解码

- 字段：**field 87，OUT 方向**（本机发给服务器）。方向写反（`dstPort==serverPort`）会解出 0 帧。
- 频率：约每 0.5 秒一帧（2.01 帧/秒）。**变化触发**，不是定时广播。
- 位宽：`w=(usedBits-41)/3`，实测 w=16/17/18/19/20；三轴各读完整 w 位有符号整数，单位 cm。
- 量程：w=20 时 ±5242m，覆盖全图（地图最宽 ±3478m）。**12 字节不一定是 16 位**，必须读 usedBits，不能看包长。
- 精度：四边缘 108 帧 corr=1.000000，RMSE X/Y≈20cm、Z≈7cm。

### 4.2 地图换算与坐标系

```
scale = 30.501754, origin = (-398230.906, -318230.906), canvas = 26112, Y 不翻转
px = (X - originX) / scale ;  py = (Y - originY) / scale
```
`map_meta.json` 是全图连续函数，**任意坐标都能算像素**——打点不依赖某个地标是否在 json 里；地标只用于显示区域名（>300m 显示"野外"）。

### 4.3 ★ field87 到底是角色坐标还是相机坐标（结论已翻案，最关键）

- **旧方案 `抓包定位角色_可执行方案.md` 的 §1.6 写着"field87 是相机坐标实锤"，这个结论已被推翻。不要采信 §1.6。**
- **最新结论（2026-12-08 11:30 视角切换实验）：field87 是角色/胶囊中心坐标，不是相机坐标。**
  - 证据：`原地第三→第一→第三→第一.pcapng` 34 帧，切视角只在两个状态间跳 **(-50,-40,-19) cm**；真实第三人称相机偏移 3~5 米，量级对不上。
  - 第一人称 Z 极稳（13489.6cm，±5cm），第三人称 Z 抖动大；若是相机坐标，两者应差一大截。
  - 全程只有 field87 在变，没有独立"相机字段"。
  - 行走时主轴是 **Y**（平均每次变化 ~160cm，总跨度 35m），X 次要，**Z 几乎不变**（3~7cm）。
  - 57cm 的 Z 系统差是网络同步/capsule 姿态量化差异，不是相机臂长。
- 复核方法：`UDP/parse_view_compare.py`（复用 `probe_xy.py` 的 Transport），数据 `UDP/_view_data.json`。**这些是分析产物，项目代码不引用，删了不影响运行。**

### 4.4 瓦片地图（真 1:1）

- 2601 张 512² PNG（`tile_{row}_{col}.png`）在 `Assets/NTEMaps/Word_maps/主城瓦片/`，运行时只加载视口内 ±1 圈，内存几十 MB（整图 26112² 全解码要 ~2.7GB，禁止）。
- 颜色已按 city LUT 转换，与成品大图 `主城_世界地图_51x51.png` 逐像素 diff=0；**用户自己复制的 `Assets/NTEMaps/Nte_bigworldmap_51x51/` 是原始线性色，差 20，不要用**。
- 源目录：`C:/ARUANJIAN/Neverness To Everness/map_tiles/13-bigworldmap-1/`；转换脚本同目录 `export_tiles_for_trustnte.py`（Python 3.14 + numpy/PIL）。
- 跟随模式：红点在地图坐标系里不动，滚的是 ScrollViewer；仅在「1:1 + 跟随开 + 红点可见」生效。

---

## 五、血泪教训 / 雷区（不重蹈覆辙）

| # | 教训 | 正确做法 |
|---|---|---|
| 1 | prefix/端口**不能硬编码**，换服会变，旧参数直接解出 0 帧 | 运行时自动探测 + 连续 3 帧命中锁定；不要退回 prefix 白名单 |
| 2 | `inbound` 写成 `dstPort==serverPort` → 0 帧 | 必须是 `srcPort == serverPort` |
| 3 | 解析海量无关 UDP 时抛 `FormatException` → VS 逐条打印 first-chance，刷屏且拖慢抓包线程 | `BitReader` 用 `Failed` 标志静默失败，**不抛异常**；RX 日志限流每秒 1 条 |
| 4 | 任何"白名单"过滤都曾误伤（IP 白名单挡掉战斗服、全局单 prefix 白名单挡掉真字段） | DPS 端 prefix 只用于区分连接，**绝不做白名单**；定位端靠解码校验+命中计分 |
| 5 | `skill_effects.json` 逐行文本替换吞掉 9 条相邻条目（6635→6626） | **只能用结构化 json 读写**，绝不逐行文本替换 |
| 6 | 验证 dll 内容用 UTF-8 搜中文永远失败 | 用 `utf-16le` 编码搜（见 §1） |
| 7 | `--no-restore` / 陈旧 MSBuild 缓存导致假错误 | 见 §1 编译踩坑表 |
| 8 | 银行 35 个内部点全当 1F → py 最大 20380 超画布 | 按**离哪层 center 最近**归层（1F:1/2F:9/6F:12/7F:13）；6F/7F world_range 有重叠带 |
| 9 | 把拔下来的相机坐标当成角色坐标做换算 | 见 §4.3，field87 本来就是角色坐标 |
| 10 | 用固定 w=16 解 w=17 帧 → 假"坏帧" Y×2/Z×4 | 逐帧按 usedBits 算 w，坏帧问题根本不存在，**不要加跳变兜底** |
| 11 | `TraceEnabled` 是 `LogService` 单例全局字段 | 多个服务同时开关会互扰；当前约定只有抓包定位用它 |

---

## 六、排障决策树

**定位不出坐标？**
1. 角色是否走动？静止时只有心跳包，没有坐标包 → 动一下。
2. 看 `Logs/CapturePosition_*.log` 有没有 `[锁定]` 行 → 没有=prefix/端口探测失败（检查 §5.1/5.2）。
3. 有锁定但无帧 → 换服后协议可能变了，抓一份有效 pcap 重新标定 field/channel。
4. 游戏刚更新 → 见 §7。

**编译失败？** 见 §1 编译踩坑表。

**地图显示不对？** 1:1 用瓦片目录 vs 缩略图 2048²；检查 `TileDirectory` 路径和 2601 张瓦片是否复制到输出目录（csproj 的 `<Content Include="Assets\**\*.*">` 覆盖）。

**DPS 没数据？** 先分清单机还是联机（§7），别急着回退定位代码。

---

## 七、未决 / 待办（接手后可能要做）

### 定位代码质量（不阻塞功能）
1. 没有 `IPositionService` 接口，VM 直接依赖具体类。
2. 生命周期绑在页面：`Dispose()` 由 `MapTrackingPageViewModel` 触发，页面不打开就不抓包。
3. `PositionChanged` 在抓包线程触发，由消费者手动 Dispatcher，服务未封装。
4. 静止无数据时 UI 停在旧坐标，可加"静止中·动一下刷新"提示。

### 协议/场景限制
5. **换图 / 4N 六区**：各区独立坐标系（scale 5.47~17.58），一期只做主城；换图会静默打错位置，需在包里找 zone/map 标识。
6. **地图同源**：`map_meta.json` 公式↔json 已验证误差 0，但抓包↔地图的多地标 px/py 严格验证未做。
7. **联机/PVP DPS**：单机靠 field 101+146 记账，联机抓包里没有这对字段、也没有符合伤害结构的字段；需"联机中确实在跳伤害数字"时抓包重新标定。与"解锁"开关无关。
8. **游戏大版本更新**：写死的 field87/channel3/fieldUpper219/41位开销如果变了会失效；先跑 30 秒自检（走动看坐标是否跳），零帧再重抓解析。
9. **Buff 名称**：`skill_effects.json` 2917 条 Buff 只填了 4 条，效果 key 与官方 name key 命名差异大，需单独建映射。

---

## 八、资产与外部工具

| 资产 | 路径 |
|---|---|
| 解包工程（原始资源） | `C:/ARUANJIAN/Neverness To Everness/`（`extracted/` 47 万文件、`stdump/out/*_SkillDes.json`、`map_data/`、`map_tiles/`、`map_png/`） |
| 技能名权威来源 | `stdump/out/*_SkillDes.json`（CUE4Parse 导出的 StringTable，28 个官方表） |
| 地图成品图 | `Assets/NTEMaps/Word_maps/主城_世界地图_51x51.png`（26112²，30MB） |
| 地图瓦片 | `Assets/NTEMaps/Word_maps/主城瓦片/`（2601 张，颜色已转换） |
| 地图元数据 | `Assets/NTEMaps/map_data/{map_meta.json, coords_ALL.json, maps_manifest.json, DT_*.json}` |
| 银行数据 | `Assets/NTEMaps/Bank_mpas/{bank_meta.json, bank_coords.json}` |
| 分析脚本 | `UDP/*.py`、`C:/ARUANJIAN/Neverness To Everness/{export_tiles_for_trustnte.py, export_bank_data.py, make_all_maps_calibrated.py}` |

**环境**：Python 3.14 在 `C:/Users/Administrator/AppData/Local/Programs/Python/Python314/python.exe`（有 numpy + Pillow）；系统 python 没有这两个库，装不了（离线）。.NET SDK + SharpPcap 6.3.1 + Npcap 已就绪。

---

## 九、当前确证状态（接手前的基线）

- 抓包定位：**已完成并实测通过**（用户 07:42 反馈"定位准确"），换服自适应验证 3 次（30102/30192/30212/30238/30180/30514 端口）。
- 编译基线：**0 error，6 个既存警告**（`TemplateMatchNormalizer.cs` CS8604，与定位/DPS 均无关）。
- 最新一次完整部署：`bin/x64/Debug/net8.0-windows10.0.22621.0/win-x64/TrustSP.dll`。
- 源码未被未经授权的改动；分析脚本只在 `UDP/` 和解包工程目录，不污染项目源码。
- 视角实验结论（角色坐标）已写入日志，**但旧方案文档 §1.6 仍写着相机坐标——以本指南 §4.3 为准**。
