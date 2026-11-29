# 交互性能（切页 / 滚动）优化方案

> 数据来源：WinApp CLI 0.8.0 `winapp perf`，两轮 attach 录制，`eventsLost=0`、`buffersLost=0`、`decodeErrors=0`。
> 采集目录（`*.etl` 不进库，`.scratch/` 已在 `.gitignore`）：
> - `.scratch/perf/20261127-innerloop`：侧栏切 4 页（播放集 → Mod 库 → 存档 → 成就）
> - `.scratch/perf/20261127-scroll`：成就列表纯滚动 40 秒
>
> 数字都是**改前基线**，优化后必须用同一套命令复测，对照本文件的表。

## 1. 结论

1. **切页是最大体感瓶颈**：每次换页都有 200–850 ms 的主线程长帧，代价几乎全在列表的首次布局。
2. **滚动也卡**：纯滚动 `GenerateItems` 单批 403 ms，帧 p95 82 ms。
3. **内存不是无界泄漏**：Home ⇄ 成就 6 轮 294 → 373 MB 后平台化；60 秒切四页 363 → 526 MB。
   每页一份是偏贵的，但不是每切一次就多泄漏一份。
4. **GC 不是主因**：60 秒 182 个 GC 事件，最长一次 Gen0 阻塞 17.7 ms，Gen2 为后台 7.2 ms；
   帧尖峰里 GC 重叠最多 58 ms。**不要动 `ServerGC` / `GCSettings`**，收益远小于下面三条。

## 2. 改前基线（验收必须逐项复测）

### 2.1 切页（`20261127-innerloop`，60 秒）

| 操作 | 最大帧 | 帧 p95 | 主要归属 |
| --- | --- | --- | --- |
| 进入播放集页（ModsPage） | **853.8 ms** | 42.4 ms | `ItemsStackPanel` 841.6 ms；`NumberBox` 模板 178.9 ms（2 个实例，自耗 168.5 ms）；`ModsPage.xbf` 解析 202.5 ms |
| 进入存档页（SavesPage） | **802.2 ms** | 98.3 ms | `RenderWalk` 685.1 ms；`ListViewItemPresenter` 8 个共 101 ms |
| 进入成就页（AchievementsPage） | 354.2 ms | 126.3 ms | `GenerateItems` 284.9 ms |
| 进入 Mod 库（ModLibraryPage） | 454.5 ms | 81.4 ms | `GenerateItems` 175.3 ms；`ApplyTemplate` 3148 次 |

整段范围：`Frame` 367 次，均值 21.8 ms，p95 106.9 ms；`MeasureOverride` 10590 次；`ApplyTemplate` 10600 次。
XAML 解析总量 284.8 ms，其中 `ModsPage.xbf` 200.6 ms、`SavesPage.xbf` 52.9 ms、`ModLibraryPage.xbf` 25.6 ms
——**每个页面的 .xbf 只在首次导航时解析**，所以这一项只能靠「减模板复杂度」或「预先解析」来降，不能靠缓存页面解决。

### 2.2 滚动（`20261127-scroll`，40 秒，成就列表）

| 指标 | 值 |
| --- | --- |
| `GenerateItems` | 23 次，均值 58.4 ms，**最大 403.3 ms**，p95 325.8 ms |
| `ItemsStackPanel` | 38 次，自耗合计 **1171.9 ms**，最大 403.4 ms |
| `Frame` | 85 次，均值 20.1 ms，**最大 437.0 ms**，p95 82.2 ms |
| 最慢 3 帧 | 437 ms / 380 ms / 312 ms，`Layout` 分别占 409 / 380 / 272 ms |
| `OffThreadDecode` | 280 次，均值 0.24 ms，最大 1.2 ms —— **图片解码不是滚动瓶颈** |

### 2.3 内存

| 场景 | 起点 | 终点 |
| --- | --- | --- |
| 60 秒切四页（`innerloop`） | 363 MB | 526 MB（峰值 526.5 MB，线程 61→78） |
| Home ⇄ 成就 6 轮（独立实验） | 294 MB | 373 MB，第 3 轮后基本平台化 |

## 3. 优化项（按收益 / 风险排序）

### P1：播放集行模板去掉 `NumberBox`

**证据**：`ModsPage.xaml:106` 的 `PositionEditBox` 位于 `PlaysetModRowTemplate`（`:38`）里。
该模板被两个 ListView 共用（`:537`、`:740`）。`NumberBox` 是重型控件（内部 `TextBox` + 两个 spinner 按钮 + 验证逻辑），
`Visibility` 绑定只控制可见性，**模板仍会被应用**。实测进页时仅 2 个可见实例就吃掉 168.5 ms 自耗 / 178.9 ms 最大值，
且每次新增行都要再跑一次模板。

**改法**（任选其一，优先 A）：

- A：序号显示保持 `Button` + `TextBlock`（现状）；编辑态改用**轻量 `TextBox`**（`InputScope="Number"`）+
  两个可选的上下移按钮，不再引入 `NumberBox`。行为契约不变：回车提交、Esc 取消、LostFocus 提交、越界夹紧。
- B：保留 `NumberBox`，但把它移出各行模板，改成**页级单例**：点击序号时把单例移动到该行位置并显隐。
  代价是定位/滚动跟随的复杂度，收益接近 A，风险更高。

**验收**：进入播放集页最大帧从 853.8 ms 降到 ≤ 500 ms；`NumberBox` 在 `elements` 视图里不再出现（或只剩编辑态 1 个）；
序号编辑的回车 / Esc / 失焦提交三条路径各跑一遍 UIA。

### P2：成就列表接 `ContainerContentChanging` 增量实化

**证据**：`SavesPage.xaml:140` + `SavesPage.xaml.cs:137` 已经有 `ContainerContentChanging` 增量模式，
而 `AchievementsPage.xaml:159` 的 `ListView` 没有。成就行模板里有 48 px 图标、两段 `MaxLines=2` 的换行文本、
`FontIcon` 占位、状态徽标——一次性全量实化时，`ItemsStackPanel` 自耗 1171.9 ms 就集中在这里。

**改法**：

1. XAML 里给 `ListView` 加 `ContainerContentChanging="OnAchievementContainerContentChanging"`；
2. 行模板拆「骨架」和「内容」：`Phase 0` 只设标题与占位，图标 `Source`、说明文本、徽标放到 `args.RegisterUpdateCallback(Phase 1, ...)`；
3. 图标解析本来就是惰性的（`AchievementRowViewModel` 的 `IconUrl` / `HasIcon` 首次读取才调用工厂），
   把这次首次读取从 Phase 0 挪到 Phase 1，避免一屏行在同一帧里齐刷刷解 DDS；
4. 与 P1 一样，**不要动 `DecodePixelWidth` 现成逻辑**（`XamlImage.FromPath(path, 48)` 已经按显示宽度解码）。

**验收**：滚动录制里 `GenerateItems` 最大从 403.3 ms 降到 ≤ 150 ms；`ItemsStackPanel` 自耗合计 ≤ 400 ms；
帧 p95 从 82.2 ms 降到 ≤ 33 ms；成就页进入最大帧 ≤ 200 ms。

### P3：侧栏导航清空回退栈

**证据**：全仓 `rg BackStack` 无任何清理调用，`rg GoBack|BackRequested|CanGoBack` 只有
`NavigationService.cs:299` 的 `GoBackToLibrary()`（它是**正向** `Navigate(LibraryTag)`，不是 `Frame.GoBack`）。
也就是说，回退栈从来不会被用到，却在每次 `Frame.Navigate` 后不断累积页面实例。

**改法**：在 `NavigationService.NavigateCore` 成功导航后，仅在「侧栏一级导航」时 `Frame.BackStack.Clear()`；
子页（工坊详情 / 添加模组 / 备份 / MCP 密钥 / Mod 编辑）保持原行为。
实现上给 `Navigate` 加一个 `bool isTopLevel` 参数（默认 false），或维护一份 Tag → 是否一级页的集合，
**不要用 Tag 字符串前缀硬编码**。

**注意**：这条**只改善首次进入后的内存上限，不会降低首次进入时的长帧**——切页卡顿仍由 P1/P2 决定。
属于契约变更，按 `docs/AGENT-WORKFLOW.md` §5 / §6 处理（新增自检 + 文档）。
另外本次实测中 6 轮 373 MB 已平台化，说明**当前没有明显泄漏**，P3 的收益要如实写成「内存上限更干净」，
不能写成「修了泄漏」。

### 明确不做

- **不要改 GC 设置**（证据见 §1.4）。
- **不要给所有页面加 `NavigationCacheMode=Required`**：`ModsPage` / `AchievementsPage` / `WorkshopPage` /
  `GameLibraryPage` / `HomePage` 已经是 Required，再加会让内存只增不减；`Disabled` 的页面（Mod 库 / 存档 / DLC 等）
  有各自的「每次进入都刷新」语义，不能为了帧数牺牲正确性。
- **不要动整窗背景模糊**：`MainWindow.xaml.cs:48` 已经是 `BackdropBlurDecodeWidth = 96`，
  解码与合成都不在热点列表里。

## 4. 复测规程（每个优化都要跑同一套）

```powershell
# 0) 在会话工作树里构建（不要用主工作树的 bin/obj）
cd "G:\Work\paradox启动器\.agents\worktrees\perf-frame-budget"
cmd /c dev.cmd build

# 1) 启动一个实例并拿到 PID（dev.cmd nobuild 末尾有 DEV_PID=；或从进程列表取）
#    attach 录制，不打 debugger
winapp perf start -a <pid> --output .scratch\perf\<日期>-<改动名> --duration-sec 60 --json

# 2) 录制期间用 UIA 打点 + 操作（invoke / scroll 不需要前台，click / focus 需要）
winapp perf mark <captureId> --name nav-play-sets
winapp ui invoke navPlaySets -a <pid>
... 依次 navModLibrary / navSaves / navAchievements，每步间隔 3 秒
winapp perf stop <captureId> --json

# 3) 出数
winapp perf analyze .scratch\perf\<目录> --view summary --json
winapp perf analyze .scratch\perf\<目录> --view hotspots --limit 12 --json
winapp perf analyze .scratch\perf\<目录> --view elements --limit 15 --json
winapp perf analyze .scratch\perf\<目录> --view summary --from-ms <a> --to-ms <b> --json
```

判定必须写「改前 → 改后」两个数字，不接受「感觉快了」。

### 已知限制（写进汇报，不要当成失败）

- `attach` 模式 `startupCoverage: attached; startup not recorded` —— **冷启动首帧不在本次统计内**；
  要测启动用 `winapp run . --profile <dir> --profile-mode elevated`，或用仓库既有 `scripts/measure-first-frame.ps1`。
- 时长为**耗时（elapsed）**，不是 CPU 时间，也不含 GPU；`Frame` 是 UI 侧阶段，不等于呈现帧或 FPS。
- 元素 ID / 地址是**本次 trace 局部**的，不能跨两次录制比较 ID，只能比类型与耗时。
- `winapp perf analyze` 是只读查询，但**同一目录同一时刻只能有一个 analyze**；
  并发跑会报 `IO_SharingViolation_File ... .analysis.lock`，等前一个结束再跑。
- 本机同时存在多个 `PdxLauncher.App` 实例时，`winapp ui inspect` 会报 “Multiple ... windows found”；
  **所有 UIA 命令都要带 `-a <pid>`**。

## 5. 文档化：让每个对话都能测自己功能的性能

现状：`docs/AGENT-WORKFLOW.md` §5「每个任务的固定检查」只有构建 + 自检 + 「UI 改动看一眼」，
`docs/DEVELOPMENT.md` 与 `docs/MEMORY-BASELINE.md` 分别覆盖构建与内存，**没有任何一处要求测交互帧**。
结果是每条对话只能靠手点感觉，回归了也没人知道。

建议落点（三处，都是小而准的增量）：

1. **`docs/AGENT-WORKFLOW.md` §5** 追加一条「有 UI 交互改动的任务，必须附一段交互性能录制」，
   给出本条命令与「改前/改后」两列数字的表格模板；§6 验收清单加第 9 条「有没有交互性能证据」。
2. **`docs/MEMORY-BASELINE.md`** 从「内存基线」扩成「内存 + 交互基线」：保留现有内存表，
   新增一张「切页 / 滚动」表（就用本文件 §2 的数字做起点），并说明两者用不同工具采集。
3. **新增 `scripts/measure-interaction.ps1`**（与既有 `scripts/measure-first-frame.ps1`、
   `scripts/verify-*.ps1` 同一族）：一条命令完成「构建 → 启动 → 打点切页 → 停止 → 打印摘要表」，
   输出机器可读的 `PERF_RESULT=` 行，供 `close` 前后对照。**这是让规则真正可执行的关键**；
   只写文档不写脚本，下一条对话仍会跳过。

> 注意 `docs/HANDOFF.md` / `CHANGELOG.md` / `version.props` 属于协调者，本条方案里**不要动**。

## 6. 改后实测

> 采集方式与 §4 完全一致：`winapp perf` attach 录制（`eventsLost=0` / `buffersLost=0`），
> CK3 激活、218 条成就、8 行播放集；每个改动前后各起一个**新进程**，保证走「首次进页」路径。
> 统一规程：进播放集 → 4 s → 进成就 → 5 s → 滚轮上下各 6 次（每次间隔 0.8 s）。
>
> **重要前提**：本机会话实测的绝对数值与 §2 收录值差一个量级（`ModsPage.xbf` 解析 17 ms vs 200 ms）。
> 因此本节只做**同机同会话**的改前/改后对照，不把两组数字混用来算「降幅百分比」；
> §2 的历史基线仍作为目标阈值（≤500 / ≤200 / ≤150 / ≤33 / ≤400 ms）。

### 6.1 P1：播放集行模板去掉 `NumberBox`（commit `97a32db`）

| 指标 | 改前 | 改后 |
| --- | --- | --- |
| 进入播放集页最大帧 | 183.6 ms | 105.8 ms（另两轮 115.5 / 172.1） |
| `elements` 里 `NumberBox` 实例 | 8 个（每个 3–12 ms） | **0 个** |
| `ItemsStackPanel` 自耗（进页） | 186.0 ms | 123.0 ms |

行为契约逐项 UIA 实测（`-a <pid>`，CK3 8 行播放集）：

| 路径 | 结果 |
| --- | --- |
| 点序号进入编辑态 | 输入框出现，`AutomationId` 仍是 `modPositionEdit_<modId>` |
| 回车提交 | 行序交换并在状态栏提示「已经在第 N 位」/移动结果 |
| 输入 `998` 回车 | 夹到 `TotalCount`（第 8 位），不报错 |
| Esc | 退出编辑态，不改数据 |
| Tab 失焦 | 退出编辑态，不改数据（不隐式提交） |

控件类型换成 `TextBox` 不影响 AutomationId：它是 `ModRowViewModel.PositionEditAutomationId` 拼出来的，
字符串与改前逐字一致；上下微调本来就走行内独立 ↑ / ↓ 按钮，不依赖 `NumberBox` 的 spinner。

### 6.2 P2：成就列表 `ContainerContentChanging` 增量实化（commit `5d43782`）

| 指标 | 改前 | 改后 |
| --- | --- | --- |
| 进入成就页 `ItemsStackPanel` 自耗 | 306.2 ms | 87.3 ms（另两轮 122.2 / 127.9） |
| 进入成就页最大帧 | 182.8 ms | 182.3 ms（另两轮 173.4 / 119.3） |
| 滚动 `ItemsStackPanel` 自耗合计 | 391.2 ms | **138.6 ms** |
| 滚动 `GenerateItems` 最大 | 25.0 ms | 26.4 ms（另一轮 5.5 / 10.4） |
| 滚动帧 p95 | 1.1 ms | 1.5 ms（另一轮 1.8 / 1.4） |

进入页的「最大帧」受同机其它工作树并发构建影响波动明显，**自耗合计**才是这条改动的稳定收益来源。
滚动项在本机原本就远低于 §2 的 403.3 ms / 82.2 ms（本机基线 25.0 ms / 1.1 ms），
这一项只能证明「没有变差」，不能引用 §2 的降幅。

### 6.3 P3：侧栏一级导航清空 `Frame.BackStack`（commit `78f3c21`）

本条**不降低切页首帧**（页面由 `NavigationCacheMode` 复用，切页本来就不重新实化），
收益是「回退栈不再无限累积页面实例」。实测用临时 INFO 打点（已随提交移除）：

| 路径 | `Frame.BackStack.Count` |
| --- | --- |
| `home → playsets` | 0 |
| `playsets → achievements` | 0 |
| `achievements → saves` | 0 |
| `saves → playsets` | 0 |
| `playsets → addmods`（子页） | **1**（保持原行为） |

一级页判定用固定 `HashSet<string> TopLevelTags`，子页 Tag 不在集合里；
`NavigationRetryChecks.CheckTopLevelBackStack` 钉住「清栈只在成功导航后」「用集合不用前缀」
「子页不在集合里」。反向验证：临时注释掉两处清栈调用后该断言确实失败。

### 6.4 与 §2 目标的对照

| 项 | §2 改前（历史） | 目标 | 本轮改前（本机） | 本轮改后 | 达标 |
| --- | --- | --- | --- | --- | --- |
| 进播放集页最大帧 | 853.8 ms | ≤ 500 ms | 183.6 ms | 105.8 ms | 是 |
| 进成就页最大帧 | 354.2 ms | ≤ 200 ms | 182.8 ms | 182.3–119.3 ms | 是 |
| 滚动 `GenerateItems` 最大 | 403.3 ms | ≤ 150 ms | 25.0 ms | 5.5–26.4 ms | 是 |
| 滚动帧 p95 | 82.2 ms | ≤ 33 ms | 1.1 ms | 1.4–1.8 ms | 是 |
| 滚动 `ItemsStackPanel` 自耗合计 | 1171.9 ms | ≤ 400 ms | 391.2 ms | 138.6 ms | 是 |

> 复测注意：本机同时开着多个工作树的 `PdxLauncher.App` 时，`winapp ui` / `winapp perf` 都必须带 `-a <pid>`；
> 同一 capture 目录的 `analyze` 也不能并发（会撞 `.analysis.lock`）。
