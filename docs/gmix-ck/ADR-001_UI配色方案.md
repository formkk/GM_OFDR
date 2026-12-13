# ADR-001：GM-IX-CK UI 配色与主题切换

| 项 | 内容 |
|---|---|
| 文档编号 | ADR-CK-001 |
| 版本 | v0.1（草案） |
| 日期 | 2026-12-08 |
| 状态 | 草案，待评审 |
| 适用 | `products/gmix-lx/src/GmixCk.App`（GM-IX-CK 内部测试版） |
| 关联 | [GM-IX-CK 定位](README.md)、[ThemeManager.cs](../../products/gmix-lx/src/GmixCk.App/Themes/ThemeManager.cs)、[Tokens.xaml](../../products/gmix-lx/src/GmixCk.App/Themes/Tokens.xaml) |

> 本 ADR 只覆盖 GM-IX-CK 内部测试应用，不进入 `products/detection` 产品主线，也不作为产品级 SRS/SDD 的一部分。若产品线采用同一配色体系，应另立产品级 ADR 并更新 detection UI SDD。

## 1 背景

GM-IX-CK 是单页仪表式上位机，包含距离域曲线、OCS 通道设定、IL-DUT/RL-DUT 大数值和状态反馈。最初只有深色蓝色调，后续增加清华紫、多巴胺、工业橙、早期 CRT 终端、极夜蓝 Nord，共 6 套主题。

实际使用中发现：

- 大数值 `IL-DUT / RL-DUT` 原本与状态反馈共用 `SuccessBrush` 的亮绿色；在工业橙等主题下，亮绿色与主色冲突，成为第二强调色。
- “成功状态”和“数值高亮”语义不同：前者是状态判断，后者只是视觉焦点，不应强制使用同一种颜色。
- 需要给后续主题维护、产品化复用和无障碍检查留下决策记录。

## 2 决策

### 2.1 六套主题

| 主题 | 背景色 | 面板/卡片 | 主色 | 高注意力色 | 曲线 / 峰 | 成功/PASS | 危险 |
|---|---|---|---|---|---|---|---|
| 蓝色调（One Dark Pro） | `#1B1F24` | `#232830` | `#4C8DFF` | `#60A5FA` | `#98C379` / `#D19A66` | `#4CC46A` | `#E06C75` |
| 清华紫（Tokyo Night） | `#12131C` | `#1B1D2B` | `#8B5CF6` | `#C4B5FD` | `#7AA2F7` / `#E0AF68` | `#9ECE6A` | `#F7768E` |
| 多巴胺（GitHub Light） | `#F6F8FA` | `#FFFFFF` | `#2563EB` | `#2E7D32` | `#0E7490` / `#C2410C` | `#15803D` | `#B91C1C` |
| 工业橙 | `#1A1A1A` | `#252525` | `#FF7A00` | `#FFB300` | `#FFB300` / `#FFD600` | `#43A047` | `#E53935` |
| 早期 CRT 终端 | `#050A06` | `#0A120B` | `#22C55E` | `#86EFAC` | `#39FF14` / `#CCFF66` | `#4ADE80` | `#F87171` |
| 极夜蓝 Nord | `#242933` | `#2E3440` | `#5E81AC` | `#88C0D0` | `#88C0D0` / `#D08770` | `#A3BE8C` | `#BF616A` |

> 除工业橙保留为基准外，其余 5 套改用成熟开源配色体系作为参考：蓝色调参考 One Dark Pro，清华紫参考 Tokyo Night，多巴胺参考 GitHub Light，早期 CRT 终端取荧光绿终端配色，极夜蓝采用官方 Nord 色板并把页面压暗一阶以拉开背景层次。
> 高注意力色统一采用**主色同族、提亮或加深一档**，与工业橙“橙 → 琥珀”的关系一致；不使用跨色相补色，避免暖色高亮与冷色主题冲突。多巴胺为亮底例外：高亮改用绿色 `#2E7D32`，与蓝色主色同属冷调，且在白底上比深蓝更醒目。

> 高注意力色用于 OCS 状态（“未应用 / 已应用”）与 IL-DUT/RL-DUT；成功/PASS 色当前不在 CK 主面板出现。曲线、峰、游标、参考线属于数据色，不参与四层色彩语言。

### 2.2 语义色拆分

GM-IX-CK 的色彩语言固定为四层，所有主题按同一映射：

1. **背景色**：`Page / Card / Input / Header`，负责层级与区域划分。
2. **主色**：`Accent / Action / Continuous`；用于两个采集按钮、OCS“应用”按钮与选中态。
3. **高注意力色**：`Highlight`；用于 OCS 状态（“未应用 / 已应用”）与 `IL-DUT / RL-DUT`，**不表示成功**。
4. **通用字符色**：`TextPrimary / TextMuted`；用于标签、说明、版本号。

补充：

- `SuccessBrush` 只保留给真正的成功/PASS 语义（当前 CK 主面板不出现）。
- `DangerBrush` 只用于危险/失败。
- 曲线、峰、游标、参考线属于数据色，不参与上述四层；各主题可独立取色，但需与背景保持足够对比。

### 2.3 主题切换入口

- 位于主窗口右上角、软件版本号前；
- 六个 16×16 色块，选中项有高亮描边；
- 默认清华紫；
- 当前仅在会话内有效，重启恢复默认；不写入测量结果或配置快照。

### 2.4 实现方式

- `Themes/ThemeManager.cs` 维护 6 套调色板（Solid / Gradient / Highlight / Success / Danger）；
- `Themes/Tokens.xaml` 使用 `DynamicResource` 引用画刷；
- 切换时替换画刷与渐变资源，已加载的 StaticResource 引用一并刷新；
- `CurvePlotControl` 订阅 `ThemeChanged`，清空并重建曲线、峰、游标、参考线缓存画笔；
- 主题只影响 UI，不参与采集、IL/RL 口径、CSV 或结果记录。

## 3 理由

1. **避免第二强调色**：大数值是视觉焦点，使用主题高亮色后，整体只保留一个主强调色；成功绿只出现在小面积状态文字上。
2. **保持语义清晰**：成功、危险、数值强调相互独立，避免把“数值大”误读为“状态好”。
3. **适配不同主题**：工业橙/Nord 下，亮绿色与主色冲突明显；按主题选高亮色能保持协调。
4. **不改变测量**：所有改动只在 UI 层，不影响 8 峰判定、ROI、IL/RL 或发布数据。

## 4 备选方案

| 方案 | 否决理由 |
|---|---|
| 所有主题统一使用亮绿 `SuccessBrush` 高亮大数值 | 工业橙、蓝色调下与主色冲突，形成第二强调色 |
| 大数值统一使用主题 `AccentBrush` | 部分主题 Accent 与背景对比不足（如 Nord `#5E81AC`），大数值不够醒目 |
| 所有状态都使用高亮色 | 失去成功/警告/危险语义，现场容易误读 |
| 自动跟随系统深浅色 | CK 为内部测试工具，增加维护面，收益不足 |
| 把配色写入产品 SDD | CK 不属于产品主线，写入会造成主线文档污染 |

## 5 约束

1. 文本对比度目标 ≥ 4.5:1；深色底上的大数值尽量 ≥ 7:1。
2. 颜色不得作为唯一状态标识；状态文字、图标或文案仍需保留。
3. 不引入第三方依赖；主题仅改变颜色资源。
4. 新增主题必须同时提供 Solid、Gradient、Highlight、Success、Danger 与曲线/峰/游标颜色，并通过切换冒烟。
5. 主题选择不持久化；如需持久化，另立配置项，禁止写入测量结果或 `detection.json`。
6. 本 ADR 不改变 `docs/detection/` 的任何产品级口径。

## 6 后果

- 正面：6 套主题可切换；大数值与主题协调；语义色边界清晰；调色板集中在 `ThemeManager`，便于维护。
- 负面：主题数量增加，维护与对比度检查成本上升；色板变更需要同步本 ADR 与 CK README。
- 边界：产品线不自动继承；若 GM-IX-OCS 或检测平台采用同一体系，需另立产品级 ADR 并更新 UI SDD。

## 7 验证

```powershell
cd products/gmix-lx
dotnet build GmixLx.sln
dotnet run --project src/GmixLx.Tests --no-build
```

判据：构建 0 警告 0 错误；测试 `PASS gmix-lx vendor+orchestration`，退出码 0。

UI 冒烟：

- 六个色块可见，位于右侧版本号前；
- 六套主题逐一切换，背景、卡片、按钮、曲线、峰、游标、检测结果同步刷新；
- OCS 状态与 IL-DUT/RL-DUT 均使用各主题的 `HighlightBrush`；
- 大数值与背景对比度满足约束。

## 8 追溯

| 项 | 内容 |
|---|---|
| 定位与承载 | [docs/gmix-ck/README.md](README.md) |
| 调色板实现 | [ThemeManager.cs](../../products/gmix-lx/src/GmixCk.App/Themes/ThemeManager.cs) |
| 颜色令牌 | [Tokens.xaml](../../products/gmix-lx/src/GmixCk.App/Themes/Tokens.xaml) |
| 主题入口 | [MainWindow.xaml](../../products/gmix-lx/src/GmixCk.App/MainWindow.xaml) |
| 检测结果区 | [DeviceDebugView.xaml](../../products/gmix-lx/src/GmixCk.App/Views/DeviceDebugView.xaml) |
| 曲线画笔刷新 | [CurvePlotControl.cs](../../products/gmix-lx/src/GmixCk.App/Visualization/CurvePlotControl.cs) |
| 规则 | `.trae/rules/10-architecture.md`、`.trae/rules/20-change-workflow.md` |

## 9 变更记录

| 版本 | 日期 | 变更 |
|---|---|---|
| v0.1 | 2026-12-08 | 草案：6 套主题、语义色拆分、HighlightBrush、切换入口与验证方式 |
| v0.2 | 2026-12-08 | 除工业橙外的 5 套改用成熟开源配色参考（One Dark Pro / Tokyo Night / GitHub Light / Material Ocean / Nord），统一背景层级与高注意力色对比 |
| v0.3 | 2026-12-08 | 冷色主题高注意力色改为冷色跨色相（冰青 / 紫 / 薰衣草紫 / 极光紫），工业橙保留琥珀暖色基准 |
| v0.4 | 2026-12-08 | 改为“主色同族提亮/加深”，与工业橙一致；撤销跨色相方案 |
| v0.5 | 2026-12-08 | 多巴胺高注意力色改用绿色 `#2E7D32`（白底对比 5:1） |
| v0.6 | 2026-12-08 | 第五套由石墨青改为“早期 CRT 终端”：碳黑底 + 荧光绿，枚举改为 `CrtGreen` |
