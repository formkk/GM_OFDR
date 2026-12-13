# GM-IX-OCS 合并至检测平台（唯一主线）实施计划

## Context

GM-IX-OCS 是 OFDR 上位机的一个分枝：既做通用器件检测，又针对 8×8 OCS DUT 提供专用指标表页签。当前它位于 `products/gmix-lx/src/GmixLx.App.Ocs`，与基座 `products/gmix-lx` 共享 `Core/Vendor/Orchestration`；而治理规则又把 `products/detection` 定为产品主线。两条设备线、两套同名后端并存，已出现文档互斥（检测平台 SRS 明确“不接入 GM-IX 整机”）与代码副本漂移风险。

用户已裁定：

1. `products/detection` 为**唯一产品主线**；
2. 把 gmix-lx 的 GM-IX 能力**全量合并**进 detection；
3. UI 采用**新增 WPF 变体 `Detection.App.Ocs`**（通用曲线 + OCS 指标表 + PUF），保留现有 `Detection.App`（WinForms，兼容 LGA50/跳线维护）；
4. 文档采用**产品线基线 + OCS 变体增量**两层结构；`products/gmix-lx` 降为归档。

调研已确认：两套后端绝大多数文件只差命名空间，真正的差异集中在 PUF/ROI/OCS 段差法与少数编排文件，因此按差异迁移，不重写。

## 目标结构

```text
products/detection/
├─ Detection.sln                      # 唯一产品解决方案
├─ config/
│  ├─ yinxun2_reference_calibration.json   # 已有
│  ├─ config.txt                            # 新增（设备全局默认参数）
│  └─ puf_apc_v1.json                       # 新增（PUF 模型，实验性）
└─ src/
   ├─ Detection.Core          # 含 Puf/、OcsSegmentMetrics、RoiMetrics、DeviceConfig
   ├─ Detection.Vendor        # 厂商归口（已有 YinXun2 + OCS）
   ├─ Detection.Orchestration # 已有 YinXun2 + OCS + 批次/指标表，补齐 ROI/PUF 相关
   ├─ Detection.App           # WinForms 主线应用（保留）
   ├─ Detection.App.Ocs       # 新增 WPF 变体
   └─ Detection.Tests
products/gmix-lx/              # 归档只读：移出 CI，README 标注，不再作为正本
```

## 分阶段步骤

### 阶段 0：基线与决策记录

1. 记录 `products/detection` 与 `products/gmix-lx` 当前提交 SHA；记录工作区已有未提交改动（2026-12-06 文档改名），本任务不混入、不代为提交。
2. 执行基线验证：`dotnet build products/detection/Detection.sln` 与 `dotnet run --project products/detection/src/Detection.Tests --no-build`，确认当前是否因 `net8.0` 已 EOL 产生 `NETSDK1138`（与 0 警告门槛冲突）。
3. 新增 `docs/detection/ADR-002_合并GM-IX-LX与OCS变体.md`，固定：命名策略、目标框架、PUF 暂居 `Detection.Core`、gmix-lx 归档方式、GmixCk.App 不随迁。
4. 判据：ADR 落盘；基线构建/测试结果有原文记录。

### 阶段 1：后端合并

从 gmix-lx 迁入以下文件，命名空间改为 `Detection.Core` / `Detection.Core.Puf`：

| 来源 | 目标 |
|---|---|
| `GmixLx.Core/DeviceConfig.cs` | `Detection.Core/DeviceConfig.cs` |
| `GmixLx.Core/OcsSegmentMetrics.cs` | `Detection.Core/OcsSegmentMetrics.cs` |
| `GmixLx.Core/RoiMetrics.cs` | `Detection.Core/RoiMetrics.cs` |
| `GmixLx.Core/Puf/*.cs` | `Detection.Core/Puf/*.cs` |

同步共享文件的差异（保留 detection 命名空间与 `Lga50*` 命名）：

- `Detection.Core/PeakEventFilter.cs`：吸收 gmix-lx 的 +9/−9 差异。
- `Detection.Orchestration/MetricTableRunner.cs`：补 `OcsSegmentMetrics.TryComputeIl` 三段 IL。
- `Detection.Orchestration/YinXun2CurvePreparation.cs`：补 `MaskNearEnd`。
- `Detection.Orchestration/YinXun2PathMeasurer.cs`：改用自有 `DefaultReferenceMetrics()`。
- `Detection.Orchestration/YinXun2SingleSession.cs`：补 ROI、内部参考段扣除、`PowerPrefix`、`RoiIlDb/VendorRoiIlDb/AcquiredRoi*`、`IsDisposed`。
- `Detection.Orchestration/YinXun2Station.cs`：吸收 +8/−5 差异。

命名与抽象决定：

- 保留 detection 的 `Lga50Metrics/Lga50MetricsConfig/Lga50Peak/Lga50CurveMapping` 与 `ILga50CurveSource`；把迁入代码中的 `CurvePeak/CurveMetricsConfig` 对应替换为 `Lga50*`。
- LGA50 由 `OfdrCurveSource` 实现 `ILga50CurveSource`，GM-IX 由 `YinXun2CurveSource` 实现同一接口；`MetricTableRunner` 不因设备分支改写。
- 保留 detection 独有文件：`JumperFingerprint`、`Lga50Station`、`OfdrCurveSource`、`Jumper*`。
- `OcsRouteController` 仅 `GmixCk.App` 使用，不迁入。

测试：把 `PufValidationTests`、`DeviceConfig` 用例迁入 `Detection.Tests`，补 `tests/fixtures/gmix/puf_validation.json`，在 `Program.cs` 注册。

判据：`dotnet build products/detection/Detection.sln` 0 警告 0 错误；`Detection.Tests` 输出 `PASS detection vendor+orchestration`，退出码 0。

### 阶段 2：目标框架升级

- `Detection.Core/Vendor/Orchestration/Tests`：`net8.0` → `net10.0`。
- `Detection.App`：`net8.0-windows` → `net10.0-windows`。
- 根 `global.json` 已固定 SDK 10.0.100（rollForward 到 10.0.404），无需新增配置文件。
- `System.IO.Ports` 保持 8.0.0，不引入新依赖。

判据：0 警告 0 错误；测试仍 PASS。若阶段 0 确认 net8 无 EOL 警告且升级风险过大，可仅让 `Detection.App.Ocs` 用 `net10.0-windows`、后端保持 net8，但需在本计划中书面记录该偏离。

### 阶段 3：新增 Detection.App.Ocs

- 新建 `products/detection/src/Detection.App.Ocs`，从 `GmixLx.App.Ocs` 迁入全部非 bin/obj 文件，命名空间统一 `Detection.App.Ocs`。
- csproj：`net10.0-windows`、`UseWPF=true`、`PlatformTarget=x64`、沿用 `TreatWarningsAsErrors=true`；仅引用 `Detection.Core` + `Detection.Orchestration`；图标复用 `products/gmix/Assets/guangmai.ico`。
- `AppPaths` 改为：
  - SDK：`references/YinXun_2/customer`
  - 标定：`products/detection/config/yinxun2_reference_calibration.json`
  - PUF 模型：`products/detection/config/puf_apc_v1.json`
- `config.txt` 落到 `products/detection/config/config.txt`，csproj 保留“开发复制 + 发布不覆盖现场 config.txt”的两个 Target。
- 把 `Detection.App.Ocs` 加入 `Detection.sln`；`Detection.App` 保持不动。
- 判据：构建 0/0；启动冒烟；缺失 SDK/标定/PUF 模型时显示明确错误，不静默兜底。

### 阶段 4：文档收口

| 文档 | 动作 |
|---|---|
| `docs/detection/SRS_检测平台_v0.5.md`（SRS-DET-001） | 由 v0.4 升版：§1.3 设备矩阵改为 LGA50-D + GM-IX + OCS；删除“不接入 GM-IX 整机”；新增 OCS 变体 UI、PUF 实验性、对应验收用例与 TBD |
| `docs/detection/SDD_检测平台_v0.2.md`（SDD-DET-001） | 由 v0.1 升版：六工程结构、`Detection.App.Ocs`、PUF 位置、曲线源/标定/指标管线、测试与发布 |
| `docs/detection/ocs/SRS_OCS变体_v0.1.md`（SRS-DET-002） | 新写增量需求：双页签流程、OCS 指标表列与口径、PUF 三态、64 路、验收 |
| `docs/detection/ocs/SDD_OCS变体_v0.1.md`（SDD-DET-002） | 新写增量设计：装配、UI 结构、数据流、线程、错误、PUF、发布、测试；声明继承 SDD-DET-001 |
| `docs/README.md` | 权威矩阵改为 detection 为唯一主线；`docs/gmix-lx/*` 标为历史参考；补 OCS 变体文档行 |
| `products/detection/README.md` | 更新工程表、构建/测试/发布命令、config 说明 |
| `products/gmix-lx/README.md` | 顶部加“已归档，正本见 products/detection”说明 |
| `.trae/rules/00-scope.md`、`10-architecture.md`、`20-change-workflow.md` | 主线定义改为 detection；补 `Detection.App.Ocs` 不引 Vendor、PUF 暂居 Core 的例外；验证命令覆盖 App.Ocs |

判据：文档地图无“双正本”；旧文档明确标为历史；新增文档含需求→设计→测试追溯。

### 阶段 5：归档 gmix-lx 与 CI

- 从 `.github/workflows/ci.yml` 删除 GM-IX-LX 的 Build/Test 两步；GM-IX-GE 保持（独立工程）。
- `products/gmix-lx` 保留源码作为归档，不删除；README 标注只读，不再接受功能改动。
- 根 `README.md` 与 `docs/README.md` 同步指向 detection。
- 判据：CI 绿；全仓新文档不再把 gmix-lx 当正本。

## 关键文件

- [MetricTableRunner.cs](file:///c:/Mycode/GM-OFDR/products/detection/src/Detection.Orchestration/MetricTableRunner.cs)
- [YinXun2SingleSession.cs](file:///c:/Mycode/GM-OFDR/products/detection/src/Detection.Orchestration/YinXun2SingleSession.cs)
- [Lga50Metrics.cs](file:///c:/Mycode/GM-OFDR/products/detection/src/Detection.Core/Lga50Metrics.cs)
- [Detection.App.csproj](file:///c:/Mycode/GM-OFDR/products/detection/src/Detection.App/Detection.App.csproj)
- [Detection.sln](file:///c:/Mycode/GM-OFDR/products/detection/Detection.sln)
- [ci.yml](file:///c:/Mycode/GM-OFDR/.github/workflows/ci.yml)
- [SRS_检测平台_v0.4.md](file:///c:/Mycode/GM-OFDR/docs/detection/SRS_检测平台_v0.4.md)
- [SDD_检测平台_v0.1.md](file:///c:/Mycode/GM-OFDR/docs/detection/SDD_检测平台_v0.1.md)
- [README.md（文档地图）](file:///c:/Mycode/GM-OFDR/docs/README.md)

## 验证方案

```powershell
# 构建与测试（最终门槛）
dotnet build products/detection/Detection.sln -c Release
dotnet run --project products/detection/src/Detection.Tests -c Release --no-build

# 契约检查（L1）
powershell -File devices/lga50/tools/check_contract.ps1
```

通过判据：

- 构建 0 警告 0 错误；
- 测试输出 `PASS detection vendor+orchestration`，退出码 0；
- `check_contract.ps1` 输出 `PASS 7，FAIL 0`；
- `Detection.App.Ocs` 启动后可读 SDK/标定/PUF 模型，缺失时给出明确错误；
- 回归重点：8 峰（−77.5/50/250）、11 列指标列序与数值、电平偏移只加一次、ROI 段差法（k=100；k=0 回退厂商 IL）、PUF 三态、LGA50 离线表与批次链路。

## 范围外

- 不新建 `Detection.Puf` 工程（Gate 3 前不产品化）；
- 不引入新 NuGet 依赖；
- 不改 RL/IL 公式、CSV 列序与契约字段；
- 不迁移 `GmixCk.App`（随 gmix-lx 归档）；
- 不提交代码，除非用户明确要求。
