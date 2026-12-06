# 交互性能测量方法论（PERF-METHOD）

本文说明 PdxNext 怎么测交互性能、每个数字是什么口径、哪些结论不能从它推出来。
阈值与基线数值不写在这里——唯一来源是 [`scripts/perf-budgets.json`](../scripts/perf-budgets.json)。

---

## 1. 三层结构

| 层 | 工具 | 作用 | 产物 |
| :--- | :--- | :--- | :--- |
| 采集 | `winapp perf`（Windows App SDK CLI） | 附着到运行中的 app，按 marker 录 ETW | `capture.json`、`trace.etl`、`analysis/*.ndjson` |
| 指标 | `scripts/perf-report.ps1` | 从 `calls.ndjson` / `gc.ndjson` / `capture.json` 自算 | Markdown 表、`PERF_RESULT=`、`.perf.json` |
| 复核 | `scripts/perf-wpa-crosscheck.ps1` → WPA「XAML Frame Analysis」 | 用微软官方表交叉验证自算值 | `WPA_CROSSCHECK=OK/SKIP` |

**为什么指标不直接用 `winapp perf analyze --view summary`**：0.8.0 的该视图有已知 bug，
帧汇总会报「总帧数 = 1」，但同一份 trace 的 `calls.ndjson` 有数万条完整记录。
自算口径从原始 ndjson 出发，避免踩这个 bug，也不再把补救脚本留在 `.scratch/`（不进库、换机失效）。

**为什么还要 WPA 复核**：自算公式（事件配对、窗口裁剪）如果写错，数字会系统性偏移。
WPA 的 XAML Frame Analysis 是微软官方对同一批 ETW 事件的独立实现，两者一致才说明自算可信。

---

## 2. 每类指标的口径

### 2.1 帧（Frame）

- 来源：`calls.ndjson` 中 `family=frames`、`name=Frame`、`status=complete` 的记录。
- `Max Frame`：窗口内最大单帧耗时。
- `p95`：**nearest-rank**，`sorted[ceil(0.95 × n) - 1]`。与 `winapp` 文档一致。
  > 历史脚本 `.scratch/perf/calc-frames.py` 用线性插值，同数据会有个位数毫秒差异；比对旧报告时注意口径。
- `>16.67ms`：超过 60fps 单帧预算的帧数（只作参考，不是门禁）。
- `>100ms`：明显卡顿帧数（只作参考）。

### 2.2 容器实化（GenerateItems）

- 来源：`calls.ndjson` 中 `name=GenerateItems` 的记录（`family=virtualization`）。
- 报 `Max` / `p95` / `count`，**只报数不判死**：成就列表首次大批实化会有偶发尖峰
  （历史单轮 476 ms，p95 仅 8–9 ms），把它当硬门禁会常态化误报。

### 2.3 GC

- 来源：`analysis/gc.ndjson`，分 `kind=collection`（集合耗时）与 `kind=suspension`（挂起）。
- 报最长挂起与最长集合，**只报数不判死**。后台 GC 时长不等于挂起时长。

### 2.4 资源

- 来源：`capture.json` 的 `processResources.samples[]`（约每秒一次）。
- 报工作集 / 私有字节增量、用户+内核 CPU 时间增量。
- 采样最大值不是生命周期峰值；这些计数器不归属到函数或模块。

---

## 3. marker 与窗口

脚本给每个场景打成对 marker（`<名>-start` / `<名>-end`）：

| 场景 | marker |
| :--- | :--- |
| 导航播放集 | `nav-playsets-start` / `nav-playsets-end` |
| 导航模组库 | `nav-modlibrary-start` / `nav-modlibrary-end` |
| 导航存档 | `nav-saves-start` / `nav-saves-end` |
| 导航成就 | `nav-achievements-start` / `nav-achievements-end` |
| 滚动 | `scroll-start` / `scroll-end` |
| MCP | `mcp-*-start` / `mcp-*-end` |
| 自定义 | `custom-start` / `custom-end` |

`perf-report.ps1` 把 `capture.json.markers[]` 的 qpc 换算成毫秒（频率从 `events.ndjson` 前两行实测得出），
再把 `calls.ndjson` 的 `startMs` 裁进窗口。**这是「滚动期间 p95」与「整段录制 p95」的区别所在**：
旧脚本虽然打了 marker 却没用，p95 是整段录制的，混入了切页与空闲帧。

同一份 capture，带窗口与不带窗口算出的 p95 会明显不同——这正是窗口裁剪生效的验证方式。

---

## 4. 已知限制（不要当成 bug 或失败）

1. **attach 模式不含冷启动**：`startupCoverage: attached; startup not recorded`。
   测启动用 `scripts/measure-first-frame.ps1`（读日志里的 `[首帧明细]`，零侵入）。
2. **耗时不等于 CPU 时间**：`Frame` 是 UI 线程阶段，不是呈现帧或 FPS，也不含 GPU。
   `winapp perf` 明确不采 CPU sampling、DXGI presents、DWM。
3. **元素 ID 是 trace 局部的**：不能跨两次录制比 ID，只能比类型与耗时。
4. **同一 capture 目录同时只能有一个 analyze**：并发会撞 `.analysis.lock`。
5. **多实例必须带 `-a <pid>`**：否则 `winapp ui` 报 "Multiple ... windows found"。
6. **UIA 驱动是运行时侵入**：切页/滚动靠 `winapp ui invoke/scroll` 模拟，`click`/`focus` 需前台；
   窗口被全屏应用遮挡会失败。App 自身没有自动化导航入口，这一点无法回避。
7. **跨机器不可比**：历史基线（4K/150%/Win11 26100+）与本机实测可能差一个量级
   （`ModsPage.xbf` 解析 17 ms vs 200 ms）。只做**同机同会话**改前改后对照；
   `perf-budgets.json` 里的历史基线只作目标锚点。

---

## 5. 阈值从哪来

| 指标 | 数值 | 依据 |
| :--- | :--- | :--- |
| 滚动帧 p95 | 33.3 ms | 1000/30，唯一有外部换算的一条（30fps） |
| 一级导航 Max | 500 ms（核心页目标 200 ms） | 历史基线实测值（853.8 / 802.2 / 454.5 / 354.2 ms）反推约一半到三分之一 |
| GenerateItems | 150 ms | 历史基线 403.3 ms 反推 |
| GC 挂起 | 20 ms | 历史实测最长 Gen0 17.7 ms 略放宽 |

500 / 200 / 150 / 20 都**不是外部标准**，是「实测基线 → 目标」的经验值。
之所以选 30fps 而非 60fps（16.7 ms）作为滚动门槛，是因为本项目的目标体感是「滚动不顿」，
而不是 60fps 游戏级流畅；16.67 ms 仍作为「长帧」统计口径保留，用于看分布。

---

## 6. WPA 交叉校验怎么启用

默认状态：**SKIP**。因为 WPA 的「XAML Frame Analysis」表需要 `perf_xaml.dll` 被启用，
而本仓库不改系统文件。手工启用一次即可：

1. 确认装了 Windows ADK 10.1.26100.1+（含 Windows Performance Toolkit）。
2. 关闭所有 WPA 窗口，编辑 WPA 目录的 `perfcore.ini`（通常
   `D:\Windows Kits\10\Windows Performance Toolkit\perfcore.ini`），在 DLL 列表加一行 `perf_xaml.dll`。
3. 重启 WPA，System Activity 底部出现 `Xaml Frame Analysis`。
4. 打开任一 capture 的 `trace.etl` → 该表切到 **All Xaml Info** → **File → Save Profile As…**
   存为 `scripts/perf/xaml-frame-analysis.wpaProfile`。
5. `pwsh -File scripts/perf-wpa-crosscheck.ps1 -CaptureDir <capture>`，输出自算 vs WPA 的 Max/p95 偏差。

官方文档：<https://learn.microsoft.com/windows/apps/develop/performance/winui-perf>

未启用时脚本会打印上述步骤并 `exit 0`，不影响主口径。

---

## 7. 命令速查

```bat
:: 完整构建 + 自检
cmd /c dev.cmd build

:: 导航切页（4 个核心页，逐页出 Max/p95）
cmd /c dev.cmd perf -Scenario Navigation

:: 长列表滚动
pwsh -File scripts/measure-interaction.ps1 -Scenario Scroll -Page Achievements
pwsh -File scripts/measure-interaction.ps1 -Scenario Scroll -Page Mods
pwsh -File scripts/measure-interaction.ps1 -Scenario Scroll -Page ModLibrary
pwsh -File scripts/measure-interaction.ps1 -Scenario Scroll -Page Saves

:: 只重算某份已有 capture（不再录制）
pwsh -File scripts/perf-report.ps1 .scratch/perf/<目录>

:: WPA 复核（未启用 perf_xaml.dll 时 SKIP）
pwsh -File scripts/perf-wpa-crosscheck.ps1 -CaptureDir .scratch/perf/<目录>
```

退出码：`0` 通过、`1` 无 winapp、`2` 参数/文件错误、`3` 无 exe、`4` 未取到 PID、
`5` 录制启动失败、`6` 硬门禁未过（`PERF_RESULT=FAIL`）、`7` 指标不足（`UNKNOWN`）。
