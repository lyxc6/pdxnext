# Agent 入口（PdxNext）

本文件给下个对话 / 自动化 agent 用：先照这里开工，细节再读 `docs/AGENT-WORKFLOW.md`。
仓库根：`G:\Work\paradox启动器`；活跃版本分支记在仓库根 `integration-branch`（多行清单，每行一个
`ver/x.y.z`；已发布分支冻结并从清单移除）。
默认用中文汇报。

## 1. 对话生命周期：一个对话一个分支

### 1.1 开工

1. 读 `docs/HANDOFF.md` 顶部「一句话现状」与最近 3 个 `## 0.NN` 小节，再动代码。
2. `git status` 看清当前分支和未提交改动。
3. 开本对话的分支：

   ```bat
   pwsh -File scripts/session.ps1 open <slug>
   ```

   `slug` 用英文 kebab-case，例如 `fix-dlc-artwork`、`docs-session-rules`。
   没有 `pwsh` 时用 `powershell -File`，参数相同。

   `open` 会校验**基线**是 `integration-branch` 清单里的某个活跃版本分支（通常形如
   `ver/x.y.z`）；不在就先 `git switch <活跃分支>`。清单为空、或基线是 `main` / 已冻结分支时脚本
   会直接拒绝；`-Force` 只用于引导、发版或从 tag 起紧急修复，并在汇报里写明原因。

   **同一台机器上有别的对话在写代码时不用等它**，另开一棵工作树即可：

   ```bat
   pwsh -File scripts/session.ps1 open <slug> -Worktree
   ```

   它会建 `.agents\worktrees\<slug>` 并打印 `SESSION_WORKTREE=`；之后本对话的 `dev.cmd` / `dev.cmd build`
   都在那个目录里跑（各自的 `bin\`、`obj\` 互不影响）。合并仍是串行的：同一时刻只跑一个 `close`。

- 分支名 `sess/YYYYMMDD-<slug>`，基线是**活跃版本分支**（当前分支，`-Worktree` 时是当前 sess 分支的
  `pdxBase`，或 `-From` 指定的分支）。
- 工作区有未提交改动时 `open` **直接拒绝**（退出 3）：那是别人的半成品，自动扫进 `wip` 提交后很难拆。
  先提交、改用 `-Worktree`，或确认要带走时加 `-CarryDirty`（会提交成 `wip(session): ...` 基线，
  只是检查点，不是交付内容）。
- 本对话的所有提交都留在 sess 分支；**不往起始分支写任何东西**。
- 子 agent / subagent **不要自己建分支或切分支**。并行写任务用 worktree（`docs/AGENT-WORKFLOW.md` §4），
  但基线是本对话的 sess 分支，合回也是 sess 分支。
- 提交信息：`type(scope): 中文摘要`（`feat` / `fix` / `perf` / `test` / `docs` / `chore`），正文写根因与行为变化。

### 1.2 收尾

1. 验收：`cmd /c dev.cmd build`，判定 0 警告 0 错误且输出 `失败: 0`（见 §2）。纯 `*.md` 改动可跳过。
2. 合回并清理：

   ```bat
   pwsh -File scripts/session.ps1 close -Message "中文说明"
   ```

   脚本做四件事：校验基线仍是活跃版本分支 → 在**检出该基线的那棵工作树**里 `git merge --no-ff` →
   删除 sess 分支。并行对话时那棵树通常就是主工作树，所以不必等别的对话先收尾；它自己有未提交改动时
   `close` 会硬失败（退出 6，指名路径）——先把那边的改动提交到它自己的对话分支。
   基线已冻结或不在 `integration-branch` 清单里时，`close` 会硬失败（不再只警告），
   提示用 `-Into <活跃分支>` 重定向，或从活跃分支重开对话。
   纯 `*.md` 改动自动跳过构建；`-SkipVerify` 可强制跳过。合并冲突时脚本会中止合并并保留 sess 分支，
   先 `git merge <目标分支>` 解决冲突、提交，再重跑 `close`。
   用 `-Worktree` 开的对话收尾后，链接树会 detach（不再占着基线分支），按提示
   `git worktree remove <路径>` 清理即可。
3. 汇报四行：**做了什么 / 证据（`dev.cmd build` 输出 + 实测）/ 没做什么及原因 / 下一步建议**，
   并写明本对话分支去向：`sess/… → 已合回 <分支>（commit）`。

**没做完就不要 `close`**：分支留着，在汇报里写清停在哪、下个对话从哪接。

### 1.3 发版后：冻结旧分支，再开新版本分支

- **发布即冻结**：版本分支合进 `main` 并打 tag 后，从 `integration-branch` 移除；之后不再接受任何
  提交。分支引用保留作为历史，不删除、不 force push、不改写已推送历史。
- **补丁版**（如 1.3.1）：从 `main`（最新发布点）开 `ver/1.3.1`，登记、推送，在该分支修 bug，
  再走同一套发版流程。
- **新版本**（如 1.4.0）：从 `main` 开 `ver/1.4.0`，`CHANGELOG.md` 补 `## [Unreleased]`；
  `version.props` 保持最近一次已发布版本，发版时才 bump。
- **多分支并存**：补丁分支和新版本分支可以同时活跃；`integration-branch` 每行一个 `ver/x.y.z`，
  会话只从清单里的分支开。冻结分支绝不再作为任何会话的基线。
- 发版顺序见 `docs/VERSIONING.md` §4；冻结、登记与向其它活跃分支传播见 §5/§5.1。
  不要把版本分支名写死在其它文档或脚本里。
- 发版前先 `pwsh -File scripts/session.ps1 list`，确认没有未收尾的 `sess/*` 分支。

## 2. 常用命令

在仓库根用 `cmd /c` 执行：

| 目的 | 命令 | 说明 |
| --- | --- | --- |
| 验收 | `dev.cmd build` | 结束旧实例 → Release 构建（`-m:1`）→ 自检，不启动 |
| 性能 | `dev.cmd perf` | 运行交互性能基准（切页/滚动），自动采集 ETW 帧耗时与热点 |
| 跑起来 | `dev.cmd` | 结束旧实例 → 构建 + 自检 → 启动，并确认进程存活 |
| 看实时日志 | `dev.cmd logs` | 同 `dev.cmd`，启动后在本终端跟随 `data\logs\pdxnext.log`；Ctrl+C 只停跟随，程序继续跑 |
| 免编译跑 | `dev.cmd nobuild` | 不构建，直接结束旧实例并启动已有产物；加 `logs` 也跟随日志 |
| 看状态 | `status.cmd nopause` | 分支、未提交改动、运行态、构建时间（只读） |

- `dev.cmd` 末尾固定输出 `DEV_RESULT=` / `DEV_EXE=` / `DEV_DATA=` / `DEV_LOG=` / `DEV_PID=` 等行，直接 grep 判断。
- 退出码：`0` 通过、`1` 构建失败、`2` 自检失败、`3` 没有可执行文件、`4` 启动后退出。
- `dev.cmd` 会**结束正在运行的 `PdxLauncher.App.exe`**（运行中的 exe 会锁 `PdxLauncher.Core.dll`）。
  同一工作树同一时刻只允许一个 `dev.cmd` / `dotnet build`。
- `dev.cmd logs` / `dev.cmd nobuild logs` 会一直阻塞到 Ctrl+C（或关掉终端）；自动化验收仍用
  `dev.cmd build`，不要用 `logs`。
- 如果 `dev.cmd build` 只挂在真机数据检查上（例如本机没装某个游戏 / 缺 `dlc_metadata`），
  可以先用 `dev.cmd nobuild` 或 `dev.cmd nobuild logs` 看界面；但这不算验收通过，汇报里要写明「自检未过」的原因。

## 3. 仓库事实

- WinUI 3（Windows App SDK）+ .NET 11，自包含 x64；**不是** WPF。
- Release 产物：`src\PdxLauncher.App\bin\x64\Release\net11.0-windows10.0.26100.0\win-x64\PdxLauncher.App.exe`
- 数据目录：`<exe 目录>\data`；日志：`<exe 目录>\data\logs\pdxnext.log`
- 构建必须 `-m:1`，否则 App 项目会 0 错 0 警告地静默失败。

## 4. 硬约束

1. 顶层 `.cmd` 纯 ASCII；中文只放 `scripts\messages.txt`（由 `scripts\msg.cmd` 打印）和
   `Strings\{zh-CN,en-US}\Resources.resw`。
2. `Padding` / `Margin` / `Spacing` / `CornerRadius` 用 4 的倍数，圆角只用 0/4/8。
3. 不写用户已安装目录：`D:\app\PdxNext`、`%LOCALAPPDATA%\Programs\PdxNext`、`Program Files` 下的 PdxNext。
4. 不改 `version.props` / `CHANGELOG.md` / `docs/HANDOFF.md`（协调者专属）。
5. 不提交 `bin/`、`obj/`、`.scratch/`、`data/`。
6. 文案改动两种语言的 `.resw` 必须同时补齐（编译期生成器校验键集与占位符）。
7. 不 `git push`、不 force push、不改写已推送历史（除非用户明确要求）。
8. **交互性能红线（Frame Budget）**：
   - 虚拟化长列表（ListView/GridView）的 `DataTemplate` 内禁止嵌套重量级复合控件（如 `NumberBox`、未虚拟化的嵌套列表等），一律使用轻量原生控件（如 `Button`+`TextBlock`、按需激活的轻量 `TextBox`）或采用分相渲染加载（`ContainerContentChanging` Phase 0/1）。
   - 任何触碰 UI 页面、控件模板、渲染逻辑或高频数据流绑定的改动，一级导航单帧耗时预算严守 ≤ 500 ms（核心页目标 ≤ 200 ms），长列表滚动帧时间 p95 严守 ≤ 33 ms，`GenerateItems` 单次耗时 ≤ 150 ms。
   - 阈值的唯一来源是 `scripts/perf-budgets.json`（文档只引用它，不要再各自抄数字）。
     其中 Max Frame 与滚动 p95 是**硬门禁**；`GenerateItems` 与 GC 只报数标线，不判失败。

## 5. 交付格式

每轮结束给四行：**做了什么 / 证据（`dev.cmd build` 输出 + 实测）/ 没做什么及原因 / 下一步建议**。
**若改动涉及 UI 页面、控件模板、导航路由或高频数据绑定**，证据中**必须附带性能实测数据表**（使用 `dev.cmd perf` 或 `scripts/measure-interaction.ps1` 跑出的改前 vs 改后对照，包含 Max Frame、p95、GenerateItems 等指标），严禁仅以「界面正常打开」作为通过证据。
证据必须带上工具输出的 `PERF_RESULT=`（`PASS` / `FAIL` / `UNKNOWN`）与逐场景表；`FAIL` 时退出码为 6，不得合入。

## 6. 深入

- `docs/AGENT-WORKFLOW.md`：角色、分支、派活模板、并发隔离、验收清单、§10 本地开发入口
- `docs/PERF-METHOD.md`：交互性能测量方法论（三层口径、p95 与 marker 规则、已知限制）
- `docs/DEVELOPMENT.md`：构建、目录结构、自检、数据隔离、排错
- `docs/VERSIONING.md`：版本号、发版流程、分支与热修
- `docs/HANDOFF.md`：逐轮交接记录
