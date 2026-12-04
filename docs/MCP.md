# MCP 新手安装指南

PdxNext 自带本地 stdio MCP 服务，让 AI 客户端读写游戏、播放集、设置、Mod 上传草稿、工坊订阅与
存档备份；**写入只发生在密钥显式授权之后，并由运行中的启动器执行**。本教程的目标是：**在六种
客户端中的任意一种里连上 `pdxnext`，并成功调用 `list_games`**。全程不需要手动编译，也不需要把
PdxNext 安装到固定目录。

支持 **Claude Desktop、Claude Code、Codex、Cursor、VS Code、ZCode**。服务不会发布 Mod；设置里的
凭据、代理地址与 MCP 自身权限开关既不可读也不可写。

## 1. 开始前准备

你需要：

1. 已安装 PdxNext，并至少打开过一次；安装版和源码构建版都适用。
2. 已安装本节要使用的 AI 客户端。
3. 能从 PdxNext 的设置页打开文件或复制配置。下文 JSON / TOML 中的
   `C:\Apps\PdxNext` **只是示例**，请使用新手引导生成的程序路径和数据根，不要照抄示例路径。

先记下两个值，后面排错会用到：

- **程序路径**：`<PdxNext 程序目录>\PdxLauncher.Mcp.exe`，必须与 `PdxLauncher.App.exe` 同目录。
- **数据根**：以 **设置 → MCP → 新手引导**生成的 `--data-root` 为准。每用户安装、每机器安装和
  源码构建的数据根可能不同，不要猜成固定路径。

## 2. 在 PdxNext 中开启服务

1. 打开 **设置 → MCP**。
2. 打开 **启用 MCP 服务**总开关。
3. 点击 **新手引导**。页面应显示六种客户端、当前程序路径、数据根和配置预览。

如果没有看到工具或客户端一直显示已关闭，先回到这个页面确认总开关为开。总开关默认开启，但可能被
用户关闭过。

## 3. 选择一种授权方式

### 推荐：新建一把最小权限密钥

1. 回到 **设置 → MCP → 访问密钥**，点击 **新建密钥**。
2. 名称填客户端名，例如 `Claude Desktop`。
3. 第一次连通只勾 **浏览游戏与本地 Mod**，不要勾任何写入能力。
4. 点击 **保存**，在出现的一次性密钥区域点 **复制密钥**，妥善保存。
5. 密钥只在创建或轮换后显示一次；关闭页面后无法再查看。每个客户端建议使用独立密钥。

**密钥至少需要一项能力，空能力密钥非法**：新建时不能全不勾，编辑已有密钥时也不能保存成空能力。

可稍后再按需增加能力：

| 能力 | 允许的工具 | 说明 |
| --- | --- | --- |
| 浏览游戏与本地 Mod | `list_games`、`list_mods`、`list_tags` | 验证连通只需这一项 |
| 读取上传草稿 | `get_upload_draft` | 读取 Mod 上传表单草稿 |
| 修改上传草稿 | `save_upload_draft`、`clear_upload_draft` | 只写草稿，不会发布 |
| 读取播放集 | `get_playsets_page`、`get_play_set_detail` | 播放集列表与 Mod / DLC 行（写之前先取 id） |
| 修改播放集 | `create_play_set`、`rename_play_set`、`delete_play_set`、`set_active_play_set`、`set_mod_enabled`、`set_mod_order`、`set_dlc_enabled` | 改完会重写游戏加载文件 |
| 读取设置 | `get_settings_page` | 可读字段与 `writable` 标记；不含凭据 |
| 修改设置 | `set_setting` | 只写白名单字段，凭据与 MCP 权限开关不可写 |
| 订阅工坊条目 | `get_workshop_subscription`、`subscribe_workshop_item`、`unsubscribe_workshop_item` | 需先在设置里打开「工坊直连订阅」 |
| 管理存档备份 | `get_save_backups`、`create_save_backup`、`restore_save_backup`、`delete_save_backup` | 删除备份不可撤销 |

旧版密钥里的「提议变更」（`playsets.plan` / `settings.plan`）在升级后降为对应的**读**能力，不会被
静默提权成写权限；写能力需要你在密钥编辑页重新勾选。

### 兼容试用：不带密钥

如果暂时不建密钥，也可以生成**不带 `--access-key`** 的配置。兼容模式默认只读，提供 8 个读取和
能力发现工具，不包含任何写工具。配置中应明确带：

```text
--legacy-read-only true
```

不要把 `--legacy-read-only` 改成 `false` 来尝试获得写入权限；写入必须由有效密钥的能力授权。密钥方式
更容易审计、轮换和撤销，正式使用请选密钥方式。

## 4. 生成配置，单独填入密钥

在 **设置 → MCP → 新手引导**中：

1. 选择你的客户端。
2. 点击 **复制配置**。
3. 按下一节找到对应文件，把配置**合并**进去，不要覆盖整个文件。
4. 如果使用密钥，再点 **复制密钥**，单独替换配置中的
   `<paste-pdxnext-access-key>`。**复制配置本身不包含原始 token。**

带密钥的配置固定使用两个占位：

```json
"args": [
  "--data-root", "<新手引导生成的数据根>",
  "--enabled", "true",
  "--access-key", "${PDXNEXT_MCP_ACCESS_KEY}"
],
"env": {
  "PDXNEXT_MCP_ACCESS_KEY": "<paste-pdxnext-access-key>"
}
```

使用方法：

- 保持 `args` 里的 `${PDXNEXT_MCP_ACCESS_KEY}` 不变，客户端会从 `env` 取得值并展开。
- 只把 `env` 里的 `<paste-pdxnext-access-key>` 替换成刚复制的完整 `pdxmcp_...` 密钥。
- 不要把密钥写进仓库、README、聊天记录或截图。项目级配置适合分享结构，不适合提交真实密钥。

合并 JSON 时，只添加或更新 `pdxnext` 这一项，保留原来的客户端、编辑器设置和其它 MCP 服务。
注意逗号和括号配对；JSON 不支持注释和尾随逗号。Codex 使用 TOML，不能把 JSON 直接粘进去。

## 5. 按客户端粘贴配置

下面的路径来自当前客户端目录；程序路径和数据根始终以新手引导生成的内容为准。

### Claude Desktop

打开 `%APPDATA%\Claude\claude_desktop_config.json`，在顶层 `mcpServers` 中加入 `pdxnext`：

```json
{
  "mcpServers": {
    "pdxnext": {
      "command": "C:\\Apps\\PdxNext\\PdxLauncher.Mcp.exe",
      "args": [
        "--data-root", "C:\\Apps\\PdxNext\\data",
        "--enabled", "true",
        "--access-key", "${PDXNEXT_MCP_ACCESS_KEY}"
      ],
      "env": {
        "PDXNEXT_MCP_ACCESS_KEY": "<paste-pdxnext-access-key>"
      }
    }
  }
}
```

保存后完全退出 Claude Desktop，再从系统托盘或开始菜单打开；只关窗口可能不会重启 MCP 进程。

### Claude Code

新手教程推荐使用**项目级** `.mcp.json`：在项目根目录创建或编辑该文件，合并顶层 `mcpServers`。
条目结构与上面的 Claude Desktop 示例相同，只需换成引导生成的路径并填入密钥。

用户级配置位于 `~/.claude.json`；不同版本的本地作用域可能把它放在
`projects["项目绝对路径"].mcpServers` 下。新手优先用项目 `.mcp.json`，避免放错层级。保存后重开项目，
运行 `/mcp` 查看 `pdxnext` 是否已连接。

### Codex

编辑 `~/.codex/config.toml`，添加或更新下面这一节。**Codex 用 TOML，不是 JSON**：

```toml
[mcp_servers.pdxnext]
command = "C:\\Apps\\PdxNext\\PdxLauncher.Mcp.exe"
args = ["--data-root", "C:\\Apps\\PdxNext\\data", "--enabled", "true", "--access-key", "${PDXNEXT_MCP_ACCESS_KEY}"]

[mcp_servers.pdxnext.env]
PDXNEXT_MCP_ACCESS_KEY = "<paste-pdxnext-access-key>"
```

如果已有 `[mcp_servers.pdxnext]` 或 `[mcp_servers.pdxnext.env]`，更新原节，不要重复添加同名节。
保存后重启 Codex。

### Cursor

在项目根目录编辑 `.cursor/mcp.json`；所有项目共用则编辑 `~/.cursor/mcp.json`。文件使用顶层
`mcpServers`，`pdxnext` 条目与 Claude Desktop 示例相同：

```json
{
  "mcpServers": {
    "pdxnext": {
      "command": "C:\\Apps\\PdxNext\\PdxLauncher.Mcp.exe",
      "args": [
        "--data-root", "C:\\Apps\\PdxNext\\data",
        "--enabled", "true",
        "--access-key", "${PDXNEXT_MCP_ACCESS_KEY}"
      ],
      "env": {
        "PDXNEXT_MCP_ACCESS_KEY": "<paste-pdxnext-access-key>"
      }
    }
  }
}
```

保存后重新加载窗口或重启 Cursor，在 MCP 设置中确认 `pdxnext` 已启用并连接。

### VS Code

按当前生成器把条目合并到用户或项目的 `settings.json` 顶层 `servers`：

```json
{
  "servers": {
    "pdxnext": {
      "type": "stdio",
      "command": "C:\\Apps\\PdxNext\\PdxLauncher.Mcp.exe",
      "args": [
        "--data-root", "C:\\Apps\\PdxNext\\data",
        "--enabled", "true",
        "--access-key", "${PDXNEXT_MCP_ACCESS_KEY}"
      ],
      "env": {
        "PDXNEXT_MCP_ACCESS_KEY": "<paste-pdxnext-access-key>"
      }
    }
  }
}
```

常用位置是 `%APPDATA%\Code\User\settings.json` 或项目 `.vscode/settings.json`。新版 VS Code 也可能
通过 MCP 配置界面写入 `.vscode/mcp.json`；该文件的根键同样是 `servers`，stdio 字段不变。
保存后执行 **Developer: Reload Window**，再检查 MCP 服务器列表。

### ZCode

ZCode 的用户配置是 `~/.zcode/cli/config.json`，项目配置是 `<项目>\.zcode/config.json`，两种都使用
**嵌套的 `mcp.servers`**，不是顶层 `mcpServers`：

```json
{
  "mcp": {
    "servers": {
      "pdxnext": {
        "command": "C:\\Apps\\PdxNext\\PdxLauncher.Mcp.exe",
        "args": [
          "--data-root", "C:\\Apps\\PdxNext\\data",
          "--enabled", "true",
          "--access-key", "${PDXNEXT_MCP_ACCESS_KEY}"
        ],
        "env": {
          "PDXNEXT_MCP_ACCESS_KEY": "<paste-pdxnext-access-key>"
        }
      }
    }
  }
}
```

- **只给自己用**：合并到 `~/.zcode/cli/config.json`。
- **给某个项目用**：合并到该项目的 `.zcode/config.json`。
- 同名 `pdxnext` 的用户配置优先于项目配置；不要同时放两份不同配置，否则可能看不到预期那份。

ZCode 还兼容 `~/.agents/mcp.json` 和 `<项目>\.agents/mcp.json`，但它们使用顶层 `mcpServers`。
同一作用域只有在 `.zcode` 配置里没有 MCP 服务器时才会回退到 `.agents/mcp.json`；新装用户优先用
`.zcode`。兼容文件示例：

```json
{
  "mcpServers": {
    "pdxnext": {
      "command": "C:\\Apps\\PdxNext\\PdxLauncher.Mcp.exe",
      "args": [
        "--data-root", "C:\\Apps\\PdxNext\\data",
        "--enabled", "true",
        "--access-key", "${PDXNEXT_MCP_ACCESS_KEY}"
      ],
      "env": {
        "PDXNEXT_MCP_ACCESS_KEY": "<paste-pdxnext-access-key>"
      }
    }
  }
}
```

保存后重开 ZCode，在 **设置 → MCP** 查看状态。

## 6. 验证连接

### 在 AI 客户端里验证

先确认客户端显示 `pdxnext` 已连接，再依次发送：

```text
调用 mcp_describe_capabilities，告诉我当前连接拥有哪些能力。
```

预期：返回作用域、页面映射和 `writeMode: "change-plan-requires-ui-approval"`。这个能力发现工具
不读取用户业务数据；**总开关开启且密钥有效、至少有一项能力时可用**，无密钥只读兼容模式也可用。

接着发送：

```text
调用 list_games，列出 PdxNext 已发现的游戏。
```

预期：`isError` 为 false，返回 `games` 数组。数组为空表示连接可能已成功，但 PdxNext 还没发现游戏；
先回启动器扫描游戏库，并核对数据根。只勾了“游戏浏览”的密钥应能看到 `list_games` 和
`mcp_describe_capabilities`，但看不到写入工具。

### 用 PowerShell 做最小 smoke

先运行一次 PdxNext，再把下面两行改成新手引导里的实际路径。这个命令使用无密钥只读模式，不需要把
密钥写进终端历史：

```powershell
$exe = 'C:\Apps\PdxNext\PdxLauncher.Mcp.exe'
$dataRoot = 'C:\Apps\PdxNext\data'

@'
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","clientInfo":{"name":"smoke","version":"1"},"capabilities":{}}}
{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}
{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"list_games","arguments":{}}}
'@ | & $exe --data-root $dataRoot --enabled true --legacy-read-only true
```

预期看到三条 JSON-RPC 响应：初始化成功、工具列表包含 `list_games`、`id: 3` 的调用结果中
`isError` 为 false。若密钥认证失败或总开关关闭，服务会拒绝调用，不会悄悄退回无密钥模式。

## 7. 权限变化与安全边界

- **总开关和密钥权限每次请求热更新**：服务在处理每次 `tools/list` 和 `tools/call` 前重新读取总开关、
  密钥启用状态、过期时间和能力。改能力、禁用密钥或关闭总开关后，不需要重启 MCP 进程或重新生成配置。
- **轮换密钥是例外**：旧 token 会立即失效，必须把新 token 重新填进客户端；已经启动的进程仍持有旧参数。
- 客户端可能缓存旧的工具列表。权限收紧后，调用会立即被拒；需要刷新工具列表时重连或重启客户端。
- 密钥在 SQLite 中只存 SHA-256 哈希和前缀。怀疑泄露时，在访问密钥页轮换并更新客户端。
- 上传草稿只写到数据根下的 `mcp\upload-drafts`；服务不接受任意文件路径，也没有发布工具。
- **写操作需要启动器正在运行**：MCP 进程把写命令经命名管道交给同一安装目录里正在运行的
  PdxNext App，由 App 在 UI 线程执行（共用播放集保存闸门、重写游戏加载文件、刷新页面）。
  启动器没开时写工具返回 `APP_NOT_RUNNING`，不会降级成直接写盘。
- App 侧会用密钥原始 token 再次认证并按能力复核；即便本机其它进程连上管道，没有有效密钥也改不了数据。
- 不再有「AI 提议 → 用户批准 → App 执行」的变更计划流程。旧客户端调用 `create_change_plan` 会收到
  明确的停用说明和替代工具名。
- 设置快照不返回代理凭据、翻译 API key、账号信息等敏感字段；`McpEnabled`、工坊直连订阅开关、
  保持登录等权限 / 安全开关可读不可写。
- 日志位于 `<数据根>\logs\pdxnext-mcp.log`；stdout 只输出 JSON-RPC。

## 8. 排错表

| 现象 | 常见原因 | 处理 |
| --- | --- | --- |
| 客户端找不到 `pdxnext` | 文件放错、JSON/TOML 无效、客户端未重启 | 按客户端路径检查；Codex 必须用 TOML；合并后重启 |
| 工具列表为空 | 总开关关闭、密钥无效/禁用/过期，或密钥没有能力 | 开启总开关；检查密钥状态；空能力密钥非法，重新勾选至少一项 |
| `-32001` 密钥无效 | 仍保留 `<paste...>`、环境变量未展开、密钥已轮换 | 单独粘贴完整密钥；保持 args 占位；轮换后更新客户端 |
| `-32003` 未授权 | 密钥缺少对应能力 | 在密钥编辑页勾选所需能力；保存后下一次请求即生效 |
| `list_games` 返回空数组 | PdxNext 未发现游戏，或 `--data-root` 指错 | 回启动器扫描；以引导生成的数据根为准，别用示例路径 |
| 提示找不到 exe 或程序目录 | 从示例复制了路径，或只拷了 exe | 使用本机实际程序目录；分发时保留 MCP 的 exe、dll、deps、runtimeconfig |
| JSON 解析失败 | 覆盖了原配置、注释或尾随逗号、括号不配对 | 只合并 `pdxnext` 项；用严格 JSON；Codex 改用 TOML |
| ZCode 没读到项目配置 | 写成了顶层 `mcpServers`，或用户配置覆盖了它 | `.zcode/config.json` 必须用 `mcp.servers`；检查用户级同名服务 |
| 修改能力后界面仍显示旧工具 | 客户端缓存了工具表 | 重连或重启客户端；服务端调用授权已经按新能力执行 |
| 无密钥仍想写入 | 误以为兼容模式可以写 | 新建密钥并勾选对应的写能力 |
| 写工具返回 `APP_NOT_RUNNING` | 启动器没开，或 MCP 配置的 exe 与启动器不在同一目录 | 打开同一安装目录里的 PdxNext 后重试 |
| 写工具返回 `FORBIDDEN` | 密钥没有该域的写能力，或密钥已禁用 / 过期 | 在「访问密钥」里勾选对应写能力，或轮换密钥 |
| 密钥泄露 | 配置被提交或贴进聊天 | 立即轮换，更新客户端，并从分享内容中移除旧密钥 |

更多工具参数和内部实现见 [docs/DEVELOPMENT.md](DEVELOPMENT.md#mcp-架构与授权)。
