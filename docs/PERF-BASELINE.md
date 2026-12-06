# PdxNext 交互性能基线与帧预算标准（PERF-BASELINE）

本文档定义 PdxNext 的官方交互性能基线、帧预算标准（Frame Budget）与复测规程。
所有触碰 UI 页面（`Views/`）、控件模板（`Controls/`）、列表项（`DataTemplate`）或高频数据流绑定的 PR，均以此文档为验收标准。

---

## 1. 测试基准环境标准

为确保前后对比的严谨可信，基准数据必须在以下标准化硬件/环境口径下采集：

- **分辨率**: 3840 × 2160 (4K 全屏，约 3790 × 2182 有效视口)
- **DPI 缩放**: 150% (典型 4K 笔记本/外接屏设置)
- **操作系统**: Windows 11 26100+
- **构建配置**: Release (`net11.0` / `net10.0`, Windows App SDK 1.6+, WinUI 3)
- **测试工具**: `winapp` 0.8.0+ CLI (`winapp perf` ETW 追踪 + `winapp ui` 自动化驱动)

---

## 2. 官方交互基线与目标预算（2026-11 基准）

> **数值来源**：阈值与基线统一记录在 [`scripts/perf-budgets.json`](../scripts/perf-budgets.json)，
> 本文只做人读说明。测量方法与口径见 [`docs/PERF-METHOD.md`](PERF-METHOD.md)。
>
> **重要前提**：本机实测与下表的历史基线可能差一个量级（见 `PERF-INNERLOOP.md` §6），
> 因此阈值只作目标锚点，验收一律用**同机同会话**的改前 vs 改后对照。

基线数据采集于 commit `23a3058`（标准 4 核心页冷切 + 成就长列表 60s 交互）。

### 2.1 核心页面切页首访帧耗时 (Navigation First Visit)

| 页面路由 | 基线最大帧 (Max Frame) | 核心耗时瓶颈 (Top Hotspot) | 优化目标预算 | 状态 |
| :--- | :--- | :--- | :--- | :--- |
| **播放集 (`navPlaySets`)** | **853.8 ms** | `PlaysetModRowTemplate` 模板解析 178.9 ms + `.xbf` 反序列化 202.5 ms | **≤ 500 ms** (目标 ≤ 200 ms) | 需优化 (P1: 去掉 NumberBox) |
| **存档 (`navSaves`)** | **802.2 ms** | `RenderWalk` 685.1 ms | **≤ 500 ms** (目标 ≤ 300 ms) | 观测 |
| **模组库 (`navModLibrary`)** | **454.5 ms** | 列表实化与图片加载 | **≤ 300 ms** | 达标 |
| **成就 (`navAchievements`)** | **354.2 ms** | 200+ 列表项容器一次性实化 | **≤ 200 ms** | 需优化 (P2: 增量实化) |

### 2.2 列表滚动性能 (Scrolling & Realization)

| 场景 / 指标 | 基线实测数值 | 建议预算阈值 | 说明 |
| :--- | :--- | :--- | :--- |
| **单次容器实化 (`GenerateItems`) 最大** | **403.3 ms** | **≤ 150 ms** | 列表快速划过时严重掉帧的主因 |
| **滚动帧时间 p95 (P95 Frame)** | **82.2 ms** (~12 fps) | **≤ 33.3 ms** (≥ 30 fps) | 滚动体感卡顿的量化根因 |
| **`ItemsStackPanel` 自耗合计** | **1171.9 ms** | **≤ 400 ms** | 容器布局开销 |

### 2.3 导航压栈与内存基线

- **切页压栈**: `Frame.BackStack` 在一级侧栏导航中不得无限堆积（切换 60 次不得堆积 60 个页面实例）。详见 [docs/MEMORY-BASELINE.md](file:///G:/Work/paradox启动器/docs/MEMORY-BASELINE.md)。
- **GC 暂停**: 单个 GC 阻塞的实测值会被报出（门禁阈值见 `perf-budgets.json` 的 `gcSuspensionMaxMs`），
  但它**只报数不判死**——背景 GC 时长不等于 UI 挂起，偶发尖峰不构成回归。

### 2.4 判定口径

- **硬门禁**：一级导航 Max Frame、滚动 p95 Frame。越线即 `PERF_RESULT=FAIL`（退出码 6）。
- **只报数**：`GenerateItems` 与 GC 挂起。输出实测值与是否越线，不影响 `PERF_RESULT`。
- 工具输出 `PERF_RESULT=PASS|FAIL|UNKNOWN`；`UNKNOWN` 表示指标不足，不算通过。

---

## 3. 标准测量规程

每次修改 UI 相关代码后，按以下规程采集对比数据：

```powershell
# 1. 确保已构建最新产物
cmd /c dev.cmd build

# 2. 测量导航切页场景（自动启动干净实例并轮切，逐页出 Max/p95）
cmd /c dev.cmd perf

# 3. 测量长列表滚动场景（以成就页为例）
pwsh -File scripts/measure-interaction.ps1 -Scenario Scroll -Page Achievements
```

输出的 Markdown 表与 `PERF_RESULT=` 行直接贴入 PR 或会话交付报告的「证据」行。
阈值与判定细节见 [`docs/PERF-METHOD.md`](PERF-METHOD.md)。

---

## 4. 常见 UI 性能陷阱与优化指南

1. **绝对禁止在 `DataTemplate` 里放置重度复合控件**：
   - 诸如 `NumberBox`、`NavigationView` 等复合控件内部包含数十个嵌套元素与弹出飞出层，如果放入 200 行列表的项模板，会导致几万个 XAML 元素的解析暴增。
   - **正确做法**：显示态用 `Button` + `TextBlock`，仅在用户点击编辑时动态切换为轻量 `TextBox`（设置 `InputScope="Number"`）。
2. **长列表必须接 `ContainerContentChanging` 分相加载**：
   - Phase 0（同步首帧）：只实化基础文本与占位骨架，确保单帧耗时 < 16ms。
   - Phase 1/2（异步后续帧）：排队实化图标、复杂徽章与长描述。
3. **一级导航必须定期清空 `Frame.BackStack`**：
   - 只有在有明确「返回」按钮的二级详情子页（如工坊详情、Mod 编辑）才压栈；一级侧栏点击时执行 `Frame.BackStack.Clear()`，避免不可逆的内存累积与缓存持有。
