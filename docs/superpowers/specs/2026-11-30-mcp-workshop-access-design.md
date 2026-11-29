# MCP 创意工坊访问与缓存设计（2026-11-30）

## 1. 背景与目标

当前 MCP 是独立 stdio 服务，只引用 Core，不加载 WinUI/Steam。它已有密钥能力、工具白名单、变更计划和 App 审批机制，但没有工坊工具。本设计让 AI 能以**显式 `gameId`** 查询公开创意工坊内容，并在用户逐项确认后新增/取消订阅。

目标边界：

- 支持 AI 查询与总结：搜索、详情、评论、当前账号订阅状态。
- 支持订阅管理：仅新增订阅、取消订阅。
- 不做：发布/更新工坊条目、下载/更新、本地启用/禁用、跨游戏自动推断、翻译工具。
- 所有 MCP 工坊工具都要求显式 `gameId`，不读取“当前游戏”。
- 通过 MCP 获取的图片不下载、不落盘；只返回经过安全过滤的 http(s) URL 与替代文字。

版本分支：`ver/1.4.7`。本对话分支：`sess/20261130-mcp-workshop-access`。

## 2. 架构决策

采用混合式架构：

1. **公开内容查询**：MCP 进程内装配 Core 的匿名 `SteamWorkshopClient`，使用 `HttpFetcher`、`RequestThrottle`、`RequestCoalescer` 和专用文字缓存；不加载 Steamworks DLL。
2. **账号订阅状态与写操作**：通过短命 `PdxLauncher.App.exe --steam-host` 子进程访问 Steamworks。MCP 进程绝不 `SteamAPI_Init`，避免被 Steam 误登记为游戏进程。
3. **订阅写操作**：MCP 只创建持久化变更计划；App 在变更计划页重新读取实时状态、展示完整操作摘要、由用户确认后执行。客户端确认弹窗不作为唯一安全边界。

公开详情的 Steam Web 请求同时走详情接口与物品页接口；解析后合成纯文字投影，原始 HTML 不进入 MCP 缓存。

## 3. 工具契约

### 3.1 `workshop_search`

- 能力：`workshop.read`。
- 必填：`gameId`。
- 可选：`query`、`sort`、`category`、`tags`、`page`、`pageSize`（最大 50）、`refresh`（默认 false）。
- 返回：条目 id、标题、短描述、作者、标签、统计、封面链接元数据、来源、抓取时间、`stale`、`truncated`、下一页游标。
- 搜索词仅在规范化缓存键中参与哈希，不写明文。

### 3.2 `workshop_get_item`

- 能力：`workshop.read`。
- 必填：`gameId`、`itemId`（正整数字符串）。
- 返回：标题、作者、标签、统计、描述纯文本、安全的图片链接元数据、合集子项 id、来源、抓取时间、`stale`、`truncated`。
- Steam `EResult 9` 返回统一错误 `WORKSHOP_NOT_FOUND_OR_PRIVATE`，文案说明“匿名不可访问，可能私有或不存在”，不断言不存在。

### 3.3 `workshop_get_comments`

- 能力：`workshop.read`。
- 必填：`gameId`、`itemId`。
- 可选：`cursor`、`limit`（最大 50）。
- 返回：评论纯文本、作者显示名、时间、安全链接元数据、下一页游标、来源、抓取时间、`stale`、`truncated`。
- 首屏评论沿用物品页解析结果；后续页使用评论接口。

### 3.4 `workshop_get_subscription`

- 能力：`workshop.account.read`。
- 前置：App 设置里的工坊状态读取开关必须开启；MCP 读取该开关，关闭时返回 `WORKSHOP_ACCOUNT_UNKNOWN`。
- 必填：`gameId`、`itemId`。
- 返回：`subscribed | notSubscribed | unknown`、安装/下载状态摘要（若原生层可靠提供）、`observedAt`、`expectedHash`。
- 每次调用访问短命 Steam 宿主；宿主 exe 路径由 MCP 自身所在目录推导，不接受 AI 传入。MCP 进程绝不加载 Steamworks DLL。
- 原生 `raw == 0` 必须返回 `unknown`，不能解释成未订阅。
- 错误/超时不返回旧订阅状态作为事实；只能返回状态未知和原因码。
- `expectedHash = SHA256("mcp-workshop-state-v1\n" + 小写 gameId + "\n" + itemId + "\n" + state)`，只用于并发一致性校验，不含时间戳、不是安全令牌；`unknown` 时不生成哈希。

### 3.5 扩展 `create_change_plan`

- 能力：`workshop.plan`。
- 新增域：`workshop`。
- 允许操作：`subscribe_item`、`unsubscribe_item`。
- `gameId` 必填；`targetId` 是条目 id；`expectedHash` 来自最近一次 `workshop_get_subscription`。
- `patch` 首期为空对象；不把 AI 提供的标题当作权威展示值。App 从 MCP 工坊文字缓存表读取条目标题，缓存缺失时才显示 `gameId:itemId`。
- 返回现有 `{ status: "awaiting_ui_approval", planId, hint }` 形状。
- `subscribe_item` 要求实时状态为 `notSubscribed`，`unsubscribe_item` 要求实时状态为 `subscribed`；已是目标状态时拒绝空操作。

## 4. 数据流与缓存

### 4.1 公开查询

```text
MCP 工具
  → 参数校验与 gameId → appId 解析（仅已知游戏表）
  → 查 MCP 专用文字缓存
  → [未命中或过期] HttpFetcher（共享代理、白名单、限流、在途去重）
  → Steam 公开接口 / 物品页
  → 解析器 → 清洗后的文字投影
  → 写回缓存 → 返回结构化结果
```

MCP 进程自行装配 `AppSettingsStore`、`ProxyResolver`、`RequestThrottle`、`HttpFetcher`、`SteamWorkshopClient` 和 SQLite 缓存，不引用 App 的 `AppServices` 静态服务定位器。

### 4.2 缓存表与容量

在 `pdxnext.sqlite` 新增 MCP 专用表，不复用 App 的 `workshop_items` / `workshop_pages` / `workshop_covers`。建表通过现有幂等迁移入口，避免旧库升级失败；BOM/UTF-8 与 SQLite busy timeout 沿用现有约定。

| 表 | 键 | 新鲜 TTL | 过期保留 | 容量 |
| --- | --- | ---: | ---: | ---: |
| `mcp_workshop_search_cache` | 规范化查询哈希（含 gameId/appId、筛选、排序、页） | 15 分钟 | 2 小时 | 40 页 |
| `mcp_workshop_item_cache` | `gameId:itemId` | 7 天 | 30 天 | 2000 条，每条正文最多 16 KiB |
| `mcp_workshop_comments_cache` | `gameId:itemId:cursor:limit` | 1 小时 | 24 小时 | 500 页，每条评论最多 2 KiB |

缓存值只含：纯文字、安全 http(s) 链接、图片 URL 与 alt、结构化元数据。禁止写原始 HTML、base64 图片、Cookie、Steam 令牌、账号信息、任意本地路径。搜索词以哈希形式进键，查询文本本身不落缓存明文。

失败降级：

- 远端成功：覆盖缓存并写 `fetchedUtc`。
- 远端失败且有未超过“过期保留”的旧缓存：返回旧内容并标 `stale=true`。
- 远端失败且无可用旧缓存：返回结构化错误，不编造数据。
- `refresh=true` 绕过新鲜缓存，但仍允许上述失败降级，并在结果里明确 `stale=true`。

### 4.3 跨进程限流

App 的 `RequestThrottle` 和 `RequestCoalescer` 都是进程内状态；MCP 与 App 同时访问会形成两套预算。首期加一层**共享冷却状态**：

- 在 SQLite 新增 `mcp_steam_request_cooldown` 表，按主机记录 `cooldown_until_utc` 与 `updated_utc`。
- MCP 的工坊请求在现有 `RequestThrottle` 之外先检查共享冷却；`429` 或带 `Retry-After` 的 `503` 同时更新共享记录。
- App 的工坊请求路径也读同一记录，避免 MCP 触发限流后 App 继续请求。
- 在途去重仍是各进程内 `RequestCoalescer`，不宣称跨进程单飞；因此 MCP 的 Steam 主机并发预算取更保守值。

### 4.4 图片规则

- 解析 HTML/BBCode 时提取图片 URL、alt、width/height（若有）作为元数据。
- 只保留 `http`/`https`；拒绝 `data:`、`file:`、自定义协议、带用户信息的 URL 和无法解析的相对 URL。
- MCP 不下载图片、不写图片文件、不返回图片字节；用户回到 App 时由现有 `WorkshopImageCache` 按需下载。
- 正文链接同样只保留 http(s)，避免把 `ShellLauncher` 的协议校验缺口暴露给 AI。

## 5. 权限、确认与写操作

### 5.1 能力目录

新增三个能力：

- `workshop.read`
- `workshop.account.read`
- `workshop.plan`

`workshop.plan` 与播放集/设置计划一样，只允许通过 `create_change_plan` 创建计划；不映射到任何直接写工具。旧能力别名表不把旧权限自动映射到这些新能力。

### 5.2 审批流程

```text
AI 调 workshop_get_subscription → 得到状态和 expectedHash
AI 调 create_change_plan(workshop, subscribe_item|unsubscribe_item)
MCP 创建 AwaitingApproval 计划
App 变更计划页轮询/刷新可见该计划
App 重新读取真实订阅状态并计算 expectedHash
App 展示 gameId、条目权威标题、当前状态、将执行操作、时间、来源
用户逐项确认
App 将计划对象本身转成 Approved(actor=app) 后调用执行器
执行器再校验状态、批准人、操作白名单、有效期和 expectedHash
短命 Steam 宿主执行订阅/退订
成功后标记 Applied，失败标记 Failed，并让账号状态失效
```

如果 App 重读得到 `unknown`，或当前状态与 `expectedHash` 不符，则拒绝执行并把计划标为 `Failed`，提示 AI 重新读取状态后再创建计划。

### 5.3 必须同时修复的既有缺陷

1. `McpCapabilityCatalog.Normalize` 对空能力返回 `All`，会把“空选择”升级成全部权限；改为返回空列表，并禁止空能力密钥创建/保存。
2. App 审批时先改库状态、却把旧对象传给执行器，导致执行器看到的仍是 `AwaitingApproval`；审批后必须用 `with (Status = Approved, ApprovedBy = "app")` 构造的新对象执行。
3. `mcp_describe_capabilities` 没有能力映射，带密钥时不可见、兼容模式可见但不可调用；把它作为“无业务风险的元工具”对所有通过认证的密钥（含兼容模式）开放，并展示新增能力。
4. MCP 客户端配置生成器把原始 token 明文写进 `env`/args；本功能接线时改成占位符与本机安全存储说明，不把 token 写进仓库或提交产物。

## 6. 错误处理

统一错误码：

- `WORKSHOP_INVALID_ARGUMENT`
- `WORKSHOP_GAME_NOT_KNOWN`
- `WORKSHOP_NOT_FOUND_OR_PRIVATE`
- `WORKSHOP_THROTTLED`
- `WORKSHOP_NETWORK`
- `WORKSHOP_ACCOUNT_UNKNOWN`
- `WORKSHOP_PLAN_REQUIRES_APPROVAL`

规则：

- 429/503：按冷却规则返回 `WORKSHOP_THROTTLED`；有可用旧缓存时仍返回内容并标 `stale=true`。
- 账号状态和订阅写操作不返回过期快照作为事实。
- MCP 内部错误只记录到日志；返回客户端的错误文本不泄露本地路径、异常堆栈、token、代理凭据或 DLL 路径。
- `notifications/cancelled` 当前未接入；首期对 Steam 查询设明确超时，不改协议取消语义。

## 7. 实施顺序

1. 修权限归一化、审批对象状态、能力发现工具与 token 配置泄露。
2. 在 Core 新增 `WorkshopReadService` 与 MCP 专用缓存/共享冷却存储；抽取安全的文字投影与链接过滤。
3. 在 MCP 装配网络与缓存服务，新增三个读取工具，扩展 `create_change_plan` 的 `workshop` 域。
4. 在 App 变更计划页接入订阅/退订执行器与权威状态重读；补中英文 `.resw`。
5. 补自检与 stdio 端到端冒烟脚本；文档更新 `docs/MCP.md`、`docs/DATA-FORMATS.md`。
6. 本机验收与 ZCode 端到端测试；按用户确认执行真机订阅/退订测试。

## 8. 测试计划

### 8.1 自动自检（`tests/PdxLauncher.Checks`）

- 工具 schema、能力映射、跨域拒绝、空能力拒绝、旧能力不自动继承新权限。
- 计划白名单只允许两个工坊操作；缺 `gameId`、非法 itemId、未知状态均拒绝。
- 缓存 TTL、过期保留、容量淘汰、查询词哈希、无原始 HTML/base64。
- 图片/正文链接只保留 http(s)。
- `EResult 9` 文案不声称不存在；限流错误包含重试信息；异常响应不含本地路径。
- 审批对象状态修复与 `mcp_describe_capabilities` 可调用性。

### 8.2 本地 MCP 协议端到端

用 `scripts/mcp-smoke.ps1`（修复旧参数漂移）启动 `PdxLauncher.Mcp.exe`，验证 `initialize`、`tools/list`、带/不带密钥的工具可见性、`tools/call` 参数校验、预置缓存读取与错误格式；stdout 必须只有 JSON-RPC。

### 8.3 ZCode 端到端

功能完成并通过 `dev.cmd build` 后，在本机 ZCode 配置本地 stdio MCP，验证 AI 能列出并执行新工具：按显式 `gameId` 查询、读取详情/评论、读取订阅状态、创建计划、看到 App 拒绝未知状态、审批后拿到结果。配置只放本机，不提交仓库。

### 8.4 真机 Steam 写操作（发布前必测，人工）

用户先指定一个低风险公开条目并记录 item id。测试顺序：

1. `workshop_get_subscription` 记录初始状态。
2. 若未订阅：创建订阅计划 → App 展示并确认 → 验证短命宿主执行 → 重新读取状态为已订阅。
3. 创建退订计划 → App 展示并确认 → 重新读取状态为未订阅。
4. 记录前后状态、时间、错误（若有），确认 Steam 客户端未把启动器/MCP 显示为运行中游戏。

真机写测试不在 CI 自动执行；未经用户指定条目和确认，不修改任何 Steam 订阅。

## 9. 验收标准

- `cmd /c dev.cmd build`：0 警告 0 错误、`失败: 0`、`DEV_RESULT=PASS`。
- 新自检全部通过；stdio 冒烟通过；ZCode 工具调用端到端通过。
- 公开查询返回来源与时间；缓存命中与 stale 行为可观测。
- 订阅/退订不经过用户确认不会执行；状态未知不会执行。
- 真机订阅/退订前后状态符合预期，且无长期 Steam 宿主进程。
- 如改动触及 App 页面/控件/导航或高频绑定，按 `AGENTS.md` §5 附 `dev.cmd perf` 改前/改后数据表；否则说明不涉及。

## 10. 非目标与遗留

- 不做跨进程在途单飞、不做发布、不做第三方翻译、不做下载/本地禁用。
- 不缓存私有工坊内容、订阅状态或任何账号凭据。
- HTTP 自动重定向白名单复查、`ShellLauncher` 全站 scheme 校验、截图 FNV 碰撞等既有风险不在本轮范围；MCP 出口自行做严格过滤。
- 1.4.7 是补丁分支；本设计含新能力，若后续决定按 SemVer 改走 1.5.0，需由协调者另行决策，不在本设计内擅自改版本分支。
