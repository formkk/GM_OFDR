# OPM_test 项目规则

适用范围：本仓库全部测试代码、数据、文档与 AI 协作。优先级：安全 > 数据真实性 > 口径一致 > 流程完整 > 效率。

## R-SAFE 激光与功率安全

- MUST 在断纤、清洁端面、插拔连接器前确认光源状态；禁止直视光纤端面与出光口（1310 nm 不可见）。
- MUST 保持 VOA 衰减 ≥20 dB 作为 OPM 保护态，仅在采参考时短暂置 0 dB。
- MUST 在测得功率 > +10.5 dBm 时立即将 VOA 置 20 dB 并终止当前点；OPM 上限 13 mW（+11.14 dBm）。
- MUST 使用 APC 端面并保持清洁；连接器损耗按约 0.2 dB 计入误差分析。

## R-HW 硬件与光路

- MUST 固定使用 VOA 器件 2（TCP 8202）与 mOPM-B1 通道 1（TCP 8203）；脚本默认值不得改回其他器件/端口。
- MUST NOT 使用 8208 作为测试功率计（恒读 +24.9 dBm，与本光路无关）。
- MUST 在方案与报告中用 `HW-nnn` 引用设备，不直接写 IP/序列号。
- MUST 在硬件、槽位、端口或光路变更后 24 h 内更新 `docs/01-硬件档案/` 与 `设备台账.csv`，并追加变更记录。
- MUST 在 VOA 设置衰减后回读校验，回读不一致按通信异常处理。

## R-REF 参考值

- MUST 在波长或光路变更后重采参考；参考超过 24 h 必须重采。
- MUST 在报告中声明参考方式：`bypass` 为绝对 IL；`0db` 不含 VOA 固有插损（≤0.9 dB）。
- MUST 将参考写入 `reference.json`，键为 `<opm端口>/<波长>`，并保留时间戳。
- MUST NOT 手工编辑 `reference.json` 中的测量值。

## R-OFDR OFDR 采集

- MUST 在调用 SDK 前关闭 GM-IX-LX / GM-IX-GE 等占用进程。
- MUST 使用固定 SDK 路径 `C:\Mycode\GM-OFDR\references\YinXun_2\customer\ocs_measurement.dll`，不复制/替换 DLL。
- MUST 在 VOA 切换后等待数据稳定（厂商 IL 连续 3 帧变化 <0.05 dB）再记录，最多丢弃 15 帧。
- MUST NOT 将厂商 ROI `insertion_loss_db` 直接作为 IL（高衰减饱和）；默认用段差法，并声明其动态范围限制。

## R-DATA 数据与产物

- MUST 每次运行新建 `out/<YYYYmmdd_HHMMSS>/`，只增不改，禁止覆盖或删除历史目录。
- MUST 原始数据逐帧记录（时间戳、方向、设定值、回读值、帧号、dBm、mW）。
- MUST 使用 UTF-8 BOM 输出 CSV，保证 Excel 直接打开不乱码。
- MUST 汇总 CSV 只含测量数据，不含 PASS/FAIL 判定列；判定在控制台输出。
- MUST 在报告中写出数据目录相对路径（`out/<时间戳>/文件.csv`）。
- MUST NOT 编造、补写或平滑任何测量数据。

## R-CODE 代码

- MUST 仅使用 Python 标准库实现仪器通信与数据处理，不引入 pyvisa 等外部依赖。
- MUST 使用 SCPI over 裸 TCP、行结束符 `\n`；模块直连命令不带机箱号/槽位号。
- MUST 将判定门限、采样数、稳定时间作为命令行参数，不硬编码。
- MUST 保持脚本默认参数与现场实测一致（`--dev 2 --opm 8203 --ch 1 --wl 1310`）。
- SHOULD 在每步 SCPI 后检查 `:SYSTem:ERRor?`，超时重连一次后标 `ERROR` 继续，不中断整批。

## R-DOC 文档

- MUST 让每份 TP/TR 含文档控制表：编号、版本、状态、日期、关联 HW/TP/TR。
- MUST 保证报告结论可回溯到 `out/` 原始数据，且统计量可用原始数据复算。
- MUST 全项目统一 IL 口径：`IL = P_ref − P(n)`（单程）；OFDR 双程测量必须除以 2。
- MUST 保持 TP-001 系列报告列序：方向、设定 dB、IL_OPM、IL_seg、偏差(seg−OPM)、偏差(seg−设定)、seg σ。
- MUST 在方案/报告变更时升版并记录变更历史；作废文档保留并标注替代版本。
- MUST 将方案、报告、硬件档案放入 `docs/` 对应子目录，根目录只保留入口 README、代码与数据。

## R-AI AI 协作

- MUST 在修改代码或文档前先读取现有内容，不基于假设改写。
- MUST 遵从用户已确认的口径、结论与表格列序，不擅自"优化"或新增未要求的内容。
- MUST 在不确定硬件事实时查 `docs/01-硬件档案/` 或直接询问，不猜测端口与参数。
- MUST NOT 因任务未要求而新增 UI 样式、额外功能或重构非相关代码。
