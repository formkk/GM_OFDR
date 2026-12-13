# ADR-002：GM-IX-LX 与 GM-IX-OCS 合并到检测平台

| 项 | 内容 |
|---|---|
| 文档编号 | ADR-DET-002 |
| 日期 | 2026-12-07 |
| 状态 | 已接受 |
| 关联 | [SRS 检测平台 v0.5](SRS_检测平台_v0.5.md)、[SDD 检测平台 v0.2](SDD_检测平台_v0.2.md)、`products/detection`、`products/gmix-lx` |

## 背景

GM-IX-OCS 原先位于 `products/gmix-lx/src/GmixLx.App.Ocs`，与基座 `GmixLx.Core/Vendor/Orchestration` 共享代码；治理规则又把 `products/detection` 定为产品主线。两套后端同名、内容高度重合（多数文件仅差命名空间），已经出现文档互斥与副本漂移风险。

用户裁定：`products/detection` 为唯一产品主线，gmix-lx 的 GM-IX 能力全量合并进 detection；UI 新增 WPF 变体 `Detection.App.Ocs`，保留现有 WinForms `Detection.App`；文档采用“产品线基线 + OCS 变体增量”。

## 决策

1. **代码主线**：`products/detection` 承载全部产品能力（LGA50-D、GM-IX、OCS 1×8/8×8、批次、指标表、PUF）。
2. **命名**：保留 detection 既有 `Lga50Metrics/Lga50MetricsConfig/Lga50Peak/Lga50CurveMapping` 与 `ILga50CurveSource`。`Lga50*` 表示算法与默认值来源（demo 行为基线），不表示设备绑定；避免为改名而大范围改测试与 UI。
3. **目标框架**：detection 全部工程升级到 `net10.0` / `net10.0-windows`，与根 `global.json`（SDK 10.0.100，rollForward）一致；唯一 NuGet 依赖仍为 `System.IO.Ports` 8.0.0。
4. **PUF 位置**：PUF 代码暂居 `Detection.Core/Puf`，标注“实验性”；Gate 3 通过前不新建 `Detection.Puf` 工程。
5. **UI 形态**：新增 `Detection.App.Ocs`（WPF，通用曲线 + OCS 指标表 + PUF 状态），与 `Detection.App`（WinForms，兼容 LGA50/跳线维护）并存，二者只引用 `Detection.Core + Detection.Orchestration`。
6. **gmix-lx 处置**：保留源码作为归档，移出 CI，README 标注只读；`GmixCk.App` 不随迁。
7. **文档**：`docs/detection/` 下建立产品线基线 SRS/SDD 与 OCS 变体增量 SRS/SDD；`docs/gmix-lx/*` 降为历史参考。

## 后果

- 单主线后，设备接入、指标口径、批次与发布只维护一份；LGA50 与 GM-IX 通过曲线源实现同一条 `ILga50CurveSource` 管线。
- 升级 net10 需要一次性处理 WinForms 分析器告警（`WFO1000`）；本 ADR 落地时已用 `DesignerSerializationVisibility.Hidden` 显式标注运行时属性。
- PUF 暂居 Core 属于阶段性例外，Gate 3 后必须迁出。
- gmix-lx 归档期间不得再作为需求或设计正本引用。

## 验证

```powershell
dotnet build products/detection/Detection.sln -c Release
dotnet run --project products/detection/src/Detection.Tests -c Release --no-build
powershell -File devices/lga50/tools/check_contract.ps1
```

判据：构建 0 警告 0 错误；测试 `PASS detection vendor+orchestration`；契约检查 `PASS 7，FAIL 0`。
