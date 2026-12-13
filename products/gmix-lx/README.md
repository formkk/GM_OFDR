# GM-IX-LX 专用上位机

> **已归档（2026-12-07）**：本目录的 GM-IX OFDR、OCS 1×8/8×8、指标表与 PUF 能力已全量合并进 `products/detection`，源码仅作历史追溯，不再接受功能改动、不再参与 CI。正本见 [products/detection/README.md](../detection/README.md)、[SRS v0.5](../../docs/detection/SRS_检测平台_v0.5.md)、[SDD v0.2](../../docs/detection/SDD_检测平台_v0.2.md)。
>
> **内部测试例外**：`src/GmixCk.App` 是 **GM-IX-CK v0.9 内部测试专用单页上位机**，不属于 GM-IX-LX 产品，不随迁 detection；定位、承载边界与内部发布见 [docs/gmix-ck/README.md](../../docs/gmix-ck/README.md)。

> **产品代号**：GM-IX-LX
> **定位**：GM-IX OFDR 专用上位机（历史）；当前接入 **GM-IX（YinXun_2）**：UDP `192.168.1.199:10086` + 厂商 `ocs_measurement.dll`
> **来源**：2026-11-23 从 `products/detection`（检测平台）独立 fork，2026-12-07 合并回 detection
> **产品主线**：`products/detection` 为唯一主线；本目录已归档

## 0. 文档入口

| 内容 | 位置 |
|---|---|
| 设计说明书（正本，v0.9） | [SDD：GM-IX-LX v0.9](../../docs/gmix-lx/SDD_GM-IX-LX_v0.9.md) |
| UI 设计（分册草案） | [SDD：GM-IX-LX UI v0.1](../../docs/gmix-lx/SDD_GM-IX-LX_UI_v0.1.md) |
| UI 技术选型（草案） | [ADR-001：WPF + .NET 10](../../docs/gmix-lx/ADR-001_WPF与NET10.md) |
| 迁移清单（草案） | [WPF + .NET 10 迁移清单](../../docs/gmix-lx/迁移清单_WPF_NET10.md) |

## 1. 接入范围

| 能力 | 状态 |
|---|---|
| GM-IX OFDR（SDK 采集、距离域曲线） | 保留 |
| OCS 1×8 + 8×8 光开关与 64 路批次 | 保留 |
| 单次测量、11 列指标表、曲线弹窗、CSV 导出 | 保留 |
| 多次平均 / 精度统计（N>1） | 保留 |
| 设备调试页（原始曲线、ROI、采集参数） | 保留 |
| 参考标定（`yinxun2_reference_calibration.json`） | 保留 |
| 昊衡 LGA50-D 设备接入（TCP 4300 / `OfdrClient`） | **移除** |
| 跳线维护、指纹采集与比对 | **移除** |

判据参考系仍沿用历史 GM-IX/LGA50 锚点（`4.440 m` / `10.601 m` / `0.000185 m/行`），仅作参考系坐标，不代表接入 LGA50 设备。

## 2. 工程结构

```text
products/gmix-lx/
├─ GmixLx.sln
├─ config/
│  └─ yinxun2_reference_calibration.json   # 参考标定（从检测平台复制）
└─ src/
   ├─ GmixLx.Core/           # 纯域模型、曲线/峰/指标计算、参考标定
   ├─ GmixLx.Vendor/         # 厂商归口：YinXun_2 SDK + OCS 串口协议
   ├─ GmixLx.Orchestration/  # 台架装配、指标表、组提交、批次状态机
   ├─ GmixLx.App/            # WinForms UI（回退基线，同解决方案内保留）
   ├─ GmixLx.App.Wpf/        # WPF 目标发布 UI（TBD-LX-03 待产品裁决）
   │  ├─ Views/              # 页面壳（DeviceDebugView / MetricTableView）
   │  ├─ ViewModels/         # MainViewModel 等
   │  ├─ Visualization/      # MinMaxPyramid + CurvePlotControl 曲线渲染
   │  └─ Themes/Tokens.xaml  # 设计令牌（颜色/字体/间距）
   ├─ GmixCk.App/            # GM-IX-CK v0.9 内部测试专用单页应用（非 GM-IX-LX 产品，不随迁）
   └─ GmixLx.Tests/          # 契约回放、编排与设备适配测试
```

依赖方向与检测平台一致：`Core → BCL`；`Vendor → Core`；`Orchestration → Core + Vendor + Gmix.Core`；`App` / `App.Wpf → Core + Orchestration`。厂商类型只允许出现在 `GmixLx.Vendor`。

## 3. 构建与验证

需要 .NET 10 SDK（`products/gmix-lx/global.json` 固定 `10.0.404`）。命令必须在 `products/gmix-lx` 目录下执行：

```powershell
cd products/gmix-lx
dotnet build GmixLx.sln
dotnet run --project src/GmixLx.Tests --no-build
```

判定标准：构建 0 警告 0 错误；测试输出 `PASS gmix-lx vendor+orchestration`，退出码 0。

真机联调入口：

```powershell
cd products/gmix-lx
# GM-IX 单路冒烟
dotnet run --project src/GmixLx.Tests -- --live-yinxun2
# GM-IX 64 路指标表
dotnet run --project src/GmixLx.Tests -- --live-yinxun2-table
```

## 4. 口径约束

- 批次记录文件名固定 `detection.json`，字段语义与检测平台一致；`deviceInfo.ofdrPlatform` 取 `YinXun2`。
- 11 列指标表的列名、列序、计算口径不变；`RL` 为设备内部参考，不是绝对回损。
- 曲线与指标必须处于同一电平刻度（叠加 `level_offset_db`）：偏移只在 Orchestration 内叠加一次（`YinXun2SingleSession.Acquire`、`MetricTableRunner`、`YinXun2PathMeasurer.Measure`），`Core` 与 UI 只消费；坐标分两套——曲线页为原生轴米，A/D 判据为参考系米。
- 配置是不可变快照；参考标定变化需同步 `config/yinxun2_reference_calibration.json`。
- 不引入新的第三方依赖；`System.IO.Ports` 仍是唯一 NuGet 依赖（OCS 串口）。

## 5 发布与部署（M-45）

发布形态：**自包含文件夹**（`win-x64`、非单文件），现场免装 .NET 10 Desktop Runtime。命令在 `products/gmix-lx` 下执行：

```powershell
dotnet publish src/GmixLx.App.Wpf -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o releases/GM-IX-LX
```

部署目录需保持与仓库相同的相对层级，`AppPaths` 会从 exe 目录向上查找：

```text
GM-IX-LX/
├─ GmixLx.App.Wpf.exe + 运行时文件
├─ references/YinXun_2/customer/
└─ products/gmix-lx/config/yinxun2_reference_calibration.json
```

实测：409 个文件 / 140.1 MB；发布 exe 可直接启动，单实例第二份退出码 0，exe 图标可提取。缺失 SDK 目录或参考标定时，开始测试会在状态栏报「未找到 SDK 目录 / 未找到参考标定文件」，不静默兜底。

> 发布产物只允许包含一套 App（WPF 或 WinForms），由 M-46 固化打包规则。
