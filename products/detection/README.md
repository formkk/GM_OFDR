# 检测平台（OCS + OFDR）

检测系统上位机，是 GMIX 产品线的后续版本（继承链 GM-IX → LGA50 → 检测平台）。2026-12-07 起为**唯一产品主线**，原 `products/gmix-lx` 的 GM-IX / OCS / PUF 能力已全量合并至此，`products/gmix-lx` 降为只读归档。

## 当前状态

- 设备接入：LGA50-D 与 GM-IX（YinXun_2）双型；
- 编排：64 路批次、指标表、路径流水线；
- UI 变体：`Detection.App`（WinForms，LGA50/跳线维护）与 `Detection.App.Ocs`（WPF，GM-IX 通用曲线 + OCS 指标表 + PUF 状态）；
- 目标框架：net10.0 / net10.0-windows。

> **不在本主线**：GM-IX-CK v0.9 为内部测试专用单页上位机，代码位于 `products/gmix-lx/src/GmixCk.App`，不迁入 detection、不参与本主线 CI/发布；定位见 [docs/gmix-ck/README.md](../../docs/gmix-ck/README.md)。

| 工程 | 说明 |
|---|---|
| `src/Detection.Core` | 纯域：错误分类、OCS 状态、路径计划、批次模型、8 峰指标、ROI 段差法、`DeviceConfig`、PUF |
| `src/Detection.Vendor` | 厂商归口：OCS 串口协议、LGA50-D 客户端、GM-IX SDK 绑定；唯一 `System.IO.Ports` 使用点 |
| `src/Detection.Orchestration` | 批次状态机、路径编排、组流水线、指标表、GM-IX 单路会话 |
| `src/Detection.App` | WinForms 主线应用（LGA50 / 跳线维护） |
| `src/Detection.App.Ocs` | WPF 变体（通用曲线 + OCS 指标表 + PUF 状态） |
| `src/Detection.Tests` | Vendor 契约回放、编排、PUF、配置与真机入口 |

## 入口

| 内容 | 位置 |
|---|---|
| 需求（SRS v0.5） | [`docs/detection/SRS_检测平台_v0.5.md`](../../docs/detection/SRS_检测平台_v0.5.md) |
| 设计（SDD v0.2） | [`docs/detection/SDD_检测平台_v0.2.md`](../../docs/detection/SDD_检测平台_v0.2.md) |
| OCS 变体需求/设计（增量） | [`docs/detection/ocs/`](../../docs/detection/ocs/) |
| 合并决策 | [`ADR-002`](../../docs/detection/ADR-002_合并GM-IX-LX与OCS变体.md) |
| 串口依赖决策 | [`ADR-001`](../../docs/detection/ADR-001_System.IO.Ports.md) |
| OCS 协议分析 / 实测报告 | [`OCS_控制协议分析.md`](../../docs/detection/OCS_控制协议分析.md) / [`OCS_协议实测报告_2026-11-11.md`](../../docs/detection/OCS_协议实测报告_2026-11-11.md) |
| 夹具 | [`tests/fixtures/ocs/`](../../tests/fixtures/ocs/)、[`tests/fixtures/gmix/`](../../tests/fixtures/gmix/) |
| 配置 | [`config/`](config/)：参考标定、`config.txt`、PUF 模型 |

## 构建与测试

```powershell
dotnet build products/detection/Detection.sln -c Release
dotnet run --project products/detection/src/Detection.Tests -c Release --no-build
```

判据：构建 0 警告 0 错误；测试输出 `PASS detection vendor+orchestration`，退出码 0。

发布 WPF 变体：

```powershell
dotnet publish products/detection/src/Detection.App.Ocs -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o releases/GM-IX-OCS
```

发布目录需保持仓库相对层级：`references/YinXun_2/customer/`、`products/detection/config/`。

## 设计约束（不可绕过）

- `Detection.App` / `Detection.App.Ocs` 不引用 `Detection.Vendor`；厂商类型只出现在 Vendor。
- 不引用 `Gmix.Vendor`；`Gmix.Core` 仅复用组存储与指标。
- 串口参数按设备固定：1×8 = 9600 8N1，8×8 = 115200 8N1，`Handshake = None`。
- 8×8 单路命令必须在本地校验输出唯一性。
- 电平偏移只在 Orchestration 注入一次；IL 三段用段差法，DUT 保留 /2。
- PUF 为实验性，不改写测量值、不生成放行结论；Gate 3 前不新建 `Detection.Puf`。

## 待办

- GM-IX 与 LGA50-D 双设备同光路对照（TBD-D15）；
- PUF Gate 3 判据与模型版本策略（TBD-D16）；
- LGA50 扫描触发与基线判定（TBD-D10）。
