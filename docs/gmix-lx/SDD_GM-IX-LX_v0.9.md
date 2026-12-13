# GM-IX-LX 上位机软件设计说明书（SDD）

| 项 | 内容 |
|---|---|
| 文档编号 | SDD-LX-001 |
| 软件版本 | **v0.9** |
| 文档版本 | v0.2（2026-11-25 按源码逐条核对修订；v0.1 为首版） |
| 日期 | 2026-11-25 |
| 状态 | 现行正本：v0.9 设计基线 |
| 适用范围 | `products/gmix-lx`（`GmixLx.sln` 全部工程、`config/`） |
| UI 分册 | [SDD_GM-IX-LX_UI_v0.1.md](SDD_GM-IX-LX_UI_v0.1.md)（编号 SDD-LX-001-A：界面结构、交互、视觉与 WinForms→WPF 映射） |
| 上游依据 | [products/gmix-lx/README.md](../../products/gmix-lx/README.md)、[统一数据契约 v0.7](../contracts/统一数据契约_v0.7.md)、[GM-IX 数据与处理规范 v1.0](../contracts/GM-IX_数据与处理规范_v1.0.md) |
| 关联文档 | [ADR-001 WPF 与 .NET 10](ADR-001_WPF与NET10.md)、[迁移清单 WPF/.NET 10](迁移清单_WPF_NET10.md)、[UI 基线 2026-11-23](基线_UI_2026-11-23.md)、[8 峰判定对齐 Demo v0.1](../detection/8峰判定对齐Demo与电平偏移参数_v0.1.md)、[GM-IX 硬件与 SDK 接入核查](../detection/GM-IX_硬件与SDK接入核查_2026-11-16.md)、[GM-IX 测试报告](../detection/GM-IX_测试报告_2026-11-16.md) |

## 0 核对状态（2026-11-25）

本版对 `products/gmix-lx/src` 全部源码、`config/` 与被引用文档做了静态核对，**没有运行构建、测试或真机**。核对后仍存在的“文档与软件不一致”分三类，全部登记在 §13：

| 类别 | 含义 | 条目 |
|---|---|---|
| 软件尚未落实文档要求 | 文档描述的是 v0.9 应有状态，代码还没做到 | 版本号（TBD-LX-12）、CSV 复现字段（TBD-LX-13）、测试缺口（TBD-LX-14） |
| 文档已对齐、仍需裁决 | 2026-11-25 已改文档消除矛盾，默认值与发布范围仍需产品定 | 发布形态（R-LX-07）、偏移默认值（R-LX-08） |
| 代码内的陈旧注释/命名 | 行为已改，注释和参数名没跟上 | R-LX-09 |

凡本文与源码不一致时，以源码为准并回改本文；凡源码与本文的“应有口径”不一致时，登记 TBD，不静默改口径。

## 1 文档定位

### 1.1 本文回答什么

本文是 GM-IX-LX **v0.9 全软件**的设计正本，回答：软件由哪些工程组成、每层的职责与不变量、设备如何接入、64 路指标如何编排与落盘、线程与资源如何管理、如何验证与发布、还有哪些未闭合项。

界面结构、控件行为、视觉令牌与 WPF 迁移映射的细节不在本文重复，统一见 UI 分册 [SDD-LX-001-A](SDD_GM-IX-LX_UI_v0.1.md)。

### 1.2 不在本文范围

| 内容 | 归属 |
|---|---|
| 厂商 SDK 的 C 接口原文与字段含义 | `references/YinXun_2/`、[GM-IX 硬件与 SDK 接入核查](../detection/GM-IX_硬件与SDK接入核查_2026-11-16.md) |
| OCS 1×8 / 8×8 串口协议与实测 | [OCS_控制协议分析](../detection/OCS_控制协议分析.md)、[OCS_协议实测报告](../detection/OCS_协议实测报告_2026-11-11.md) |
| 11 列指标公式与 8 峰判定的推导 | [8 峰判定对齐 Demo v0.1](../detection/8峰判定对齐Demo与电平偏移参数_v0.1.md)、[RL/IL 算法对比 v0.1](../detection/RL_IL算法对比_DEMO与平台_v0.1.md) |
| L1/L2 契约字段语义 | `docs/contracts/` |
| 检测平台（OCS + OFDR 主线）的设计 | [SDD 检测平台 v0.1](../detection/SDD_检测平台_v0.1.md) |

## 2 产品与版本定义

| 项 | v0.9 取值 |
|---|---|
| 产品代号 | GM-IX-LX（窗口标题“光脉芯测 GM-IX-LX OFDR”） |
| 定位 | 检测平台「仅GM-IX OFDR」的专用裁剪版；不替代 `products/detection` 主线 |
| 设备 | GM-IX（`YinXun2`）：UDP `192.168.1.199:10086` + `ocs_measurement.dll`；OCS 1×8 与 8×8 串口 |
| 来源 | 2026-11-23 自 `products/detection` fork，移除昊衡 LGA50-D 接入、跳线维护与指纹采集 |
| 运行环境 | Windows 10/11 x64，.NET 10（`products/gmix-lx/global.json` 固定 SDK 10.0.404） |
| 发布形态 | 自包含文件夹发布（`win-x64`、非单文件），免装 .NET Desktop Runtime |
| 发布 UI | WPF（`GmixLx.App.Wpf`）为目标发布形态，WinForms（`GmixLx.App`）为回退基线；**是否随首版一起发布仍开放**（TBD-LX-03），见 R-LX-07 |
| 版本口径 | “v0.9”目前只是文档给软件定的版本号：程序集、界面、发布目录里都没有 0.9（exe FileVersion 为 1.0.0.0），落位见 TBD-LX-12 |

## 3 总体架构

### 3.1 组件与依赖

```text
┌──────────────────────────────────────────────────────────┐
│ GmixLx.App.Wpf  (目标发布 UI, net10.0-windows, WPF)       │
│ GmixLx.App      (WinForms, 回退基线, 同解决方案)          │
└──────────────────────────┬───────────────────────────────┘
                           │ 只依赖 Core + Orchestration；不出现 Vendor 类型
┌──────────────────────────▼───────────────────────────────┐
│ GmixLx.Orchestration                                     │
│  YinXun2Station / YinXun2SingleSession                   │
│  YinXun2CurveSource / YinXun2CurvePreparation            │
│  MetricTableRunner / YinXun2MetricsMapper / MetricTableCsv│
│  BatchRunner…（继承自检测平台，UI 未接入）                │
└──────────┬───────────────────────────────┬───────────────┘
           │                               │
┌──────────▼───────────┐        ┌──────────▼─────────────────┐
│ GmixLx.Vendor        │        │ Gmix.Core（历史设备线，冻结）│
│  YinXun2NativeSdk    │        │  Gmix.Data 批次/记录类型     │
│  YinXun2Client       │        └────────────────────────────┘
│  Ocs1x8 / Ocs8x8     │
└──────────┬───────────┘
           │
┌──────────▼───────────────────────────────────────────────┐
│ GmixLx.Core（纯域模型：8 峰、指标、标定、枚举）           │
└──────────────────────────────────────────────────────────┘
           │
   GM-IX 设备（ocs_measurement.dll）+ OCS 1×8 / 8×8
```

### 3.2 工程清单

| 工程 | 目标框架 | 引用 | 职责 |
|---|---|---|---|
| `GmixLx.Core` | `net10.0` | BCL | 纯域模型：曲线配置、8 峰与指标计算、参考标定、峰事件过滤、状态/错误分类枚举 |
| `GmixLx.Vendor` | `net10.0` | Core、`System.IO.Ports` 8.0.0 | 厂商归口：SDK 绑定与句柄、OCS 串口客户端、协议常量 |
| `GmixLx.Orchestration` | `net10.0` | Core、Vendor、`Gmix.Core` | 台架装配、单路/批量会话、偏移注入、参考系翻译、CSV 导出、继承的批次能力 |
| `GmixLx.App.Wpf` | `net10.0-windows` | Core、Orchestration | 目标发布 UI（WPF）：单实例、两页签、曲线控件 |
| `GmixLx.App` | `net10.0-windows` | Core、Orchestration | WinForms 回退基线，保留在解决方案，口径必须与 WPF 版一致 |
| `GmixLx.Tests` | `net10.0` | Core、Vendor、Orchestration、`Gmix.Core` | 控制台测试与真机入口（无第三方测试框架） |

公共编译约束：`TreatWarningsAsErrors=true`（0 警告）、`Nullable=disable`、`ImplicitUsings=disable`、`x64`（App/App.Wpf/Tests）。

两项容易踩到的构建事实：

- 被引用的 `Gmix.Core` 目标框架是 **`net8.0`**（随根目录的 SDK 8 构建），由 net10.0 的 Orchestration 向上兼容引用。
- **构建与发布必须在 `products/gmix-lx` 下执行**：只有该子目录的 `global.json` 固定 10.0.404，仓库根目录是 SDK 8。
- 全解决方案唯一的 NuGet 依赖是 Vendor 的 `System.IO.Ports` 8.0.0。图标：两页版 `GmixLx.App` / `GmixLx.App.Wpf`（GM-IX-LX v1.0）沿用 `products/gmix/Assets/guangmai.ico`（红）；内部测试单页版 `GmixCk.App`（窗口标题 GM-IX-CK v0.9；历史名 GM-IX-CH v1.0）使用 `products/gmix-lx/Assets/guangmai.ico`（蓝紫，2026-11-26 由红版转换）。

### 3.3 依赖不变量

1. `GmixLx.Core` 只依赖 BCL：不碰 UI、不做 IO；读文件的唯一例外是 `YinXun2ReferenceCalibration.Load`（标定加载）。
2. 厂商类型、`DllImport`、原生句柄、协议字节只允许出现在 `GmixLx.Vendor`（现存例外见 R-LX-06）。
3. `GmixLx.App*` 源码只引用 `Core + Orchestration`，不出现 `GmixLx.Vendor` 类型；程序集闭包含 Vendor 是设计内（Orchestration 需要）。
4. 单位换算只发生一次：IL/RL 的参考系换算在 `YinXun2MetricsMapper`，距离换算在曲线源/映射器；UI 只格式化。
5. 电平偏移只在 Orchestration 注入一次（§6.4）。
6. 指标口径不变：Core 每路输出 **8 项指标**（3×IL、3×RL、DUT 光程、链路长度），组别/IN/OUT 三列由 CSV 层组装成 11 列；列名、列序与公式不变。`RL` 为设备内部参考，不是绝对回损。
7. 配置是不可变快照：`CurveMetricsConfig` 每次采集前派生新实例，运行中不热改。

### 3.4 与检测平台的关系

| 维度 | GM-IX-LX v0.9 | 检测平台 |
|---|---|---|
| 设备 | 仅GM-IX + OCS 1×8/8×8 | GM-IX + 昊衡 LGA50-D + OCS |
| UI | WPF（WinForms 保留为回退） | WinForms |
| 路径数 | 64（8 IN × 8 OUT） | 64（含 LGA50 路径） |
| 产物 | 指标表 CSV（内存曲线不落盘） | `detection.json` 批次记录 + CSV |
| 批次/组提交 | 继承但未接入 UI（TBD-LX-09） | 已接入 |

裁剪时的取舍：保留与GM-IX设备相关的曲线源、标定、指标表、OCS 与曲线渲染；删除 LGA50 曲线源、`OfdrClient`、跳线绑定与指纹比对。参考系锚点（`4.44 m` / `10.6005 m` / `0.000185 m/行`）仅作为判据坐标沿用，不代表接入 LGA50 设备。

## 4 领域模型与计算口径（Core）

### 4.1 `CurveMetricsConfig` 字段

| 字段 | 默认值 | 语义 |
|---|---|---|
| `PeakThresholdDb` | **−77.5** | 峰判定绝对阈值（dB），严格 `>` 过阈 |
| `PeakMergeGapRows` | **50** | 相邻过阈段的未过阈行数 ≤ 50 时合并为一个峰 |
| `AvgHalfWindowRows` | **250** | IL 局部平均半窗（行），A/D/BB/CC 四点共用 |
| `LevelOffsetDb` | 0.0 | 曲线整体平移量（dB_rel→dBm 的绝对功率参考）；仅记录与注入，Core 不自行叠加 |
| `MarkAM` / `MarkDM` | 0.5 / 6.5 | A/D 标记位置（米），换算为行号使用；指标表页会覆盖为参考系锚点 |
| `MetersPerRow` | 0.0002 | 行→米系数；台架装配时替换为原生点距 0.0004258363425773126 |
| `SroBase` | 0.0 | IL-DUT 标量基准修正 |
| `SriByIn` / `SroByOut` / `SrbByIn` / `SrcByOut` | 各 8×0.0 | 通道级基准修正；用到时长度必须为 8 |

`RowOfMeters` 对 `MetersPerRow` 做有限正数校验；`Clone()` 深拷贝四个通道数组，供“参考系判据 → 原生轴判据”派生使用。已删除项 `PeakThresholdMode`、`NoiseFloorMarginDb`、`PeakMergeGapM`、`AvgHalfWindowM`、`ResolveThreshold` 在 `products/gmix-lx` 内零命中；`NoiseFloorMedian` 保留，仅供诊断。

### 4.2 8 峰判定（`CurveMetrics.FindPeaks`）

1. 从下标 0 起扫描，电平 `> threshold` 的连续段记为一个候选段，同时记录段内最大点与峰值；
2. 相邻候选段之间未过阈行数 `gap <= mergeGap` 时合并（保留较大峰值点）；
3. 每个峰计算 mW 加权质心 `Σ(i·10^(L/10)) / Σ(10^(L/10))`；权重和为 0 时退化为段中心；
4. `Compute` 要求峰数**恰好 8 个**，否则整行判不可计算。

### 4.3 指标计算

标记（行号）：

```text
A  = Round(MarkA / MetersPerRow)          D  = Round(MarkD / MetersPerRow)
B  = Round(peaks[3].Centroid)             C  = Round(peaks[6].Centroid)
BB = Round((peaks[3]+peaks[4])/2)         CC = Round((peaks[5]+peaks[6])/2)
E  = Round(peaks[7].Centroid)
```

`peaks` 下标从 0 起（`peaks[3]` 是第 4 个峰）；`Round` 为 `Math.Round`，中点取偶。

计算（`mw[i] = 10^(L[i]/10)`）：

| 列 | 公式 |
|---|---|
| IL-DUT | `(L̄(A) − L̄(D)) / 2 + SroBase + SRI[IN] + SRO[OUT]` |
| IL-IN | `(L̄(A) − L̄(BB)) / 2 + SRB[IN]` |
| IL-OUT | `(L̄(CC) − L̄(D)) / 2 + SRC[OUT]` |
| RL-DUT | `10·log10(Σ_{A..D} mw)` |
| RL-IN | `10·log10(Σ_{A..BB} mw)` |
| RL-OUT | `10·log10(Σ_{CC..D} mw)` |
| DUT 光程(m) | `(C − B) × MetersPerRow` |
| 链路长度(m) | `E × MetersPerRow` |

`L̄(x)` 为 `[x−250, x+250]` 行区间（**含两端点**）功率平均后转 dB，越界钳到数组两端。IL 是同一曲线上两点的功率差，因此**与电平偏移无关**；RL 是区间功率求和，随偏移整体平移一次。

### 4.4 失败语义（按 `Compute` 内的实际判定顺序）

| 场景 | 行为 |
|---|---|
| `inChannel` / `outChannel` 不在 1..8 | 抛 `ArgumentOutOfRangeException` |
| `AvgHalfWindowRows < 0` | 抛 `InvalidOperationException` |
| 空曲线 | `Failure="空曲线"`，指标 `NaN`，`PeakCount=0` |
| 峰数 ≠ 8 | `Failure="峰数 N ≠ 8"`，指标 `NaN`，`PeakCount=N` |
| 标记点越界（A<0、D>末行、A≥D、BB/CC 不在 [A,D]） | `Failure="标记点越界（A= BB= CC= D= ，点数=）"`（全角括号） |
| 曲线含 `NaN`/`Infinity` | 抛 `InvalidOperationException`，**但校验排在上面三项之后**：非法点在找峰时按“过阈”处理（`NaN <= threshold` 为假），可能先以“峰数 ≠ 8”返回而不是抛异常（R-LX-05） |
| 通道修正数组长度 ≠ 8 | 抛 `InvalidOperationException`（仅在该数组被读取时触发） |
| 区间功率和为 0 | 该项输出 `NaN`，不抛异常 |

失败行一律 `NaN` + `Failure` 文本，避免界面把 `0.000` 误读为真实测量值。

### 4.5 参考标定（`YinXun2ReferenceCalibration`）

“代码默认”指属性初始化值；“文件值”指 `config/yinxun2_reference_calibration.json` 的当前内容。

| 字段 | 代码默认 | 文件值 | 含义 |
|---|---|---|---|
| `AxisA` / `AxisBM` | 无 | 0.964511776 / 1.089573026 m | 距离传递：`d_yx = AxisA × d_lga + AxisBM` |
| `DbAlpha` | 无 | 0.9985（±0.0051） | 设备 dB 刻度：原生 IL = `DbAlpha` × 真值 IL；IL 换算时 **÷alpha** |
| `DbBeta` | 无 | 94.183066 | dB 传递截距；运行期不使用（差值中抵消，RL 保持设备内部参考） |
| `LevelOffsetDb` | 无 | −90.0 | 厂商 GUI 刻度偏移（TBD-Y17：显示平移，不是绝对 RL 标定）。WPF 与指标表入口不取此值，WinForms 曲线页取它作固定偏移，见 R-LX-08 |
| `InternalReferencePeakM` | 无 | 1.089573 | 内部参考峰位置 |
| `YinXunPitchM` | 0.0004258363425773126 | 同左 | GM-IX原生点距（m） |
| `Lga50PitchM` / `Lga50PointCount` | 0.000185 / 82152 | 0.000185 / 82152 | 参考系网格参数 |
| `MaskBeforeLga50M` | 0.2 | 0.2 | 内部段屏蔽边界（参考系米） |
| `VendorRoiStartM` | 3.5 | 3.5 | 厂商 ROI 起点（仅厂商汇总 IL/RL 使用，8 峰传递不用） |

- `Load(path)` 的路径由调用方给出（App 经 `AppPaths` 解析）。`axis`/`db` 节点缺失即抛 `InvalidDataException`；其余字段在 `Load` 中缺失按 0 处理，因此轴与 dB 参数**完全依赖 json**。
- `Validate()` 逐项做有限性/正负校验，非法抛 `InvalidDataException`；**不校验** `VendorRoiStartM`。`YinXun2Station.Create` 开头调用，失败即拒绝开批。
- 点距、82152、0.000185 在属性初始化与 `Load` 各写一遍，点距还与 Vendor 的 `PitchM` 常量重复（R-LX-09）。

### 4.6 枚举与错误分类

| 类型 | 取值 | v0.9 用途 |
|---|---|---|
| `BatchState` | Idle / SelfCheck / Running / Paused / Aborting / Aborted / Completed / CompletedWithFailures | 继承的批次状态机；v0.9 UI 未使用（TBD-LX-09） |
| `PathState` | Pending / Switching / Settling / Scanning / Computed / Failed / NotAttempted | 同上 |
| `Connectivity` | Ok / NoPeak / InvalidFrame / NotComputed | 同上 |
| `CalibrationStatus` | Calibrated / Uncalibrated / Mismatch | 同上 |
| `AttentionFlag` | MeasurementFailed / CalibrationInvalid / NoPeak / … | 同上 |
| `ErrorClass` | **None** / Transport / Protocol / Device / Measurement / Calibration / Baseline / Configuration | **现行使用**：Vendor 出口分类，Orchestration 按类决定“废本行/停整批” |
| `DetectionException` | 携带 `ErrorClass` | 统一异常基类；OCS 侧例外见 §5.2 |

另有两个 Core 文件不在此表：`PeakEventFilter`（曲线页峰事件表过滤）与 `CurveMapping`（轴映射）；`PeakEventStatus` 枚举定义在 `PeakEventFilter.cs`，不在 `DetectionEnums.cs`。

## 5 设备接入层（Vendor）

### 5.1 GM-IX SDK 绑定

| 项 | 取值 |
|---|---|
| DLL | `ocs_measurement.dll`（`customer/` 根），依赖库在 `acquisition/bin` |
| 绑定入口 | `ocs_open_device` / `ocs_set_analysis_roi` / `ocs_acquire_measurement_v4` / `ocs_release_result_v4` / `ocs_close_device` |
| 句柄 | 仅 `YinXun2NativeSdk` 持有；**重复 `Open` 抛 `Configuration` 异常**（不是静默返回），`Close` 幂等；DLL 加载后常驻不卸载 |
| 参数 | `m`（空间平均，默认 1）、`n`（时间平均，默认 4） |
| 帧 | 160000 点，步距 0.0004258363425773126 m，轴末端 ≈ 68.133389 m |
| ready 语义 | `SpectrumAverageReady ≠ 0` 才算完成帧；`AcquireReady` 循环丢弃中间帧，不用中间帧凑数 |
| 超时 | `YinXun2Client` 默认 3000 ms，台架与界面另传 15000 ms；超时只在两次完整采集之间检查，单次原生采集不可中断；超时按 `Measurement` 错误上报 |
| 错误映射 | rc 0 成功；−1 → `Configuration`；−2 → `Measurement`；−3 及其余 → `Device`；厂商错误文本（512 字节缓冲）随消息上报 |
| 线程 | 原生调用在 `lock` 内串行化；**锁是实例级**，两个 `YinXun2NativeSdk` 实例互不排斥（§8）；结果立即复制为托管数组并 `release` 原生结构 |

`YinXun2Measurement` 为托管快照：`DistanceM[]`、`LevelsDb[]`、`AverageCount`、`AverageReady`、`LossStatus`、`RoiIlStatus` / `RoiRlStatus`、ROI 汇总 IL/RL、峰数组（`PeakDistanceM` 及各峰的 `LossStatus` / `IlStatus` / `RlStatus`）。

### 5.2 OCS 1×8 / 8×8 串口

| 项 | 1×8 | 8×8 |
|---|---|---|
| 波特率 | 9600 | **115200**（厂商文档写 9600，与实物不符） |
| 命令 | `SETSW1-yy`（yy=0 断开）、`QURSW?` | 整矩阵 `SETSW<8 位>`、`QURSW?`、单路 `SETSWn-mm` |
| 超时 | 300 ms（`YinXun2Station.Create` 注入，不在常量文件） | 300 ms |
| 状态模型 | `Ocs1x8State`（单一输出，0=断开） | `Ocs8x8State`（8 输出，占用检测、单位矩阵、不可变 `With`） |

- 帧以 `<` 起、`>` 止，最大 256 字节；`<OK>` / `<ERROR>` / `<ER_SetValue>` 三类通用回包。回包缺定界符、超长、**含问号**一律 `Protocol` 错误。
- `SETSW` 回包必须与请求一致（命令级回读），不一致按 `Device` 错误上报。
- 8×8 发送前按已知矩阵查占用，状态未知时先 `QueryAll`；“输出已被占用”的路由冲突归 `Configuration`。
- **`OcsException` 不继承 `DetectionException`**，错误类别属性名是 `Class` 而不是 `ErrorClass`；`Orchestration` 靠 `catch (YinXun2Exception)` 分级，OCS 异常一律上抛中止整批。
- 协议常量（定界符、命令字、回包字面量、波特率、取值域）集中在 `OcsProtocolConstants.cs`。

### 5.3 协议常量归口

| 文件 | 内容 |
|---|---|
| `YinXun2ProtocolConstants.cs` | DLL 名、SDK 目录布局、默认 m/n、点数/点距/轴末端、rc 与 loss_status 取值 |
| `YinXun2NativeApi.cs` | P/Invoke 声明、结构体布局、库加载与符号绑定 |
| `OcsProtocolConstants.cs` | 定界符、命令字、回包字面量、波特率、通道取值域、型号 token |

Vendor 目录另有 `IOcsTransport`、`IYinXun2Sdk`、`OcsClientBase`、`OcsException`、`OcsResponseParser`、`OcsSerialTransport` 及三个客户端/测量类型。其它文件出现字节偏移或协议字符串即视为违规；现存例外是 `OcsResponseParser.cs` 两处硬编码的 `"SW"` 前缀（R-LX-06）。

## 6 编排层（Orchestration）

### 6.1 `YinXun2Station`（台架装配）

`Create(sdkDirectory, port1x8, port8x8, calibration, metrics, m, n, roiStartM, roiEndM, readyTimeoutMs)` 顺序：

1. `calibration.Validate()`；
2. 构造 `YinXun2Client` + 两个 OCS 客户端（串口与 300 ms 超时在此注入）；
3. `client.Open` → `client.SetAnalysisRoi` → `ocs1x8.Open` → `ocs8x8.Open`；任一步失败，**依次** `Dispose` client、1×8、8×8 后重抛（此时曲线源尚未构造）；
4. 构造 `YinXun2CurveSource`（持有 client + 标定 + ready 超时，默认 3000 ms）；
5. 把**参考系判据**派生为**原生轴判据**（`YinXun2PathMeasurer.ToNativeConfig`），连同 `YinXun2MetricsMapper` 一起装配 `MetricTableRunner`。

`Dispose` 顺序：曲线源 → client → 1×8 → 8×8（曲线源的 `Dispose` / `End()` 目前是空实现）。`DefaultTemporalAverageN` 与 `NativePitchM` 从 Vendor 常量转出，供 App 读取而不跨层引用 Vendor。

### 6.2 `YinXun2SingleSession`（单路调试会话）

- `Open(sdkDirectory, m, n, roiStartM, roiEndM, levelOffsetDb)`：建会话、设 ROI、记录偏移；m/n/ROI/偏移全部由调用方给出（默认 ROI 未文档化，TBD-Y03，不猜值）；
- `SetRoi` 运行中可改；改 m/n 或偏移必须重开会话（界面在 `AcquireFrame` 内自动判断并重开）；
- `Acquire(thresholdDb, mergeGapRows)`：取一帧 ready → 复制 → 叠加会话 `LevelOffsetDb` → 把 DUT < 0.005 m 的近端死区压到后段中位电平（`MaskNearEnd`，只覆盖内部/连接器残余峰，避免误伤近端真实短反射）→ 全量程 `FindPeaks` → 只保留位置 ≥ 0.05 m 的峰（`PeakStartM`，事件表起点）→ 返回 `YinXun2SingleFrame`（原生轴距离、电平、ROI 汇总、峰表、阈值、耗时）；
- ready 超时常量 15000 ms。

### 6.3 `YinXun2CurveSource` / `YinXun2CurvePreparation`

| 项 | 规则 |
|---|---|
| 轴 | 不重采样、不改步距；显示轴 `x = AxisOffsetM + i × AxisScaleM`，其中 `AxisScaleM = YinXunPitchM / AxisA`、`AxisOffsetM = −AxisBM / AxisA` |
| 内部段屏蔽 | 距离 < `ToYinXunDistance(MaskBeforeLga50M)`（文件值 0.2 m）的点替换为后段中位电平，避免内部反射成为第 9 个峰 |
| 电平偏移 | **不在此层叠加**（唯一注入点在 §6.4） |
| 失败 | 帧点数不足/长度不一致 → `null + "厂商帧点数不足（N 点）"`；`YinXun2Exception` 且 `Measurement` 转 `null + failure`；其余 `YinXun2Exception` 重抛 |
| 复制 | 厂商帧可能被复用，处理前一律 `Clone()` |

### 6.4 `MetricTableRunner`（64 路指标表）

遍历：IN 1..8 外层、OUT 1..8 内层（共 64 行），顺序固定。`MetricTableOptions` 默认 `SamplesPerPath=1`、`SettleMs=50`。

每行流程：

1. `cancel.ThrowIfCancellationRequested()`；
2. IN 变化时才 `ocs1x8.SetOutput(in)`（实测切换 17~67 ms）；
3. `ocs8x8.SetMatrix(矩阵)`：只置 `matrix[in-1]=out`，其余 0——整矩阵一次写清，避免单路命令“输出已被占用”冲突（实测 ~148 ms）；
4. `SettleMs` 稳定；
5. `Accumulate`：重复 `SamplesPerPath` 次取曲线；**取到曲线后先 `Clone` 并叠加 `LevelOffsetDb`**，再写 `row.LevelsDb`、记录阈值/行数/偏移快照、`CurveMetrics.Compute`、`mapper.ToReport`；
6. 成功样本算术平均；`valid == 0` 时用最后一个失败原因标记该行，指标保持 `NaN`。

两个容易误读的细节：`SamplesPerPath > 1` 时 `row.LevelsDb` 是**最后一次**取到的曲线，不是平均曲线；双击行看到的也是这一条。

错误分级：

| 异常 | 处置 |
|---|---|
| `YinXun2Exception` 且 `ErrorClass.Measurement` | 只废当前行，记录 `Failure`，继续下一行 |
| 其他 `ErrorClass`（Transport/Protocol/Device/Configuration），含 OCS 异常 | 上抛，中止整批 |
| `OperationCanceledException` | 上抛到 UI，显示“已停止（未完成）” |

行结果经回调 `onRow` 逐行返回；中止或取消时 `Run` 不返回结果，**已完成的行只存在于 `onRow` 已交付的集合中**，界面据此保留已算出的行。UI 用 `SynchronizationContext.Post` 回 UI 线程。

### 6.5 参考系翻译（`YinXun2PathMeasurer` / `YinXun2MetricsMapper`）

- `DefaultReferenceMetrics()`：`MetersPerRow=0.000185`、`MarkAM=4.44`、`MarkDM=10.6005`（参考系锚点）；
- `ToNativeConfig`：`Clone` 后只改步距（原生点距）和 A/D（经 `ToYinXunDistance` 换到原生轴），其余判据字段原样保留；
- `ToReport`：IL 三项 `÷ DbAlpha`；RL 三项**不换算**（设备内部参考，TBD-Y11）；`DutPathM ÷ AxisA`；`LinkLengthM` 经 `ToLga50Distance`。

### 6.6 继承的批次能力（UI 未接入）

`BatchRunner`、`PathExecutor`、`GroupPipeline`、`DetectionStore`、`RecoveryService`、`MetricsReader`、`IGroupProducer` 七个文件保留自检测平台（与 `Detection.Orchestration` 同名文件行数一致），两个 App 工程对它们零引用。它们依赖 `Gmix.Core`（`net8.0`）的批次/组记录类型。

两点限制：

- **v0.9 的 UI 不走这些类，也不生成 `detection.json`**；是否接入由 TBD-LX-09 决定。
- `IGroupProducer` **没有产品实现**，只有测试用的 `FakeGroupProducer`，继承链路目前接不了真机。

### 6.7 结果落盘（`MetricTableCsv`）

- 唯一产物是用户显式导出的 CSV，内存曲线不落盘；
- 表头固定 13 列：`组别,IN端口,OUT端口,IL-IN(dB),IL-DUT(dB),IL-OUT(dB),RL-IN(dBm),RL-DUT(dBm),RL-OUT(dBm),DUT光程(m),链路长度(m),有效采样,备注`；
- 数值 `F3` + 不变文化，`NaN` 输出空串，备注中的半角逗号替换为全角逗号；
- UTF-8 **带 BOM**（Excel 直接打开中文不乱码）；
- 已知缺口（TBD-LX-13）：「组别」列写入的是 `row.InChannel`，与 IN端口 同值；`MetricTableRow` 上已有的 `LevelOffsetDb` / `PeakThresholdDb` / `PeakMergeGapRows` / `AvgHalfWindowRows` 快照**未输出**。

`MetricTableRow` 共 23 个字段（另含只读 `Succeeded`）；`MetricTableResult.DescribeFailures(maxItems=3)` 按条数降序汇总失败原因。

## 7 UI 层

### 7.1 启动与单实例（WPF）

`App.OnStartup`：先抢命名互斥体 `GmixLx.App.Wpf.SingleInstance`；第二份实例按进程名找到已有窗口并 `ShowWindow(SW_RESTORE)` + `SetForegroundWindow`，随后 `Shutdown()`；抢到互斥体后在 UI 线程同步预热曲线控件（`CurvePlotControl.Prewarm`，实测 200 ms 量级）再创建 `MainWindow`。

### 7.2 主窗口

| 区域 | 内容 | 绑定 |
|---|---|---|
| 页签 1 | 距离域曲线（默认） | `views:DeviceDebugView` |
| 页签 2 | 指标表 | `views:MetricTableView`，DataContext = `MainViewModel.MetricTable` |
| 状态栏 | 左：`StatusText`（颜色随 `StatusTone`：Normal/Accent/Danger/Success）；右：`SdkStatusText`（“SDK 就绪/缺失”）+ 时钟 | `MainViewModel`；时钟由 code-behind 的 1 s 定时器刷新，不是绑定 |

### 7.3 距离域曲线页（原生轴）

- 参数：采集次数（时间平均 n，1~100）、起点 (m)、终点 (m)、显示上限 (m)；**空间平均 m 固定为 1，界面不可调**；
- 按钮：单次采集、连续采集（开始后按钮变为“停止”，节拍 50 ms）、保存数据；
- 右侧：ROI IL / ROI RL 卡片、曲线区、峰事件表（序号/位置 (m)/RL (dB)/状态，只列位置 ≥ 0.05 m 的峰）。

坐标与偏移：

| 项 | 实际行为 |
|---|---|
| 坐标系 | **原生轴米**：`Plot.XScale = frame.PitchM`、`XOffset = 0`；起点/终点直接下发 SDK 的 `SetAnalysisRoi`，不经参考系换算 |
| 起点/终点默认值 | 修改“显示上限”时自动重算为视窗的 10%~90% |
| ROI RL 卡片 | SDK 原值 **+ 电平偏移** |
| ROI IL 卡片 | SDK 原值，**不加偏移** |
| 偏移变化 | 下次采集时重开会话 |
| 参考线 | **只影响显示**：默认落在阈值上，拖动后不回写判定阈值，也不再被后续帧覆盖 |
| 阈值/合并行数 | ViewModel 常量 −77.5 / 50，界面不可调 |

⚠ 曲线页的起点/终点与指标表页的 A/D **不是同一套坐标**（前者原生轴、后者参考系），数值不能直接对照（R-LX-04）。

曲线交互：滚轮缩放、左键拖动平移、A/B 游标拖动、悬停十字线与读数、峰顶电平标签、ROI 底纹随 A/B 同步、阈值虚线、可拖动参考线；右键菜单：导出图片…（PNG）、复位视图、显示峰。

渲染：`DrawingContext` 逐像素 `DrawLine` + **单级** min/max 分块（`MinMaxPyramid`，块大小 512）。重绘依赖 WPF 渲染节拍（依赖属性带 `AffectsRender`，交互处直接 `InvalidateVisual`），代码里**没有帧合并定时器**。峰顶标签只画前 16 个峰。

### 7.4 指标表页

- 连接卡：1×8 串口（默认 COM4）、8×8 串口（默认 COM3）、采样次数、空间平均 m、时间平均 n；
- 判据卡：开始位置 A(m)、终止位置 D(m)、**电平偏移(dB)**（与曲线页共用 `AppSettings`）；
- 表格：64 行 × 12 显示列（两行表头；测试组别、IN、OUT、IL-IN/DUT/OUT、RL-IN/DUT/OUT（dBm）、DUT 光程、链路长度、状态）；
- 顶部汇总：整体状态 chip（未开始/进行中/PASS/FAIL/部分完成）、有效/失败/待采集计数、用时、失败原因摘要；
- 双击有曲线数据的行打开 `CurveWindow`（只读内存曲线）；无曲线时在**状态栏**提示“该行尚未采集，无曲线可显示”。

开批前校验（任一失败则拒绝开批、状态栏“参数错误：…”）：SDK 目录存在、标定文件可加载、A 为正、D > A、偏移在 −200~200 dB、m ∈ 1..20、n ∈ 1..100、采样次数 ∈ 1..20。**未校验**：A/D 上限、串口号格式。

坐标：厂商 ROI 由 A/D 经 `calibration.ToYinXunDistance` 换到**原生轴米**后下发；曲线视窗 `ViewStartM/ViewEndM` 取 A/D 的**参考系米**原值。

### 7.5 共享设置与视觉

- `AppSettings.Current` 是**唯一**偏移文本源（`LevelOffsetText`，初始值 `"0"`，不持久化）；只有指标表页有输入框并做范围校验，曲线页只读，非法文本按 0 生效；
- WPF 界面的偏移不从标定文件取默认值，`LevelOffsetText` 初始为 `"0"`；WinForms 曲线页则固定取标定值（−90）且不提供输入框（R-LX-08）；
- `AppPaths` 从 exe 目录逐级向上（直到盘符根）查找两条仓库相对路径，取第一个命中；找不到返回 `null`，由调用方按固定文案报错，不静默兜底；
- 颜色、字体、间距、圆角、表格行高收敛在 `Themes/Tokens.xaml`；界面基本没有散落色值，仅曲线控件有若干兜底色。

### 7.6 WinForms 回退版

`GmixLx.App` 仍在解决方案中，作为 WPF 出问题时的回退基线；两版共用同一套 Core/Orchestration 口径（阈值 −77.5、50/250 行、偏移唯一注入），但偏移默认值不一致：WPF 与 WinForms 指标表为 0，WinForms 曲线页取标定值（R-LX-08）。四个界面文件与 WPF 四个界面一一对应，静态核对其引用的成员在 Core/Orchestration 中均存在（未构建）。打包规则要求一套发布产物只含一套 App（M-46，未完成）。

## 8 线程、生命周期与资源

| 执行流 | 机制 | 回 UI 线程 |
|---|---|---|
| 指标表批次 | `Task.Run` + `YinXun2Station.Create` + `Runner.Run`；`_running` 拒绝重复开始；`CancellationTokenSource`；`using` 释放 station | `SynchronizationContext.Post` 逐行回投 |
| 曲线页单次/连续采集 | `Task.Run` + `await`；以 `_cts != null \|\| _acquiring` 拒绝重入；同一时刻只允许一个采集任务 | `await` 回到捕获的上下文 |

约束：

1. **UI 线程零设备 IO**：SDK、串口均在后台任务；文件导出走保存对话框。
2. **取消**：两页各持 CTS；停止后置空并释放。
3. **资源成对释放**：station 释放曲线源/client/OCS；会话 `Dispose` 幂等；窗口关闭时取消并释放。
4. **单实例**：进程级互斥体，避免两份程序同时操作设备。
5. **跨页设备互斥**（原 TBD-LX-08，2026-11-25 收敛）：GM-IX SDK 同一时刻只容一个采集会话，两个句柄并存会导致后来的 `ocs_acquire_measurement_v4` 报 `mla_upringbuffer_start failed (-1)`。`DeviceSessionRegistry` 登记曲线页缓存会话；指标表开表前 `CloseAll()` 关闭并通知曲线页让位（连续采集静默停止）；曲线页在句柄已释放或遇设备类错误时重建会话并重试一次。Vendor 的锁只保护单个句柄，跨页互斥由该登记处承担。

## 9 状态与错误呈现

| 场景 | 表现 |
|---|---|
| 参数非法（A/D 非法、偏移越界、m/n/采样次数越界） | 状态栏红字“参数错误：…”，拒绝开批 |
| SDK 目录或标定缺失/加载失败 | 状态栏红字，列出应存在的相对路径 |
| 单行测量失败（峰数 ≠ 8、越界、超时） | 该行 `—` + 灰色，汇总摘要给出原因，不中止整批 |
| 设备/传输/协议错误 | 中止整批，状态栏红字显示原因；已完成的行保留 |
| 用户停止 | “已停止（未完成）”，已算出的行保留 |
| CSV 导出 | 保存对话框；成功提示路径，失败提示原因 |
| 第二实例启动 | 已有窗口置前，新实例静默退出 |

所有用户可见文案为中文。

## 10 配置、路径与部署

### 10.1 运行期依赖的仓库相对路径

| 用途 | 相对路径 | 缺失行为 |
|---|---|---|
| 厂商 SDK | `references/YinXun_2/customer` | 状态栏报“未找到GM-IX SDK 目录”，拒绝采集 |
| 参考标定 | `products/gmix-lx/config/yinxun2_reference_calibration.json` | 状态栏报“未找到参考标定文件”，拒绝采集 |

以上两条是仓库相对路径。另有程序目录配置 `config.txt`（源文件 `products/gmix-lx/config/config.txt`，发布时复制到 exe 同目录；按 exe 启动目录读取，不向上查找仓库）。文件缺失或键非法时全部回落到内置缺省值，不阻塞启动。

`config.txt` 键（key = value，`#` 注释，启动时读取一次，改后需重启）：

| 键 | 单位/范围 | 缺省 | 用途 |
|---|---|---|---|
| `internal_reference_peak_m` | m，≥0 | 1.089573 | GM-IX内部参考段，曲线轴与峰表扣除 |
| `peak_threshold_db` | dB，−300~300 | −77.5 | 峰判定阈值（demo「RL门限」），曲线页与指标表共用 |
| `spatial_average_m` | 整数 1~20 | 1 | 空间平均 |
| `temporal_average_n` | 整数 1~100 | 4 | 采集系数（厂商 `temporal_average_n`） |
| `roi_start_m` / `roi_end_m` | m，起点<终点 | 3.80 / 11.30 | 曲线页 ROI 初值（DUT 坐标）；界面改「显示上限」会按 10%/90% 重算 ROI |
| `display_max_m` | m，>0 | 12.00 | 曲线显示上限 |

电平偏移**不在** `config.txt`：唯一来源是参考标定 JSON 的 `level_offset_db`，避免两个定义源。

### 10.2 发布（v0.9）

```powershell
cd products/gmix-lx
dotnet publish src/GmixLx.App.Wpf -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o releases/GM-IX-LX
```

- 部署目录保持与仓库相同的相对层级（exe 同级向上可找到 `references/YinXun_2/customer` 与 `products/gmix-lx/config/...`）。
- 配置发布规则（csproj 目标 `CopyPublishedConfig`，`AfterTargets="Publish"`）：`config.default.txt` 每次发布刷新（出厂默认值对照）；`config.txt` 只在目标目录**不存在**时生成，现场改过的值不会被发布覆盖。首次发布即可直接运行；开发/调试时 `config.txt` 仍随 `CopyToOutputDirectory` 进 bin 目录。
- [ADR-001 §5 第 11 条](ADR-001_WPF与NET10.md) 与 README §5 记录的实测为 409 个文件 / 140.1 MB（2026-11-23）：exe 可直接启动、单实例第二份退出码 0、图标可提取。
- `releases/` 被 `.gitignore` 忽略，不随仓库分发；本机按上面命令发布到 `releases/GM-IX-LX`（2026-11-25 已含 `config.txt` 与 `config.default.txt`）。

## 11 测试与验证

### 11.1 命令与判定（必须在 `products/gmix-lx` 下执行）

```powershell
dotnet build GmixLx.sln                  # 0 警告 0 错误
dotnet run --project src/GmixLx.Tests    # 末行 PASS gmix-lx vendor+orchestration，退出码 0
```

退出码：0 全过、1 有 FAIL、2 FATAL。成功时**没有用例计数**，只有逐条 `PASS/FAIL <名称>` 加末行。

### 11.2 测试入口

| 入口 | 参数（均有默认值） | 覆盖 |
|---|---|---|
| 无参数 | — | 见 §11.3 |
| `--live-yinxun2` | `[sdkDir] [m] [n] [roiStart] [roiEnd] [timeoutMs]` | GM-IX单路真机冒烟（ROI 默认 3.5~20.0） |
| `--live-yinxun2-table` | `[inFrom] [inTo] [outFrom] [outTo] [samples] [marginDb] [temporalN]` | 真机 64 路指标表；第 6 个参数名仍叫 `marginDb`，**实际含义是电平偏移**，默认 0（R-LX-09） |
| `--live-yinxun2-capture` | `[frames] [outDir]` | 全量原始帧抓取 |
| `--stability-yinxun2` | `[hours] [framesPerPath] [outDir] [com1x8] [com8x8] [m] [n] [roiStartM] [roiEndM] [maxRounds] [minFreeGb]` | 长时间稳定性 |
| `--compare-yinxun2-sessions` | `[dirA] [dirB] [framesPerPath]` | 两次会话对比（漂移） |
| `--compare-window` | `<csv> [thresholdDb] [markAM] [markDM] [calibrationPath]` | 用真机曲线 CSV 对比 demo 行数（50/250）与物理归一（10 mm/50 mm 换算到本文件步距）；走生产同管线，只换合并间距与半窗。CSV 支持单列电平或「距离(m),电平(dB)」两列。退出码 0 两套都判出 8 峰、1 至少一套判不出、2 读文件/标定失败 |

除 `--stability-yinxun2` 外，真机入口的串口写死 COM4（1×8）/ COM3（8×8）。

### 11.3 覆盖要点（按现有断言，不夸大）

无参数路径依次跑 `Program.cs` 内联的 10 组（`RunConstants`、`RunStateModel`、`RunParser`、`RunFixtureReplay`、`RunClients`、`RunErrorMapping`、`RunLocalRejection`、`RunCompleteFrame`、`RunSerialization`、`RunFrameLog`），再跑 6 个测试类。

| 面 | 已有断言 | 缺口 |
|---|---|---|
| OCS 协议 | `tests/fixtures/ocs/protocol_frames.txt` 回放（29 条有效记录，含 2 条 `missing_close`）；空命令本地拒绝且不发送；解析；状态模型 | — |
| 厂商 SDK | `FakeYinXun2Sdk` 假实现；`YinXun2ClientTests.RunAbi` 校验结构体尺寸/偏移；rc→错误类映射；完整帧；序列化；帧日志 | — |
| 指标口径 | `DemoParityTests`：默认值 −77.5/50/250（`RunDefaults`）、合成 8 峰（`RunEightPeaks`）、50 行合并/拆峰（`RunMergeGap`）、偏移只平移 RL-DUT、不改 IL（`RunOffsetInvariance`） | **没有**“阈值严格大于”的边界用例；RL 偏移不变性只断言了 RL-DUT |
| 行数参数对比 | `MetricWindowCompareTests`：同一合成曲线分别用 demo 行数（50/250）与按物理长度归一（23/117，对应 10 mm/50 mm @ 0.425836 mm 步距）计算并并排打印；断言宽谷下 IL/RL 完全一致、半窗触峰时 IL-DUT 差 >1 dB、30 行间隔在 50 行下合并为 8 峰而在 23 行下拆成 9 峰 | 夹具是合成曲线，只能说明参数敏感性；真机 50 行 = 21.3 mm、250 行 = ±106.5 mm 的实际影响仍需真机数据对比 |
| 编排（指标表） | `YinXun2TableTests`：内存 OCS 传输下 2 行子矩阵真跑链路（`RunTable`）、失败隔离（`RunFailureIsolation`） | **没有**：64 行全遍历、切路顺序的显式断言（仅靠内存传输“未预设即抛”间接约束）、取消、CSV 列序 |
| 编排（继承链路） | `OrchestrationTests`：`BatchRunner` 64 条全批（`RunFullBatch`）、中止与恢复（`RunAbortAndResume`） | 走的是 UI 未接入的旧链路 |
| 无覆盖 | — | `YinXun2SingleSession`、`YinXun2CurveSource`、`MetricTableCsv`、`DescribeFailures`；两个 App 工程整体（TBD-LX-10） |

夹具从 `AppContext.BaseDirectory` 逐级向上查找，找不到判 FAIL 而非 SKIP，无本机绝对路径。

### 11.4 真机准入顺序

固定顺序：mock/回放 → 契约测试 → 真机冒烟 → 64 路表。真机联调出现的新行为（时序、断连、粘包）必须回写到本文 §13 与相关风险登记，不能只留在个人笔记。

## 12 性能约束

| 项 | 指标 | 出处 |
|---|---|---|
| 单帧点数 | 160,000（距离 + 电平两个 `double` 数组，约 2.56 MB 托管内存） | §5.1 |
| 曲线首帧 | ≤ WinForms 基线 × 1.2（7.92 ms）；实测 8.32 ms，超阈值 4~6%，M-36 评审接受 | [ADR-001 §5 第 4 条](ADR-001_WPF与NET10.md) |
| 交互 | 渲染/缩放/平移 p95 ≤ WinForms 基线 × 1.2 **且** ≤ 33 ms；连续 10 帧无内存增长 | ADR-001 §5 第 5 条（原文不含“游标”） |
| 指标表 | 64 行逐行更新，不整表重建；单路 n=4 约 0.65~0.83 s | README |
| 切路开销 | 1×8 17~67 ms；8×8 整矩阵 ~148 ms；稳定等待 50 ms | README |
| 启动预热 | `Prewarm` 同步在 UI 线程，实测约 211~223 ms | 基线 |

## 13 待决项与已知风险

待决项编号沿用既有序列：TBD-LX-01~07 定义在 [ADR-001 §7](ADR-001_WPF与NET10.md)，TBD-LX-08~11 定义在 [SDD-LX-001-A](SDD_GM-IX-LX_UI_v0.1.md)，TBD-LX-12~14 为本文新增。

| 编号 | 内容 | 归属 / 影响 |
|---|---|---|
| TBD-LX-03 | WPF 版是否随首版一起发布，还是先内部并行（**开放**） | 产品；README 表述已于 2026-11-25 对齐，剩余为发布范围裁决（R-LX-07） |
| TBD-LX-05 | 关键界面截图基线与视觉验收人（**开放**） | 产品/测试 |
| TBD-LX-07 | GM-IX-LX 的 SRS/SDD 范围与责任人（部分关闭：SDD 已建立，**SRS 仍未建立**） | 产品 |
| TBD-LX-08 | 跨页设备互斥：会话协调器或入口禁用 | UI/编排；当前可同时操作设备 |
| TBD-LX-09 | 是否把 `BatchRunner` / `GroupPipeline` / `detection.json` 接入 UI | 产品；接入前不假定批次记录存在 |
| TBD-LX-10 | UI 层自动化测试范围（当前两个 App 工程零测试） | 测试 |
| TBD-LX-11 | 是否保持纯中文界面（当前是） | 产品 |
| **TBD-LX-12** | 软件版本号落位：`GmixLx.App.Wpf.csproj` 没有 `Version`，exe FileVersion 为 1.0.0.0，界面无“关于”，发布目录名不带版本——**软件内没有任何 v0.9 的痕迹** | 产品/发布 |
| **TBD-LX-13** | CSV 可复现性：组别列写入的是 IN 端口值；未输出本次 `LevelOffsetDb` / 阈值 / 合并行数 / 半窗 | 数据/追溯；与规则“结果记录本次偏移”冲突 |
| **TBD-LX-14** | 测试缺口（§11.3）：阈值严格大于边界、指标表 64 行遍历、切路顺序、取消、CSV 列序、Session/Source/Csv 无单测 | 测试 |
| R-LX-01 | 8 峰口径改为绝对 −77.5 dB + 50/250 行后，历史 64 路基线不再可比 | 真机需重采基线 |
| R-LX-02 | 开路/弱反射场景下绝对阈值会产生大量伪峰 | 靠界面偏移调平；验收时记录偏移值 |
| R-LX-03 | RL 列头为 dBm 但绝对参考面未闭合（契约 T-06 / TBD-Y17） | 结果只保证相对可比；契约闭合前不得对外称“绝对回损” |
| R-LX-04 | **两套坐标并存**：曲线页起点/终点是原生轴米，指标表 A/D 是参考系米（`d_yx = 0.9645·d + 1.0896`）；操作员在两页输入同一个数字会得到不同位置 | UI；建议在曲线页标注坐标或在两页统一 |
| R-LX-05 | **`NaN` 校验靠后**：非法电平点在找峰时被当作过阈点，可能以“峰数 ≠ 8”返回而不是抛异常；若恰好凑成 8 峰，质心为 `NaN` 可越过越界检查后才抛 | Core；建议把非法值校验移到 `Compute` 开头 |
| R-LX-06 | `OcsResponseParser.cs` 两处硬编码 `"SW"` 前缀，违反“协议字面量只进常量文件” | Vendor |
| R-LX-07 | **发布形态（文档侧已对齐）**：`products/gmix-lx/README.md` §3 已于 2026-11-25 改为「WPF 目标发布、WinForms 回退基线」；仍开放的是 TBD-LX-03 的发布范围裁决、迁移清单「草案（待复审）」与 M-46 未完成 | 产品 |
| R-LX-08 | **偏移默认值不统一（文档已标注现状）**：WPF 两页与两个真机入口默认 **0**；WinForms 曲线页固定取标定 `LevelOffsetDb`（−90，无输入框）；WinForms 指标表默认 0。默认 0 意味着按原始电平做 −77.5 判定，与 [8 峰对齐文档](../detection/8峰判定对齐Demo与电平偏移参数_v0.1.md) 的“按设备取默认”不一致，该文档已加实现现状行 | 口径；需裁决统一默认值 |
| R-LX-09 | **陈旧注释与命名**（行为已改）：`YinXun2SingleFrame.ThresholdDb` 注释“曲线中位 + 余量”；`MetricTableRow.PeakThresholdDb` 注释“绝对值模式或相对模式”；`YinXun2ReferenceCalibration.DbAlpha` 注释“阈值余量折算”；`--live-yinxun2-table` 参数名 `marginDb` 与 `Program.cs:56` 的参数注释；WinForms `_margin` 字段名；标定默认值三处重复 | 代码卫生；随下次改动清理 |
| R-LX-10 | 参考 DLL 句柄锁为实例级，两个台架/会话对象可并发进入同一设备 | 与 TBD-LX-08 同源 |

## 14 追溯

| 项 | 内容 |
|---|---|
| 需求/范围 | [products/gmix-lx/README.md](../../products/gmix-lx/README.md)（注意 R-LX-07） |
| UI 设计 | [SDD-LX-001-A](SDD_GM-IX-LX_UI_v0.1.md) |
| 技术选型 | [ADR-001 WPF 与 .NET 10](ADR-001_WPF与NET10.md) |
| 迁移与任务 | [迁移清单 WPF/.NET 10](迁移清单_WPF_NET10.md)（M-0x~M-5x；M-46“只含一套 App”未完成） |
| 视觉基线 | [UI 基线 2026-11-23](基线_UI_2026-11-23.md)：§15 起为 WPF 截图，最新改版见 §17~§33 |
| 口径变更 | [8 峰判定对齐 Demo v0.1](../detection/8峰判定对齐Demo与电平偏移参数_v0.1.md)（注意 R-LX-08） |
| 契约 | [统一数据契约 v0.7](../contracts/统一数据契约_v0.7.md)、[GM-IX 数据与处理规范 v1.0](../contracts/GM-IX_数据与处理规范_v1.0.md) |
| 设备证据 | [GM-IX 硬件与 SDK 接入核查](../detection/GM-IX_硬件与SDK接入核查_2026-11-16.md)、[GM-IX 测试报告](../detection/GM-IX_测试报告_2026-11-16.md) |
| 规则 | `.trae/rules/00-scope.md`、`10-architecture.md`、`20-change-workflow.md`、`30-fpga-adapter.md` |
