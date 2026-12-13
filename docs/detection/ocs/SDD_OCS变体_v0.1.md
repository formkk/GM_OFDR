# GM-IX-OCS 变体设计说明（增量）v0.1

| 项 | 内容 |
|---|---|
| 文档编号 | SDD-DET-002 |
| 版本 | v0.1 |
| 日期 | 2026-12-07 |
| 状态 | 现行：OCS 变体增量设计 |
| 继承基线 | [SDD_检测平台_v0.2.md](../SDD_检测平台_v0.2.md)（SDD-DET-001） |
| 对应需求 | [SRS_OCS变体_v0.1.md](SRS_OCS变体_v0.1.md)（SRS-DET-002） |
| 关联 | [ADR-DET-002](../ADR-002_合并GM-IX-LX与OCS变体.md) |

> 本文件只定义 `Detection.App.Ocs` 的装配与实现差异；分层、线程、错误模型、批次状态机等未提及项继承 SDD-DET-001。

## 1. 装配与依赖

```text
Detection.App.Ocs (WPF, net10.0-windows)
        │ 只引用 Core + Orchestration
        ▼
Detection.Orchestration
   YinXun2Station / YinXun2SingleSession
   MetricTableRunner / YinXun2MetricsMapper
        │
        ▼
Detection.Core
   Lga50Metrics / OcsSegmentMetrics / RoiMetrics / DeviceConfig / Puf
```

- 不引用 `Detection.Vendor`，厂商类型只经 Orchestration 暴露。
- 单实例 Mutex、窗口关闭释放会话与取消后台任务。
- `AppPaths` 从 exe 目录向上查找：`references/YinXun_2/customer`、`products/detection/config/yinxun2_reference_calibration.json`、`products/detection/config/puf_apc_v1.json`。

## 2. UI 结构

| 层 | 文件 | 职责 |
|---|---|---|
| 窗口 | `MainWindow.xaml` | 两页签、状态栏、版本号、SDK 就绪提示 |
| 页一 | `Views/CurveView.xaml` | 通用曲线：采集、ROI、A/B 游标、峰标注 |
| 页二 | `Views/MetricTableView.xaml` | OCS 指标表：64 行、运行状态、PUF 状态列 |
| 弹窗 | `Views/CurveWindow.xaml` | 双击行查看该路曲线 |
| 调试 | `Views/DeviceDebugView.xaml` | 原始曲线、ROI、采集参数 |
| 绘图 | `Visualization/CurvePlotControl.cs` | MinMax 金字塔 + 曲线渲染，不参与指标计算 |
| 视图模型 | `ViewModels/*` | 参数、采集任务、行状态、PUF 状态；UI 只做格式化 |

## 3. 数据流

```text
采集（YinXun2SingleSession / MetricTableRunner）
  → 电平叠加 level_offset_db（唯一注入点）
  → MaskInternalSection / MaskNearEnd
  → FindPeaks（−77.5 dB / 50 行）
  → IL：OcsSegmentMetrics（段差法，k 点，DUT /2）
  → RL / 光程 / 链路：Lga50Metrics（区间线性功率积分）
  → 参考系换算（YinXun2MetricsMapper）
  → UI / CSV
```

- 曲线页的 ROI 重算使用缓存帧：`LastFrame.LevelsDb` + `PowerPrefix`，不访问设备。
- PUF 只消费原生电平与轴参数，不修改上述指标。
- 电平偏移只允许在 Orchestration 注入一次；UI 与 CSV 不得再次加减。

## 4. 线程与取消

| 线程 | 职责 | 纪律 |
|---|---|---|
| UI 线程 | 绑定、绘图、用户交互 | 不做采集、不做长计算 |
| 采集任务 | 单路/64 路采集与指标计算 | 经 `CancellationTokenSource` 取消；进度回主线程 |
| PUF 任务 | 窗口提取、嵌入、三态判定 | 与采集解耦；失败只影响 PUF 列 |

会话释放与任务取消必须幂等；窗口关闭后再次采集需重新 `Open`。

## 5. 配置与发布

| 项 | 设计 |
|---|---|
| `config.txt` | 开发时复制到 bin；发布时生成 `config.default.txt`，现场 `config.txt` 不被覆盖 |
| 参考标定 | `products/detection/config/yinxun2_reference_calibration.json` |
| PUF 模型 | `products/detection/config/puf_apc_v1.json`（实验性，带版本） |
| 发布 | `dotnet publish src/Detection.App.Ocs -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false` |

## 6. 错误

| 类别 | 处理 |
|---|---|
| SDK/标定/模型缺失 | 启动即提示并禁用开批，不静默兜底 |
| 曲线为空、峰数 ≠ 8 | 该行显示 `--` 与原因，不中止整批 |
| 设备/传输/协议错误 | 上抛 Orchestration，按基线错误模型中止整批 |
| PUF 不可判定 | 只写 PUF 列原因，不影响指标 |

## 7. 跳线 PUF

- 位置：`Detection.Core/Puf`；纯 C# 推理，无 Python/Torch/ONNX 依赖。
- 输入：原生电平、轴起点、点距；按 P8/P7 锚点切 4×2048 窗。
- 聚合：单路由 4 窗余弦中位数；同一 OUT ≥4 条有效 IN 路由，再逐身份中位数。
- 输出：三态 + 身份/分数/阈值详情；不改写测量值、不生成放行结论。
- 版本：模型、原型、阈值、锚点随文件版本；Gate 3 通过前不新建 `Detection.Puf`。

## 8. 验证

```powershell
dotnet build products/detection/Detection.sln -c Release
dotnet run --project products/detection/src/Detection.Tests -c Release --no-build
```

- 构建 0 警告 0 错误；测试 `PASS detection vendor+orchestration`。
- 启动 `Detection.App.Ocs.exe`，确认 SDK/标定/PUF 就绪状态与两页签可用。
- 回归重点：ROI 段差法（k=100、k=0 回退）、RL 积分、电平偏移只加一次、64 行指标表列序、PUF 三态。

## 9. 追溯

| 需求 | 落点 |
|---|---|
| OCS-FR-001~003 | `MainWindow`、`CurveViewModel`、`AppSettings` |
| OCS-FR-004~007 | `RoiMetrics`、`YinXun2SingleSession`、`YinXun2CurvePreparation` |
| OCS-FR-008~011 | `MetricTableRunner`、`OcsSegmentMetrics`、`MetricTableViewModel` |
| OCS-FR-012~015 | `Puf/*`、`MetricTableRowViewModel` |
