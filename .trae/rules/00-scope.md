# 项目阶段与范围红线

## 主线定位（2026-12-07 更新）

- **检测平台（OCS + OFDR）是唯一产品主线**：`products/detection/`；需求与设计在 `docs/detection/`，继承链 GM-IX → LGA50 → 检测平台。GM-IX 与 LGA50-D 双设备、`Detection.App` 与 `Detection.App.Ocs` 双 UI 变体都在此线内。
- **`products/gmix-lx` 已归档（2026-12-07）**：其 GM-IX / OCS / PUF 能力已全量合并进 detection，源码只读、不再参与 CI；需求与设计正本归 `docs/detection/`。
- **GM-IX-CK v0.9 是内部测试专用单页上位机**：代码在 `products/gmix-lx/src/GmixCk.App`，不属于 GM-IX-LX 产品、不迁入 detection、不参与 CI/正式发布；仅允许该应用及其直接依赖的 Orchestration 支撑做内部测试改动。定位正本见 `docs/gmix-ck/README.md`。
- **现行设备是 GM-IX（UDP `192.168.1.199:10086` + `ocs_measurement.dll`）**，按设备线以适配方式接入，不另立上位机；**型号名 GM-IX 专指本代设备**。
- **GM-IX G1（QT2144 采集板 + 千兆网 + `qt_acq/ofdr/detect`）是历史设备线，已冻结（2026-11-17 退役）**：整机因设备缺陷停用，`products/gmix/src/Gmix.{Vendor,Acquirer,App,Commit}` 只接受缺陷修复与文档同步，不再扩功能；`Gmix.Core`、`Gmix.Import` 仍被检测平台直接引用，继续维护。实测证据归档在 `docs/archive/gmix-qt2144/`。
- **LGA50 是第二设备线**：`devices/lga50/` 只保留抓包与工具；L1 契约在 `docs/contracts/统一数据契约_v*.md`。
- **ofdr_platform 是预研平台**：未接入硬件，已冻结；与产品线无继承关系，不得作为实现基线或"待同步"对象。
- **CNN 是独立评估线**：只做指纹评估，不改产品线代码与契约。
- **Study 是学习、研究及相关知识库**：培训、原理、专题与学习笔记归此，不并入 `docs/` 治理文档根。

## 范围红线

- 预研平台一期（`OFDR.Platform.sln` 七个程序集）已冻结，仅接受缺陷修复与文档同步；范围以 `docs/platform/SRS_OFDR_Platform_v0.9.md` §4.9 为准。
- 硬件尚未定型：FPGA 采集板的形态、网络协议与帧格式未确认（SRS TBD-15）。**协议未确认前不得臆测实现**；未确认点必须登记 `TBD-15` 或对应 TBD 编号，并在代码中走"明确拒绝/空实现"路径，禁止静默兜底、禁止用猜测值写死。
- LGA50 未闭合参数（T-01~T-06）不得用猜测值实现；先在契约或 SRS 登记，再写代码。
- `research/demo-lga50` 是行为基线证据（公式、协议、默认值、CSV 列序），**只读，禁止修改**，不参与主解决方案构建。
- 不引入 NuGet 或其它第三方依赖。确需引入时，先修改对应 SDD 约束并新增 ADR，再动代码。
- 不新增"以防万一"的抽象：接口预留、空适配器、未使用的配置项一律不做；等真实需求出现再加。
- `references/` 为厂商资料与手册，不参与构建；不得把其中的二进制复制进发行产物或源码目录。`products/gmix/runtime/` 的既有复制已按用户明确豁免，仅限测试运行时，不得扩散。

## 跳线 PUF 定位（2026-12-02）

- 研究归口 `CNN/jumper_puf/`，研发计划正本 `docs/puf/PLAN_PUF_v0.1.md`；研究阶段不得修改产品线代码、契约与口径。
- 最终集成到 OFDR 上位机，产品化形态为 `Detection.Puf` 算法库（输入窗口块、输出身份与分数）；**Gate 3 通过前不得创建该工程或预留接口**。Gate 3 前允许 PUF 原型暂居 `Detection.Core/Puf`，仅作为 `Detection.App.Ocs` 的实验性能力，必须显式标注且不得参与放行结论。
- 未确认项登记 `TBD-PUF-*`；推进与验收只按 PLAN 的 Gate 0~4 判据，不得自造指标替代。
