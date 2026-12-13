# GM-IX-GE v1.1 通用 DUT OFDR 检测上位机

> **产品代号**：GM-IX-GE
> **定位**：通用 DUT OFDR 检测，单页距离域曲线；面向触摸式上位机（Surface Go 2 1800×1200 / J1900 工控一体机 1920×1080）
> **来源**：2026-11-26 从 [GM-IX-LX](../gmix-lx/README.md) 改写，独立产品目录与解决方案，不引用 gmix-lx 工程
> **设备**：GM-IX（YinXun_2），UDP + 厂商 `ocs_measurement.dll`

## 1 范围

| 能力 | 状态 |
|---|---|
| 单路GM-IX OFDR 采集、距离域曲线 | 保留 |
| ROI IL / ROI RL（并入曲线标题栏）、峰事件表（序号/位置/RL/状态） | 保留 |
| 系统参数（峰阈值、电平偏移、空间/时间平均、取样点数）与显示参数（ROI 起终点、显示上限） | 保留 |
| 单次采集、连续采集、保存曲线 CSV、导出曲线 PNG | 保留 |
| OCS 1×8 / 8×8 光开关与 64 路指标表 | **移除**（不再提供页签） |
| 批次提交、跳线维护、指纹采集与比对 | **移除** |

曲线数据只来自内存，不读文件、不落盘；CSV/PNG 是显式用户操作。

## 2 工程结构

```text
products/gmix-ge/
├─ GmixGe.sln
├─ global.json                         # .NET 10 SDK 10.0.404
├─ config/
│  ├─ config.txt                       # 开机默认参数（复制到 exe 同目录）
│  └─ yinxun2_reference_calibration.json
└─ src/
   ├─ GmixGe.Core/                     # 纯域模型：曲线/峰/事件过滤、参考标定、config
   ├─ GmixGe.Vendor/                   # 厂商归口：YinXun_2 SDK 绑定（无串口依赖）
   ├─ GmixGe.Orchestration/            # 单路会话与曲线前处理
   ├─ GmixGe.App/                      # 单页 WPF 应用（.NET 10）
   │  ├─ Views/CurveView.xaml           # 唯一主界面
   │  ├─ ViewModels/CurveViewModel.cs
   │  ├─ Visualization/                # MinMaxPyramid + CurvePlotControl
   │  └─ Themes/Tokens.xaml
   └─ GmixGe.Tests/                    # 离线验证（控制台断言 + 退出码）
```

依赖方向：`Core → BCL`；`Vendor → Core`；`Orchestration → Core + Vendor`；`App → Core + Orchestration`。厂商类型、`DllImport`、原生句柄只允许出现在 `GmixGe.Vendor`。

## 3 构建与验证

需要 .NET 10 SDK（`global.json` 固定 `10.0.404`）。命令在 `products/gmix-ge` 下执行：

```powershell
dotnet build GmixGe.sln
dotnet run --project src/GmixGe.Tests --no-build
```

判定：构建 0 警告 0 错误；测试输出 `PASS gmix-ge core+vendor+orchestration`，退出码 0。

2026-11-26 实测：

- `dotnet build GmixGe.sln` → 0 警告 0 错误；
- `dotnet run --project src/GmixGe.Tests --no-build` → 52 项 PASS，最后一行 `PASS gmix-ge core+vendor+orchestration`，退出码 0；
- 启动冒烟：Debug 与 Release 发布 exe 均可打开主窗口。

## 4 单页 UI

- **自适应设计画布**：启动时按主屏工作区比例自动选择——3:2 屏用 1200×800，16:9 屏用 1600×900，由 `Viewbox` 等比缩放铺满窗口；窗口默认最大化，最小 800×520，任何 DPI/窗口尺寸下都完整可见，不横向/纵向裁切。
- 顶部品牌条：产品名、设备连通提示灯（圆点 + 文字：绿=设备就绪 / 土黄=设备未连接，悬停看判定依据）、版本、时钟（深绿）。
- 左侧参数面板（可折叠，宽 224 DIP）：系统参数默认收起（点击标题行展开）、显示参数按“标签 + 输入框同行”排布，输入框一屏可见无需滚动；单次/连续/保存三个大按钮。
- 右侧：曲线区（顶部不再显示区域标题，只保留居中 ROI IL/RL 与右侧工具条，含 A/B 游标、峰标记、阈值线、可拖动参考线、滚轮/按钮缩放、拖动平移）→ 峰事件表（无独立标题栏）。A/B 游标底部为“方框 + 左右箭头”标签（与参考线标签同款，命中区含标签），触摸可直接拖动；拖动过程中只重绘曲线与游标，**松手后**才统一更新 ROI 输入框、重算 IL/RL 与峰表（峰表仅在新帧时重建）；ROI RL 用线性功率前缀和做 O(1) 区间积分。水平参考线即峰判定阈值：拖动过程中按新阈值实时重画峰，松手后用缓存帧重新选峰并重建峰表、P 编号与阈值输入框（不采集）。标题栏工具条为纯图标：最前方是单次/连续采集（浅绿/深绿，运行中深红），其后依次为 `＋/－` 缩放、显示峰/A-B 段/水平参考线三个开关（ON 时青绿描边）、复位、保存图片、最大化曲线区域（隐藏参数面板与峰表）。
- 底部状态栏：采集状态/错误摘要 + 触摸操作提示；连续采集时每秒刷新“帧率 · 单帧耗时 · 时间平均 · 更新时间”，超过 1 s 无好帧显示“数据中断 N s”。
- 触摸目标：输入框 42 DIP、主按钮 52 DIP、工具按钮 38 DIP；峰表行高 30、表头 34。

## 5 口径约束

- 曲线与峰表扣除 `config.txt` 的 `internal_reference_peak_m`（默认 1.08946 m），DUT 距离从 0 m 起算；事件表只收录 ≥ 0.05 m 的峰。
- 电平偏移只在 Orchestration 内叠加一次；ROI IL/RL 由 `GmixGe.Core.RoiMetrics` 在当前帧数据上按 ROI 区间计算（结果已含显示偏移，不再二次叠加）。
- ROI 口径（2026-11-28 用户裁定，2026-12-01 修订）：**IL 用段差法**，`系统参数 → 取样点数`（默认 100，限 0~100 整数）决定段首/段尾各取的点数；窗口内若检出峰（与峰表同一口径），窗口整体向内跳过该峰并留 2 mm 保护带；避峰后干净区装不下取样点数但 ≥10 点时自动降级为 10 点，连 10 点都不足才判 `-- dB`，不做带峰平均的兜底。**取样点数为 0 时改用厂商 `OcsResultV4.InsertionLossDb` 汇总值**（仅对本次采集的 ROI 有效；采集后拖动 ROI 会显示 `-- dB`，需重新采集）。**RL 始终用段内线性功率积分** `10·lg(Σ10^(L_i/10))`（不加距离权重），禁止使用厂商 `ReturnLossDb`。
- 拖动 A/B 或修改 ROI 起终点（输入框失焦生效）时，**只用缓存帧重算 IL/RL 并重绘曲线、阴影、游标与峰表，不触发采集**；只有点“单次采集/连续采集”才会重新采集。
- 峰值判定：绝对阈值 `peak_threshold_db`（默认 −77.5 dB），合并间隔固定 50 行；事件表另做 5 mm 合并与 10 mm/8 dB 旁瓣标注。
- 参考标定唯一来源：`config/yinxun2_reference_calibration.json` 的 `level_offset_db`；该文件中的 `reference_device: LGA50-D`、`axis`、`mask_before_lga50_m`、`db.*` 仅为标定溯源（LGA50 参考系），GE 运行期不使用。
- 不引入 NuGet 依赖（OCS 串口已移除，`System.IO.Ports` 不再需要）。

## 6 发布与部署（v1.1）

发布形态：自包含文件夹（`win-x64`、非单文件），现场免装 .NET 10 Desktop Runtime，**包内已含厂商 SDK 与参考标定**。命令在 `products/gmix-ge` 下执行：

```powershell
dotnet publish src/GmixGe.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o ..\..\releases\GM-IX-GE-v1.1

# 补齐厂商 SDK 与参考标定（AppPaths 从 exe 目录向上查找，相对层级必须一致）
$dst = '..\..\releases\GM-IX-GE-v1.1'
New-Item -ItemType Directory -Force -Path "$dst\references\YinXun_2" | Out-Null
Copy-Item '..\..\references\YinXun_2\customer' "$dst\references\YinXun_2" -Recurse -Force
New-Item -ItemType Directory -Force -Path "$dst\products\gmix-ge\config" | Out-Null
Copy-Item 'config\yinxun2_reference_calibration.json' "$dst\products\gmix-ge\config" -Force
```

2026-12-01 v1.1 实测：440 个文件 / 151.5 MB（应用 252 文件 / 131.6 MB + 厂商 SDK 31 文件 / 11.6 MB + 标定），`GmixGe.App.dll` 版本 1.1.0；SDK、标定与 `config.txt` 均在包内。

运行日志：`%LOCALAPPDATA%\GM-IX-GE\logs\gmix-ge-yyyyMMdd.log`，按天分文件；坏帧丢弃（帧校验/轴异常）只写日志，不在界面底部显示丢弃帧数。

部署时把整个目录拷到目标主机即可，内部层级由 `AppPaths` 从 exe 目录向上查找：

| 主机 | 屏幕 | 地址 | 设计画布 |
|---|---|---|---|
| Surface Go 2（Windows 11） | 1800×1200（3:2，200% 缩放） | 192.168.1.52/24（网卡“以太网 3”） | 1200×800 |
| J1900 触摸工控一体机 | 1920×1080（16:9） | 192.168.1.71/24 | 1600×900 |

```text
GM-IX-GE-v1.1/
├─ GmixGe.App.exe + 运行时文件
├─ config.txt / config.default.txt
├─ references/YinXun_2/customer/                  # 厂商 SDK，已随包分发
└─ products/gmix-ge/config/yinxun2_reference_calibration.json
```

缺失 SDK 目录或参考标定时，状态栏明确报「未找到 SDK 目录」并保持 `-- dB`，不静默兜底。厂商二进制进入发行包是按用户要求做的部署例外，`releases/` 已在 `.gitignore` 中，不入库。

### 6.1 采集端网络要求（2026-11-27 现场定位）

设备单帧 160000 点（float64，约 1.28 MB），采集速率约 6 帧/s，稳态数据流约 **62 Mbps**，并且每帧是突发传输。

Surface Go 2 + `USB2.0 Ethernet Adapter`（链路 100 Mbps）实测：SDK 能发现并打开设备，但 `ocs_acquire_measurement_v4` 报 `MTA trigger timeout after 15000 ms`；15 s 内 UDP 仅交付约 4800 个数据报（约为应有量的 5%），设备侧与 SDK 均正常。同一台设备在有千兆网卡的主机上采集正常（160000 点、主峰 4.4014 m、`average_ready=1`）。

**结论：采集端必须使用千兆有线网络**，百兆或 USB 2.0 网卡不满足要求。可选部署方式：

| 方式 | 说明 |
|---|---|
| 千兆有线 | USB-C / USB 3.0 千兆网卡（RTL8153、AX88179 等），直插平板 USB-C 口，不经 USB 2.0 hub |
| PC 采集 + 平板远程显示 | 程序跑在有千兆网卡的 PC 上，平板用向日葵/RDP 操作；采集数据不经过平板网卡 |
| Wi-Fi | 仅当 AP 与设备二层互通时可用；抖动可能偶发丢包，不作为正式方案 |

调大系统 UDP 接收缓冲、关闭网卡节能只能缓解，不能突破百兆物理上限。

### 6.2 n>1 平均出现错位副本（2026-11-27 现场定位；2026-12-07 链路已解决）

> **2026-12-07 更新**：更换工业平板后，链路丢包问题已解决。以下为原平板现场记录，保留作历史；n>1 错位副本需在新平台复验。

平板上 `temporal_average_n > 1` 时，同一反射在峰表中出现 1~2 个错位副本：位置约为主峰的 0.96~0.996 倍、电平低 0~6 dB；改成 `n=1` 后副本消失。GM-IX-LX 与 GM-IX-GE 的采集、找峰代码已逐行核对一致；开发机同参数连续多帧（含平均完成帧）均无副本。

当前判断：设备发往平板的每帧样本存在少量丢失，厂商按“实际收到的样本数”折算距离轴，使每次扫描被不同程度压缩；`n>1` 平均后不同压缩比的扫描叠加，形成错位副本，副本权重对应该扫描在平均组中的占比（1/4 ≈ −6 dB）。`n=1` 只是不再叠加，测量值仍可能整体偏移 0.3~1.7%，**不能当作正确数据**。

原待处理项（链路丢包）已随工业平板更换解决；剩余项是在新平台复验 n>1 是否仍有错位副本。见 TBD-GE-04。

已在 v1.0（2026-11-27 重发）加入两项程序侧缓解：采集期间进程优先级提到 `AboveNormal`（让厂商 DLL 的收包线程优先拿到 CPU）、连续采集时界面刷新限制为不超过 5 fps。

2026-11-28 追加**轴完整性门禁**：`m=1` 时要求厂商返回 160000 点且步距等于 `0.0004258363425773126 m`（相对容差 1e-6），不符即以 `ErrorClass.Measurement` 拒收该帧，不显示、不保存——把“按实收样本折算距离轴”的坏帧挡在显示之前。

2026-11-30 追加**帧间峰位一致性校验**（`GmixGe.Core.FrameConsistency`）：轴正常的重建帧仍可能内容被等比压缩或叠出副本，因此与上一好帧比对——① 最强峰位置偏差 >0.2% 判坏帧；② 在参考峰 0.93~0.9995 倍位置出现未匹配、电平差 ≤8 dB 的峰判“错位副本”。连续 3 帧对不上视为 DUT 真实移动/温漂，放弃旧基准由下一帧重建。局限：基准帧本身若是坏帧会被沿用至第 3 次失败，只能降低概率、不能根治；根治仍依赖 TBD-GE-04。

坏帧处理：单次采集自动丢弃并重采，最多连续丢弃 10 帧，达到上限即停止并提示“链路异常，请检查网卡”；连续采集丢弃该帧并继续采下一帧，不中断。丢弃帧数与原因只写运行日志，不在状态栏展示。
