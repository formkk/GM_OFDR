# 8 峰判定对齐 Demo + 电平偏移参数

| 项 | 内容 |
|---|---|
| 文档编号 | DET-ALG-002 |
| 版本 | v0.1 |
| 日期 | 2026-11-25 |
| 状态 | 已实施（代码已按本口径修改，待真机重采基线与文档回填） |
| 范围 | GM-IX-LX（`products/gmix-lx`）与检测平台（`products/detection`）的 8 峰判定、指标几何参数与电平偏移参数 |
| 对照对象 A | `research/demo-lga50/DataReceiver.cs`（昊衡参考软件 DEMO，只读行为基线） |
| 对照对象 B | `GmixLx.Core/CurveMetrics.cs`、`Detection.Core/Lga50Metrics.cs` |
| 关联 | [SDD GM-IX-LX v0.9](../gmix-lx/SDD_GM-IX-LX_v0.9.md)、[RL/IL 算法对比 DEMO 与平台 v0.1](RL_IL算法对比_DEMO与平台_v0.1.md)、[SDD 检测平台 v0.1](SDD_检测平台_v0.1.md)、[SRS 检测平台 v0.4](SRS_检测平台_v0.4.md) |

## Context

当前两套上位机（GM-IX-LX WPF、检测平台 WinForms）的 8 峰判定与参考软件 `research/demo-lga50/DataReceiver.cs` 存在口径差异：

- 阈值：我们用“曲线中位 + 余量”（30 dB / GM-IX 22 dB），Demo 用**绝对阈值 −77.5 dB**。
- 合并间隔：我们用米（9.25 mm），Demo 用**固定 50 行**。
- 局部平均半窗：我们用米（46.25 mm），Demo 用**固定 250 行**。
- 单位：Demo 曲线按 dBm 处理，我们的曲线是 dB_rel。

用户要求：8 峰判定与 Demo 完全一致，并把“绝对功率参考”做成界面参数“电平偏移(dB)”，曲线电平整体加该偏移后再显示、判定、计算（dB_rel → dBm）。

Demo 为只读证据，不修改。

## 目标口径（唯一标准）

| 项 | 取值 |
|---|---|
| 阈值 | 绝对 `PeakThresholdDb = -77.5`，作用在“已加偏移”的电平上 |
| 过阈判定 | 严格 `>` 阈值 |
| 合并间隔 | 固定 **50 行**（`gap <= 50` 合并） |
| 局部平均半窗 | 固定 **250 行**（IL 的 L(A)/L(D)/L(BB)/L(CC)） |
| 峰数 | 必须恰好 8 个，否则判不可计算 |
| 标记点 | `peaks[3..7]` 质心四舍五入；A/D 仍为界面输入的米值（换算为行） |
| 电平偏移 | 界面参数，默认按设备取：LGA50 = 0，GM-IX = 标定 `LevelOffsetDb`（约 −90）；偏移后的电平刻度称**名义 dBm**（契约 §1.2） |
| 实现现状（2026-11-25） | 默认值尚未统一：WPF 两页与两个真机入口为 0，WinForms 曲线页固定取标定值（约 −90，无输入框）；见 [SDD GM-IX-LX v0.9](../gmix-lx/SDD_GM-IX-LX_v0.9.md) R-LX-08 |

## 设计决策

1. **偏移只注入一次**：放在指标表 Runner 取到曲线之后、写 `LevelsDb` 之前；设备页放在会话/取帧处。
2. **Core 不负责加偏移**：配置只携带偏移值用于记录与复现；`Compute` 只消费已偏移的电平，避免曲线显示与指标不一致。
3. **几何参数改为行**：删除 `PeakMergeGapM` / `AvgHalfWindowM`，改为 `PeakMergeGapRows=50` / `AvgHalfWindowRows=250`。
4. **删除相对阈值机制**：删除 `PeakThresholdMode` / `NoiseFloorMarginDb` / `ResolveThreshold` 的相对分支；`NoiseFloorMedian` 仅保留给诊断工具。
5. **RL 列头改名义 dBm**：偏移参数提供的是显示刻度，不是绝对功率参考（定义见契约 §1.2）；结果中记录本次偏移，保证可复现。

## 实施步骤

### 1. Core（两工程）

- `products/gmix-lx/src/GmixLx.Core/CurveMetrics.cs`
- `products/detection/src/Detection.Core/Lga50Metrics.cs`

改动：
- 删除 `PeakThresholdMode` 枚举、`NoiseFloorMarginDb`、`PeakMergeGapM`、`AvgHalfWindowM`。
- 新增 `public int PeakMergeGapRows = 50;`、`public int AvgHalfWindowRows = 250;`、`public double LevelOffsetDb = 0.0;`。
- `Compute`：`mergeGap = config.PeakMergeGapRows`、`halfWindow = config.AvgHalfWindowRows`；阈值直接用 `config.PeakThresholdDb`。
- 删除 `ResolveThreshold`；保留 `NoiseFloorMedian` 供诊断。

### 2. Orchestration（偏移唯一入口）

gmix-lx：
- `MetricTableRunner.Accumulate`：取到 `levels` 后复制并加 `_metricsConfig.LevelOffsetDb`，再写 `row.LevelsDb`、找峰、`Compute`。
- `YinXun2CurveSource.TryNextCurve`：删除 `ApplyLevelOffset`，只保留内部段屏蔽。
- `YinXun2PathMeasurer.Measure`：使用配置偏移加一次。
- `YinXun2SingleSession.Open/Acquire`：`levelOffsetDb` 由界面传入；阈值参数改为绝对 `thresholdDb`，删除中位+余量。

detection：
- `MetricTableRunner.Accumulate`：同上（LGA50 与GM-IX共用）。
- `YinXun2CurveSource.TryNextCurve`：删除 `ApplyLevelOffset`。
- `Lga50Station.DefaultMetrics` / `YinXun2PathMeasurer`：删除余量赋值与 `× DbAlpha` 折算。
- `YinXun2SingleSession.Acquire`：同 gmix-lx。

### 3. 设备页 / 曲线页

gmix-lx：
- `DeviceDebugViewModel`：删除硬编码 30 dB / 22 行，阈值 −77.5、合并 50 行；打开会话时传入界面偏移。
- `DeviceDebugView` 由 `MainViewModel` 统一持有，避免两个参数源；`MainViewModel` 新增共享设置（偏移文本 + 数值），`MainWindow.xaml` 给 `DeviceDebugView` 绑定 `DeviceDebug`。
- 兼容旧 WinForms `GmixLx.App`（仍在 `GmixLx.sln`）：`MainForm.cs`、`DeviceDebugPanel.cs` 同步改阈值/行数/偏移。

detection：
- `DeviceDebugPanel`：GM-IX分支用会话偏移；LGA50 分支在功率转 dB 后加偏移，ROI RL 不再二次加；阈值 −77.5、合并 50 行。
- `MainForm`：`_margin` 换成 `_levelOffset`，校验范围放宽（如 −200~200），设备切换时按设备写默认值。

### 4. UI 与结果记录

- gmix-lx `MetricTableView.xaml`：`阈值余量(dB)` → `电平偏移(dB)`，绑定共享设置。
- detection `MainForm.BuildCriteriaCard`：`阈值余量(dB)` → `电平偏移(dB)`。
- `MetricTableRow` 增加 `LevelOffsetDb`、`AvgHalfWindowRows` 字段，随 CSV 落盘。
- RL 列头与 CSV 由 `dB_rel` 改为 `dBm`（两工程）。

> 实施状态（2026-11-25）：`MetricTableRow` 已带 `LevelOffsetDb` / `AvgHalfWindowRows` / `PeakThresholdDb` / `PeakMergeGapRows` 快照，但 `MetricTableCsv` 目前未输出这些字段；见 [SDD GM-IX-LX v0.9](../gmix-lx/SDD_GM-IX-LX_v0.9.md) TBD-LX-13。

### 5. 测试

先改夹具到“偏移后显示刻度”，再修字段编译错误，最后补断言：

- gmix-lx：`YinXun2CalibrationTests`、`YinXun2TableTests`、`YinXun2LiveSmoke`、`YinXun2SessionCompare`、`YinXun2Stability`、`YinXun2LiveTable`、`Program.cs`。
- detection：`CurveMappingTests`（米制几何断言 → 直接断言 50/250 行；阈值模式测试改为绝对阈值）、`YinXun2TableTests`、`YinXun2CalibrationTests`、`OfdrDriftCompare`、`OfdrLiveSmoke`、`Program.cs`。
- 新增断言：
  - 8 峰合成曲线仍计算成功；
  - 电平整体平移后 IL 三项不变（差值与偏移无关）；
  - RL 恰好平移一次；
  - 峰合并间隔按 50 行生效（构造 51 行间隔的两段验证拆峰）。

### 6. 文档同步

- `docs/gmix-lx/SDD_GM-IX-LX_UI_v0.1.md`：判据卡参数、偏移注入点、阈值/行数。
- `docs/gmix-lx/SDD_GM-IX-LX_v0.9.md`（v0.9 总册）：判据参数、偏移唯一注入点、TBD-LX-13（CSV 复现字段）。
- `docs/gmix-lx/基线_UI_2026-11-23.md`：新增章节记录本次改动与截图。
- `docs/detection/SDD_检测平台_v0.1.md` §8.5：阈值、50/250 行、偏移、RL 单位。
- `docs/detection/SRS_检测平台_v0.4.md`：单位与判据口径。
- `docs/contracts/统一数据契约_v*.md`：T-06 裁定“绝对电平 dBm / 相对量 dB”。
- `docs/detection/LGA50_采集实测_D10.md` §9.6：绝对阈值 + 偏移的新结论，替换“相对阈值”结论。
- `docs/detection/RL_IL算法对比_DEMO与平台_v0.1.md`：阈值/合并间距/单位对比同步。

## 验证

按顺序执行并粘贴原始结果：

```
dotnet build products/gmix-lx/GmixLx.sln
dotnet run --project products/gmix-lx/src/GmixLx.Tests
dotnet build products/detection/Detection.sln
dotnet run --project products/detection/src/Detection.Tests
```

通过标准：两个 build 均 0 警告 0 错误；两个 Tests 均 PASS、退出码 0。

若 gmix-lx 需要出包，再执行既有的 publish 命令到 `releases/GM-IX-LX`。

## 风险与处置

| 风险 | 说明 | 处置 |
|---|---|---|
| GM-IX几何口径变化 | 50 行 / 250 行在 425.8 µm 下对应 21.3 mm / 106.5 mm，不同于现行 9.25 / 46.25 mm | 按用户决定执行；提交说明标为口径变更，真机需重新记录 64 路基线 |
| 绝对阈值在开路端产生伪峰 | 文档实测 −77.5 会产出 170~290 伪峰 | 由界面偏移调平；文档记录该限制 |
| RL 标名义 dBm | 需要绝对参考才能称 dBm；契约 T-06 未闭合 | 本轮按用户决定改列头并统一称「名义 dBm」（契约 §1.2），结果中记录偏移；同步契约与 SRS |
| 偏移重复叠加 | 现有 5 处以上注入点 | 只保留 Runner / 会话 / Measure 三处，各加测试 |
| 旧 WinForms App | 仍在解决方案中，删字段会构建失败 | 同步修改 `GmixLx.App`，或单独确认是否退出构建 |
