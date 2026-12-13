# 分层与依赖不变量

## 检测平台 `products/detection`（唯一主线，2026-12-07）

- 依赖方向不可逆：`Detection.Core` 只依赖 BCL；`Detection.Vendor` 依赖 Core；`Detection.Orchestration` 依赖 Core + Vendor + `Gmix.Core`；`Detection.App` 与 `Detection.App.Ocs` 只依赖 Core + Orchestration，**不得引用 `Detection.Vendor` 或 `Gmix.Vendor`**。
- 厂商类型、`DllImport`、原生句柄、协议字节结构只允许出现在 `Detection.Vendor/`；其它工程出现即视为违规。
- 设备差异由曲线源（`ILga50CurveSource` / `YinXun2CurveSource`）吸收；`MetricTableRunner` 不按设备分支改写。指标口径、11 列、8 峰判据在两设备间保持一致。
- 电平偏移只在 Orchestration 注入一次；UI 与 CSV 只格式化，不得再次加减。
- 两个 UI 变体共享 Core/Orchestration，不各自 fork 域逻辑；只有一个变体使用的 UI 代码留在对应 App 工程。
- PUF 原型暂居 `Detection.Core/Puf`（显式例外），只服务 `Detection.App.Ocs` 的实验性状态列；Gate 3 后迁出为 `Detection.Puf`。

## 历史设备线 GM-IX G1（`products/gmix/src`，已退役）

> **状态：历史设备线，已冻结（2026-11-17）。** 本节依赖不变量仍然强制，但只接受缺陷修复与文档同步；`Gmix.Core`、`Gmix.Import` 因被检测平台引用而继续维护。型号名 GM-IX 专指现行设备，本节一律写 GM-IX G1。

- 依赖方向不可逆：`Gmix.Core` 只依赖 BCL；`Gmix.Vendor` 可依赖 Core；`Gmix.Acquirer` 依赖 Vendor + Core；`Gmix.Commit` 依赖 Core；`Gmix.Import` 依赖 Core；`Gmix.App` 依赖 Core + WinForms，**不得引用 `Gmix.Vendor`**。
- **厂商类型、`DllImport`、原生句柄、协议字节结构只允许出现在 `Gmix.Vendor/`**（`NativeApi`、`QtAcquisition`、`OfdrProcessor`、`Detector`）。`Gmix.App` / `Gmix.Core` 中出现即视为违规。
- 采集进程与编排进程通过文件边界交互（`_staging` + `.ready`）；内存对象不过进程边界。
- 单位换算只发生一次：int16→物理量在采集转换处；线性→dB 在检测出口；`rlOffsetK` 只在 UI 呈现层加一次。UI 与持久化只格式化，不换算。
- 配置是不可变快照，运行中禁止热改；新增参数必须进入配置快照并纳入 `configHash`，随结果落盘。
- 指标计算保持纯函数：`MetricsAggregator` 不读文件、不碰 UI、不做 IO，输出只依赖输入数据、配置快照与基准值。
- 不改变既有口径：ICD Part A 字段语义、`group.json` / `scan.json` 结构、CSV 列序、RL 符号与显示口径。确需变更时必须同步 ICD、SRS、SDD、夹具与验证用例。

## 第二设备线 LGA50

- L1 契约只定义帧（`CurveScan`）：轴 + dB 数组 + 元数据；组、参数、标定、平均归存储层。
- 适配器只构造有效帧；下游不得重算轴、不得插值、不得就地修改帧。
- `SourceType` 只允许 `Lianxun | HengLga50`；`Replay` 不进帧。
- 契约实现归口 `Gmix.Import` / `Gmix.Acquirer`，不落成跨进程共享类型。

## 预研平台 `ofdr_platform`（冻结）

- 保持 `OFDR.Contracts` / `Metrics` / `Engine` / `Infrastructure` / `App` 既有依赖方向；厂商类型只允许出现在 `OFDR.Infrastructure/`。
- 只接受缺陷修复与文档同步，不扩功能；其 `StandardScan` 字段不得回流产品线。
- 既有口径（8 峰判定、`MeasurementResult` 字段语义、结果 CSV 前 18 列）保持不变。

## GM-IX-GE 口径（2026-11-28 用户裁定）

- **ROI IL 默认采用段差法**：`IL = 段首 k 点均值 − 段尾 k 点均值`，k 由界面「取样点数」给出（默认 100，限 0~100 整数；ROI 过短时窗口取区间一半），由 `GmixGe.Core.RoiMetrics` 基于当前帧数据计算。**取样点数 = 0 时改用厂商 `OcsResultV4.InsertionLossDb` 汇总值**（2026-12-01 用户裁定）；该值仅对本次采集的 ROI 有效，采集后拖动 ROI 不得沿用。厂商 `ReturnLossDb` 仍禁止读取，只作 ABI 保留。
- **ROI RL 采用段内线性功率积分**：`10·lg(Σ10^(L_i/10))`，不加距离权重；同样只来自当前帧数据。
- 二者基于已叠加显示偏移的曲线电平计算，**不得再叠加一次 `level_offset_db`**。
- A/B 拖动、ROI 起终点输入（失焦生效）只允许用缓存帧重算并重绘，**禁止触发采集**；只有点击单次/连续采集按钮才允许访问设备。

## GM-IX-CK（内部测试，v0.9）

- `GmixCk.App` 只引用 `GmixLx.Core + GmixLx.Orchestration`，**不得引用 `GmixLx.Vendor`**；厂商类型与 `DllImport` 只允许出现在 `GmixLx.Vendor`。
- 单页距离域曲线，不提供 64 行指标表、批次、PUF 或 LGA50 接入；只服务内部测试，不进入 detection 主线。
- 与 GM-IX-OCS 的边界：GM-IX-OCS 是 detection 产品主线变体；GM-IX-CK 是 gmix-lx 归档目录内的内部测试工具，不得复制产品变体的治理结构或抢占发布目录。
- 改动范围仅限 `GmixCk.App` 及其直接依赖的 Orchestration 支撑；不得借此恢复 GM-IX-LX 产品功能。

## 跳线 PUF（产品化后）

- `Detection.Puf` 只依赖 BCL 与 `Detection.Core`；禁止依赖 `Detection.Vendor`、UI 与文件 IO。Gate 3 前其原型位于 `Detection.Core/Puf`，只服务 `Detection.App.Ocs` 的实验性状态列，不得参与放行结论。
- 输入为已归一化的 2048 点窗口块，输出身份、相似度分数与是否拒识；采集、锚点定位与切窗归编排层。
- 模型、模板与阈值带版本号并纳入配置快照；版本变更必须重新注册模板。
- 产品内推理不得引入第三方依赖；确需引入先立 ADR（TBD-PUF-06）。
- 产品化落地形态采用 **C#**：推理在 C# 内实现，不得依赖 Python/Torch；模型权重用自有格式并带版本；引入 ONNX Runtime 等第三方运行时仍需 ADR（默认不用）。

