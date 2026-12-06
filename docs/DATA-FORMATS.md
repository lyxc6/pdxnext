# PDX Next —— 数据格式与真机事实（T0 冻结）

> 本文档中的所有数字/字节均由 Lead 在本机实测得到，是实现的唯一依据。
> 修改本文档只能由 Lead 执行。

## 0. 本机真机环境

Steam 三个库：D:\app\Steam（"0"）、E:\SteamLibrary（"1"）、F:\SteamLibrary（"2"）。

| gameId | 安装目录 | launcher-settings.json 位置 | version | formatVersion | dlcPath |
| --- | --- | --- | --- | --- | --- |
| victoria3 | D:\app\Steam\steamapps\common\Victoria 3 | <root>\launcher\launcher-settings.json | 1.13.11 (Matcha) | **1.1** | ../game |
| ck3 | E:\SteamLibrary\steamapps\common\Crusader Kings III | <root>\launcher\launcher-settings.json | 1.20.1.2 (Crozier) | **0** | ../game |
| stellaris | F:\SteamLibrary\steamapps\common\Stellaris | <root>\launcher-settings.json（**在安装根，无 launcher 目录**） | Cygnus v4.5.2 (9776) | **缺省→0** | 缺省 ./ |
| prison_architect_pc_console | F:\SteamLibrary\steamapps\common\Prison Architect | <root>\Launcher\launcher-settings.json（**大写 L，非 PDX schema**） | The_Jailhouse_1.02 | 1 | ./ |
| cities_skylines（JSON 里写 `cities_v2`） | F:\SteamLibrary\steamapps\common\Cities_Skylines | <root>\launcher-settings.json（**在安装根**） | 1.21.1-f9 | 1 | 缺省 ./ |

> 本机游戏数量会漂移：用户在 Steam 上新装/首次运行游戏时，官方启动器会在游戏目录写
> `launcher-settings.json`，本启动器随即把它收进列表（实测 2026-10-27 从 5 款涨到 7 款，
> 多出 `eu4` / `cities_v2`）。所以自检只断言「已知这几款必须在」，
> 不锁死总数（`tests/PdxLauncher.Checks/GamesChecks.cs`）。
>
> `cities_v2` 是 Cities: Skylines 的**官方内部 id**，2026-10-30 起在发现阶段归一到
> `cities_skylines`（`KnownGames.CanonicalizeGameId`），卡片不再显示「未适配」。
> `eu4` 仍未登记 ⇒ 仍是「未适配」。

支持等级（`GameSupport`）：victoria3 / ck3 / stellaris = **完整适配**（Full）；
prison_architect_pc_console、cities_skylines = **仅启动**（LaunchOnly，见第 11 节）；未登记的 gameId = **未适配**（Unsupported）。

EU5（appid 3450310）**未安装**：只有 Documents 残留（dlc_signature + continue_game.json，无 sqlite），安装目录已删。
⇒ 判定"已安装"必须看**安装目录里是否存在 launcher-settings.json**，不能看 Documents 目录。

发现来源（`GameCatalog`，无 gameId 白名单）：

1. Steam 库：`steamapps\common\*` 下找 launcher-settings.json（三个约定位置见第 1 节）。
2. 官方启动器独立库：`%APPDATA%\Paradox Interactive\launcher-v2\userSettings.json` 的 `gameLibraryPaths`：
   字符串条目 = 库根（相对路径按 `%LOCALAPPDATA%\Programs\Paradox Interactive\launcher` 解析，
   官方默认 `../games`）；对象条目取 `installationPath`；另加默认目录
   `%LOCALAPPDATA%\Programs\Paradox Interactive\games`。库根自身与一级子目录都检查。
   本机该默认目录不存在，所以本机仍然只有 Steam 那 4 个游戏。
3. 同一 gameId 多来源时保留先发现的（Steam 优先，SteamAppId 可读）；独立库安装的 SteamAppId 为 null。
   未登记 gameId 只影响支持等级（Unsupported）与展示名兜底，不影响是否收录。

游戏数据目录（gameDataPath 展开 %USER_DOCUMENTS%）：
- CK3：C:\Users\17147\Documents\Paradox Interactive\Crusader Kings III
- V3：C:\Users\17147\Documents\Paradox Interactive\Victoria 3
- Stellaris：C:\Users\17147\Documents\Paradox Interactive\Stellaris

## 1. launcher-settings.json

路径探测顺序（大小写不敏感）：<root>\launcher-settings.json → <root>\launcher\launcher-settings.json → <root>\Launcher\launcher-settings.json。

关键键（括号内为缺省值）：
- gameId（必填）、displayName（Stellaris 缺 → 回退 gameId 或元数据 name）
- version / rawVersion
- formatVersion（缺省 **0**；V3 是 1.1）
- gameDataPath（必填，含 %USER_DOCUMENTS% 需展开）
- dlcPath（缺省 "./"，相对安装根）
- modPath（缺省 "mod"）、modExtension（V3 "zip"）
- themeFile（如 "./assets/theme-settings.json"，相对安装根）
- exePath（相对安装根，如 "../binaries/ck3.exe" / "./stellaris.exe"）
- exeArgs（三款游戏都是 ["-gdpr-compliant"]；PA 是 ["--launched-from-launcher"]）
- alternativeExecutables：[{exePath, exeArgs, label{de,en,...,zh-hans,zh-hant}}]
- browserDlcUrl / browserModUrl（V3 为空字符串）
- ingameSettingsLayoutPath（settings-layout.json）、modStubberPath

## 2. 加载文件（启动器唯一必须写对的东西）

格式由 formatVersion 决定：

| formatVersion | 文件名 | 键 | 值的含义 |
| --- | --- | --- | --- |
| 0 | dlc_load.json | disabled_dlcs, enabled_mods | disabled_dlcs = **相对 dlcPath 的 POSIX .dlc 路径**；enabled_mods = **mods.gameRegistryId**（如 mod/ugc_2218867072.mod） |
| 1 | content_load.json | disabledDLC, enabledMods, enabledUGC | disabledDLC = [{paradoxAppId: pops_id}]；enabledMods = [{path: archivePath}]（无 archivePath 的 mod 丢弃）；enabledUGC = [{path: 绝对目录}] |
| 1.1 | content_load.json | 同上 | enabledMods = 先 [{path: dirPath}] 再 [{path: archivePath}]（**两组拼接，不是全局排序**） |

**序列化规则（必须逐字节遵守）**：
- JSON.stringify 语义：紧凑、无缩进、无换行、UTF-8 **无 BOM**。
- 中文**不转义**（等价于 C# 的 JavaScriptEncoder.UnsafeRelaxedJsonEscaping）。
- **不写 formatVersion 键**（schema 允许但官方从不写）。
- 键序：沿用已存在文件的键序（官方用 defaultsDeep({}, 现有内容, 默认值)）。真机 V3 是 enabledUGC, disabledDLC, enabledMods；CK3/Stellaris 是 disabled_dlcs, enabled_mods。

真机样本（tests/fixtures/，**字节级 golden**）：
- ck3/dlc_load.json 186 B，md5 d44d673a81c5d8bfb62d0a0bbd0364da：
  {"disabled_dlcs":[],"enabled_mods":["mod/Less Old Wives - AI Men Marry Younger Fertile Women.mod","mod/LYXC的更多游戏规则.mod","mod/猎艳寻欢.mod","mod/legends never die.mod"]}
- stellaris/dlc_load.json 374 B，md5 45494607b40e9dd60667fe29deb73f43（12 个 mod）
- victoria3/content_load.json 1646 B，md5 fdef3e859c807021eb6aa8c66d2720d8（22 个 {"path":"D:\\app\\Steam\\steamapps\\workshop\\content\\529340\\<id>"}）

**写入流程**：tmp 文件 + File.Move(overwrite:true) 原子替换；写前把旧文件备份成 <name>.bak；用 SemaphoreSlim 串行化。

**启动本身不重写加载文件**（官方行为）。UI 里改 playset 才写。

## 3. DLC

| 格式 | 扫描 | 元数据来源 |
| --- | --- | --- |
| V0（CK3/Stellaris） | <dlcPath>/**/*.dlc | Clausewitz k=v 文本 |
| V1 / V1_1（V3） | <dlcPath>/**/*.dlc.json | JSON |

真机数量：CK3 **25** 个 .dlc（0 个 .dlc.json）；V3 **17** 个 .dlc.json（也有 17 个 .dlc）；Stellaris **31** 个 .dlc（0 个 .dlc.json）。

.dlc 键集（三款不同，解析器必须容错）：
- CK3（tests/fixtures/ck3/dlc001.dlc，264 B）：name, path, steam_id, pops_id, msgr_id, affects_checksum, localizable_name, checksum
- V3（tests/fixtures/victoria3 无 .dlc 样本，用真机 241 B 那个）：name, path, steam_id, pops_id, mp_synced, affects_save_compatibility, localizable_name, checksum
- Stellaris（tests/fixtures/stellaris/dlc001.dlc，392 B）：name, localizable_name, archive, steam_id, msgr_id, rail_id, pops_id, affects_checksum, affects_compatability, zip_checksum, third_party_content, category, thumbnail

.dlc.json schema（tests/fixtures/victoria3/dlc001_preorder.dlc.json，314 B）：
{"id":{"steam":"2071470","paradox":"dlc001_preorder"},"displayName":{"en":"..."},"category":{"en":"DLC"},"description":{"en":"..."},"thumbnailPath":"thumbnail.png","thirdPartyContent":false}
⇒ id.paradox **必填**，displayName.en **必填**，thumbnailPath 相对该 .dlc.json 自身目录。

DLC 对象字段：FilePathRelativeToDlcPath = 相对 dlcPath 的 POSIX 路径（如 dlc001_preorder/dlc001.dlc）；ThumbnailPath = 同目录的缩略图文件，按 `thumbnail.png → .jpg → .jpeg → .webp → .bmp → .dds` 顺序取第一个存在的（CK3/V3/Stellaris/EU4 是 png，EU5 是 `thumbnail.dds`，见第 16 节）；PopsId 来自 pops_id / id.paradox。

DLC 列表**不来自 sqlite**（CK3 的 dlc 表 0 行）——必须扫盘。

### 3.1 DLC 归属判定（Steam 授权探测）

原版启动器（`launcher-v2.2026.13` → `app.asar` 里的 `SteamService.getDlcList()`）判定「是否拥有某个 DLC」的口径：

```
isOwned = isSubscribedApp(id) || 可信DisabledDLC.contains(id) || isDLCInstalled(id)
```

- `isSubscribedApp` / `isDLCInstalled` = Steamworks 的 `ISteamApps::BIsSubscribedApp` / `BIsDlcInstalled`。
- 「可信 DisabledDLC」= 从 `<游戏安装目录>\..\..\appmanifest_<appid>.acf` 读 `DisabledDLC`（逗号分隔的 appid 列表），但**只有该文件里的 `LastOwner` 等于当前登录的 SteamID64 时才采信**，否则整份忽略（换账号后残留的 DisabledDLC 会把真实拥有的 DLC 误判成「拥有」）。
- 清单键位：`AppState { appid, name, StateFlags, LastOwner, InstalledDepots {…}, DisabledDLC "a,b,c" }`；`DisabledDLC` 只在有禁用项时才出现（没有该键是常态）。
- appid 通过环境变量 `SteamAppId` 传给 DLL（原版对应 `steamAppIdOverride`）。

本项目 `SteamOwnershipService` 的做法：**用游戏目录里那份 `steam_api64.dll` 去问 Steam**。补丁生效时那份 DLL 就是 CreamAPI loader，所以它报出来的授权 == 游戏实际看到的授权 —— 这样「DLC 页全绿」就等于「补丁真的用上了」，而不是仅仅「账号里有这些 DLC」。

**但 loader 在岗时，这个数字不是 Steam 目录。** CreamAPI 的 `GetDLCCount` / `BGetDLCDataByIndex` 读的是同目录 `cream_api.ini` 的 `[dlc]` 表，而且不按当前 appid 过滤；打补丁时这张表由 `Patch\Assets\dlc-catalog.json` 生成——11 款 Paradox 游戏共用 497 条（CS1 94 / EU4 93 / CK2 74 / HoI4 59 / Stellaris 56 / CK3 37 / CS2 35 / V3 23 / V2 11 / Imperator 9 / EU5 6），每款游戏一节，运行时摊平成唯一一段 `[dlc]`（条数与分节来源：`dlc-catalog.json` 的 `sources[].dlc`）。所以 V3 真机看到「磁盘 18 个 DLC / 游戏读到 497 个」——497 是清单行数，不是账号拥有数，也不是 V3 的 DLC 数。判定条在 loader 在岗时必须写「游戏读到 N 个」，不能写「Steam 报告 N 个」。

- 主探测（游戏可用）：`NativeLibrary.Load(<ApiDirectory>\steam_api64.dll)` → `SteamAPI_Init` → `SteamAPI_SteamApps_v008` / `SteamAPI_SteamUser_v021` → `GetDLCCount` / `BGetDLCDataByIndex` / `BIsSubscribedApp` / `BIsDlcInstalled` → `SteamAPI_Shutdown` + `Free`。刻意不用 `DllImport` 解析器：全进程只能绑一个 DLL 路径。
- **账号视图（账号真实拥有）**：当 `GamePatchReport.IsLoaderActive`（`Patched` 或 `PatchedOther`）且同目录存在 `steam_api64_o.dll` 时，**再探一次原版备份**，把「账号里到底有哪些」与「游戏实际能用哪些」分开。两份报告都套同一个 `TrustedDisabledDlc` 采信闸门。降级：备份缺失 → 无账号视图（UI 写「缺少原版备份」）；备份与当前文件字节相同、或返回与 loader 完全相同的 id 集合 → 「备份看起来也是加载器」（`backupNotOriginal`）；备份探测失败 → 账号视图不可用并带上失败键。
- 判定口径：`Patched` / `PatchedOther` 都算已打补丁（`GamePatchReport.IsLoaderActive`），只有 `SteamOverwrote`（`_o` 还在、当前 API 已被换回原版）不算在岗；`Vanilla*` 分支保留「Steam 目录」措辞，`Patched*` 分支写「游戏读到」。
- 32 位游戏的 `steam_api.dll` 在 x64 进程里会 `BadImageFormat` → 直接报「无法判定（32 位游戏不支持）」。
- 同一个 DLL 的 Steamworks 只能有一个持有者：`SteamNativeSession` 做进程内闸门（DLC 授权探测 ↔ 创意工坊订阅）；主探测与账号探测**顺序执行**，不并发（同一 appid 两个 `SteamAPI_Init` 会互相打架）。
- 结果缓存 30 秒（key = DLL 路径 + 字节数 + appid + 补丁状态 + 备份路径 + 备份字节数），DLC 页的「重新检测」与设置页打/撤补丁成功后会 `Invalidate()`。
- 真机 Stellaris（appid 281990，SteamID64 76561198370719182）：打完补丁 → loader 表 497、拥有 497；用原版 `steam_api64_o.dll` → 53 个、拥有 26。V3 真机（appid 529340）：loader 表 497、账号视图 23、磁盘 17 个 `.dlc.json` → 判定「补丁已生效：游戏读到 497 个、497 个已拥有；账号真实拥有 17/23（加载器表里 467 条不属于本游戏）」。上面这些计数是 2026-11 的实测样本，账号增减 DLC 后会变（本机后续复测账号视图仍是 23 条，但 `BIsSubscribedApp` 返回已拥有 10 条），文档里的「拥有 x/y」不要当常量断言。
- 失败键（UI 侧 `dlc.ownershipError*`）：`noAppId` / `noDll` / `x86` / `notWindows` / `busy` / `steamNotRunning` / `initFailed` / `native` / `backupNotOriginal`。

### 3.2 DLC 内容状态判定（内容归 Steam，不归补丁）

补丁（`cream_api.ini` + loader）只打通**授权**，它不会、也无法把 DLC 的资源文件放到磁盘上。
「授权通了但游戏里看不到这份 DLC」的真实原因是内容没落盘，不是补丁没生效。所以 DLC 页除了
「拥有 / 未拥有」（3.1）与「补丁覆盖」，还要单独显示**内容来源**，两者是正交维度。

判定依据是 `appmanifest_<appid>.acf` 的 `InstalledDepots`：

```
"AppState" {
    "appid" "529340"
    "buildid" "26453692"
    "InstalledDepots" {
        "529341" { "manifest" "…" "size" "12562973323" }                          // 本体 depot，无 dlcappid
        "2071470" { "manifest" "…" "size" "630473793" "dlcappid" "2071471" }      // DLC depot
    }
}
```

- 只有**带 `dlcappid`** 的 depot 才算「这个 DLC 的内容由 Steam 装过」；本体 depot 与 DLC 判定无关。
- `InstalledDepots` **段缺失 = 不知道**，不等于「一个都没装」。两者在 UI 上必须区分：
  `AppManifest.KnowsDlcDepots` 为 false 时，界面不许出现「Steam 已装」。
- 真机证据（2026-11-08，V3 1.15 / appid 529340）：`InstalledDepots` 里 9 个带 `dlcappid` 的 depot，
  其 `size` 与 `game\dlc\dlc001…dlc010` 的目录字节数**逐字节相等**；`dlc011…dlc019` 有内容但无 depot 登记
  ⇒ 前者是 Steam 装的，后者是从整合包人工拷进去的（例如 `dlc019_ip5`，State and Revolution / 4314660）。

`DlcContentInspector` 的判定优先级（顺序有意义）：

| 顺序 | 条件 | 结果 |
| --- | --- | --- |
| 1 | `steam_id` 命中 `InstalledDepots` 的 `dlcappid` | `SteamInstalled`（Steam 已装，随游戏更新维护） |
| 2 | `FilePathRelativeToDlcPath` 以 `steam:` 开头（CS2 这类借 Steam 清单构建的行）且未命中 | `Unknown`（没有磁盘描述文件可依据，不能报缺内容） |
| 3 | 有磁盘描述文件（路径不以 `dlc_metadata/` 开头） | `FilesPresent`（仅本地文件：人工拷贝，Steam 校验/更新不管它） |
| 4 | 只有 `game\dlc_metadata\*.txt` 合成的条目 | `Missing`（内容未安装） |
| 5 | `steam_id` 为空或非数字 | `Unknown`（不显示徽标） |

刻意**不统计目录字节数**：V3 全部 DLC 约 6.5 GB，递归统计会让切页卡顿，而且字节数也判断不出
「谁装的」（人工拷贝的目录同样可以字节相等）。启动器只如实显示，不下载、不修补内容。

## 4. launcher-v2.sqlite

路径：<gameDataDir>\launcher-v2.sqlite。CK3 233 KB / V3 / Stellaris 都有；EU5 无。

访问方式：**P/Invoke C:\Windows\System32\winsqlite3.dll**（sqlite 3.51.1，导出 sqlite3_open_v2 / prepare_v2 / step / column_text / column_int / column_type / finalize / close / errmsg / column_name / bind_text / free / libversion）。**不要引 NuGet**（离线无包）。

表：mods、playsets、playsets_mods、playsets_dlcs、key_value_pairs、mods_dependencies、dlc、metadata_relationships、ugc、transient_ownership、knex_migrations。

读取真值：
- CK3：3 个 playset —— 23f455bd-37a2-48de-8ce8-f816b79fe541("1.18",0)、4ffda78b-5b4c-4e2c-ae08-50540585db24("1.20",0)、4ffbbec6-db91-4126-9086-15e6fb1e013e("IronyModManager",**isActive=1**)；激活 playset 5 行（position 0..4，启用 4 个）。
- V3：1 个 playset bc73b308-3180-48a6-9c0f-3c3b92153c25("1",active=1)，**24 行、仅 1 行启用（23 行未启用）**（2026-10-29 02:33 实测：官方启动器/V3 侧整批关掉了 mod；此前记录的「23 行全启用」同样只是当时的快照）。
- Stellaris：5 个 playset，激活 853346c4-…("IronyModManager")，13 行全启用。

**上面三条是历史快照，不是契约。** launcher-v2.sqlite 归官方启动器所有：增删播放集、切换激活集、开关 mod/DLC 随时发生（本项目因此把真机自检改成「只锁结构 + 下限」）。代码与测试都不得依赖具体行数、播放集名称或启用态；唯一例外是写回时的「前后指纹一致」校验（见 `PlaySetEditor.VerifySqliteStoreAsync`）。

映射规则（官方行为）：
playsets WHERE isActive=1 → playsets_mods ORDER BY position ASC（enabled=1 才算）→ mods.gameRegistryId 即 enabled_mods；
playsets_dlcs 中 enabled 为假的行 → pops_id 即 disabledDLC。
**无激活 playset ⇒ disabled 列表为空（全部 DLC 启用）**。
CK3 的 playsets_dlcs 为空 ⇒ disabled_dlcs: []，与真机文件一致。

### Mod 库（mods 表全量，只读）

官方启动器左侧「MOD 库」的数量徽标 = `SELECT COUNT(*) FROM mods`（V3 实测 65，随订阅变动），列表就是 mods 表全表。

- 读取列：id、displayName（`name` 常为 NULL，展示名回退链 displayName → name → dirPath 目录名）、dirPath、archivePath、gameRegistryId、thumbnailPath、requiredVersion、status、source、size、subscribedDate。**不要写死列清单**：不同游戏/版本的库缺列（例如旧库没有 name/size/subscribedDate），用 `SELECT *` 按列名取、缺列当 null。
- size 是**字节数**（INTEGER）；subscribedDate 是 **unix 秒**（个别写法是毫秒，>1e11 按毫秒解）。实测：size=1034853 / subscribedDate=1766506698 → 官方 UI 显示 "1010.6KB"、"2025/08/04"（本地时区）。
- 「在 N 个播放集中」= playsets_mods 中该 modId 出现的不同 playsetId 数（V3：24 行全部属于唯一的播放集 "1"）。
  不属于任何播放集时这段文案为空串（原来每行都打印「没有在播放集中」，387 行里绝大多数如此，纯噪音）。
- 支持版本 = `mods.requiredVersion`（CK3 实测形如 `1.19.*` / `1.20.*` / `1.*.*`），来源是 .mod 的
  `supported_version` 或 metadata.json 的 `supported_game_version`。界面原样显示为「支持版本 1.19.*」，
  不做换算、不补全通配符。
- mod 版本（作者版本）= `mods.metadataVersion`（官方启动器从 metadata.json 的 `version` 抄入；更老的库回退 `mods.version`），
  磁盘扫描时取 .mod 的 `version` 或 metadata.json 的 `version`。**它与支持的游戏版本是两回事**：
  V3 实测 69 个工坊 mod 里 45 个 `supported_game_version` 为空，但其中 7 个仍有 `version`，31 个有 `metadataVersion`；
  官方启动器在详情弹窗里显示的「Mod version」就是这一项。Mod 库行显示为「mod 版本 8.0」，
  添加模组页版本列第一行显示作者版本、第二行显示「支持 1.15.*」。
  这一列**按内容取宽**（`Grid` 里是 `Auto` 列，列内容自带 `MinWidth="96"`，两行字各有 `MaxWidth` + 省略号）：
  写死 96 DIP 时「mod 版本 2025.10.10」这种长文本比它宽，溢出会被列表边缘裁掉，这一列里的版本支持三角
  也跟着看不见（真机反馈过「右边的感叹提示显示不出来」）。三角自己包在一个 24×24 的透明命中容器里，
  提示挂在容器上而不是字形上——`FontIcon` 只有字形本身可命中，鼠标落在旁边时不弹提示。
  两者都没有时，Mod 库显示「未声明版本」（与「读取失败」区分），添加模组页保留短横占位。
  已登记行的版本以磁盘扫描值优先（作者更新 metadata.json 后官方库可能还是旧值），磁盘没写的才用库里的值。
- 三角提示的三种来源（判定优先级）：未登记的磁盘 mod、status ≠ ready_to_play、requiredVersion 的 major.minor 低于当前游戏版本（只比较 major.minor，例如 V3 的 [1.11] mod 对 1.13 游戏）。
  **提示文案只讲版本支持**：先说「这个 mod 声明支持哪个版本」，再说对照结论（未声明 / 当前游戏版本未知 / 不低于当前版本 / 低于当前版本），
  登记情况与库里的原始 status 只作为补充说明，不再表述成「mod 装不了 / 状态异常」。
- 创意工坊 id（供「在 Steam 中打开」/「在浏览器中打开」）：优先 `mods.steamId`，为空时从 `gameRegistryId`
  解析 `mod/ugc_<id>.mod`（CK3 387 行里 382 行是这种形状）。旧库没有该列时按 null 处理，与「本地 mod 没有
  创意工坊页面」是同一种展示结果，不是错误。地址：`https://steamcommunity.com/sharedfiles/filedetails/?id=<id>`
  与 `steam://url/CommunityFilePage/<id>`。
- 磁盘扫描（ModCatalog）会合并 workshop 目录里尚未登记进 mods 表的 mod：这类行没有 size/subscribedDate、没有播放集归属，由 `ModLibraryEntry.IsUnregistered` 标记（source 仍是 local，但与数据库里正式登记的 source=local mod 不同——后者仍在官方库里、有大小、能加进播放集），**不能写入 playsets_mods**（外键指向 mods.id）。
- 列表行的警告三角（对齐官方语义）有三种来源：未登记的磁盘 mod、status ≠ ready_to_play、requiredVersion 的 major.minor 低于当前游戏版本（只比较 major.minor，例如 V3 的 [1.11] mod 对 1.13 游戏）；判定顺序与判定结果见上面的「三角提示的三种来源」。
- 读取一律只读打开；仓库层在托管侧按名称 OrdinalIgnoreCase 排序（SQLite 的 COLLATE NOCASE 只折叠 ASCII，和 .NET/中文排序不一致）。

## 5. mod

- .mod 描述符目录：<gameDataDir>\mod。CK3 **382** 个 .mod（2026-10-27 实测，此前 387）；Stellaris **313**；V3 **0**（V3 mod 全在 workshop）。
- .mod 键：name→displayName、version→modVersion、tags、picture、supported_version→requiredVersion、path→dirPath、archive→archivePath、remote_file_id→steamId。
- 命名：ugc_<steamId>.mod / pdx_<pdxId>.mod / <dirname>.mod；本地目录 mod 目录内有 descriptor.mod。
- V3 workshop mod 无 .mod：元数据在 <modDir>\.metadata\metadata.json，键 name, id, **version→modVersion**, supported_game_version→requiredVersion, short_description, **picture**（封面的相对路径，相对 `.metadata` 目录；历史写法 `thumbnail` 本项目仍兼容读取）, tags, relationships, game_custom_data。EU5 实测 22 个 mod 里 13 个带 `picture`，值多为 `thumbnail.png`，`thumbnail` 键一次都没出现。
- CK3 / Stellaris / EU4 的 workshop 目录没有 `.metadata`：扫描在缺少 `metadata.json` 时回退读 `<modDir>\descriptor.mod`（Clausewitz 键 name/version/supported_version/picture），工坊 id 取工坊目录名。因此官方启动器尚未生成 `mod\ugc_<id>.mod` 指针时，已下载到本地的工坊 mod 也能进 Mod 库（标为未登记/订阅来源）。仅订阅未下载、本地没有任何文件的条目仍不显示。
- **启动器新建 mod 的写法**（`ModCreator`，2026-10-31）：legacy 游戏写 `<modDir>/<folder>.mod`（带绝对 `path`，正斜杠）+ `<folder>/descriptor.mod`（同字段但**不带** `path`）+ `<folder>/thumbnail.png`；V3/EU5 写 `<folder>/.metadata/metadata.json`（`id` 为空串、`tags` 数组、`relationships: []`、`game_custom_data.multiplayer_synchronized = true`）+ `.metadata/thumbnail.png`，`picture` 固定 `thumbnail.png`。名称/文件夹名限制 ASCII `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`；V3 目标路径含非 ASCII 直接拒绝。
- **启动器编辑 mod 的写法**（`ModDescriptorEditor`，2026-11-04）：只改 name / version / supported_version / tags（V3 另加 short_description），其余原样保留。
  - legacy：`.mod` 是行级替换 —— `LegacyDescriptorText` 解析出顶层 `key=value` 的**值区间**单独替换，注释、未知键、`path` 与缩进都不动；缺的键补在 `name` 所在行之后（没有 name 就补在文件头）。外层 `<folder>.mod` 与 `<folder>/descriptor.mod` 两份一起写（顺序：先内层后外层），内容没变的文件不重写；
  - V3/EU5：`JsonNode` 解析后只 set 上面几个属性，`id`、`relationships`、`game_custom_data` 等未知键保留；坏 JSON 返回 `invalid-json` 且不写盘；
  - 写盘走 `IFileSystem.WriteAllTextAtomic`（临时文件 + rename），双文件时第二个失败会把已写的回滚；JSON 缩进后统一成 `\n` 结尾（System.Text.Json 在 Windows 默认缩进是 `\r\n`，不归一会让同一文件在不同机器上反复整篇改写）。
- 缩略图解析（`ModThumbnailResolver`，Mod 库与播放集共用一套）：候选**目录**依次是 `dirPath` → `archivePath` 所在目录 → 把 `dirPath` 里 `steamapps\workshop\content\<appid>\<modId>` 这段尾巴重新拼到每个 Steam 库根 → `steamapps\workshop\content\<game.SteamAppId>\<steamId 或 gameRegistryId 里的 ugc_<id>>` → `InstallRoot\..\..` 当 steamapps 根再试一遍（Stellaris 的 `dirPath` 停在旧盘 E:\，mod 实际在 F:\，靠这一层重定位）。**每个候选目录内**先试 `picture`，再扫目录，两级顺序都是「先 mod 根目录，再 `.metadata` 子目录」：① `<dir>\<picture>` → ② `<dir>\<picture 的文件名>`（picture 带子目录但被摊平）→ ③ `<dir>\.metadata\<picture>` → ④ `<dir>\.metadata\<picture 的文件名>` → ⑤ `<dir>\thumbnail*` → ⑥ `<dir>\.metadata\thumbnail*`；`thumbnail*` 里精确的 `thumbnail.png` 优先，其它 `thumbnail.<jpg|jpeg|bmp|gif|webp|dds>` 次之（`.pdn/.psd/.xcf` 不算图）。全 miss 才用 sqlite 的 `thumbnailPath`（官方 `.launcher-cache`，须真实存在）。**EU5 的封面 22/22 都在 `.metadata\thumbnail.png`**，只有 6 个在根目录另有副本 —— 所以 `.metadata` 这一级是必需的；CK3 / Stellaris / EU4 的工坊目录里没有任何 `.metadata`，这一级在它们那里不产生枚举。缩略图解析本身只读、**不改写 `dirPath`**；真正把 `dirPath` 从旧库搬到新库由下一节的 `ModPathRelocator` 负责（见 §5.1）。
- 联网补图（可选，`ModThumbnailService`）：本地解析不到时用 `mods.thumbnailUrl` 下载（域名
  `images.steamusercontent.com`，已加入 `OnlineHosts` 白名单），落 `<程序目录>\data\mod-cache\mod-thumbnails\<modId N>.<ext>`，
  索引 `mod-cache\mod-thumbnails.json` = `{version, entries: {<modId N>: {url, fileName, fetchedUtc, failedUtc}}}`。
  保留天数在设置页「联网图片」里配（7 / 30 / 90 / 365 天，默认 30，存 `AppSettings.ModThumbnailCacheDays`，越界钳到 1..3650）；
  打开 Mod 库时后台静默补（不阻塞列表、列表用 `OneWay` 绑定就地刷新），失败 6 小时退避、连续 2 次失败放弃本批；
  只补「本地无图且有 thumbnailUrl」的行，关闭开关后**零请求**，只用已落盘的缓存。
- mods_registry.json（CK3 146,847 B / Stellaris 116,349 B，V3 无）**是只读遗留**：官方新版只读它并在迁移后删除。

Workshop 目录：<steamapps>\workshop\content\<appid> —— 529340=42 项、1158310=384 项、281990=307 项、255710=85 项。

### 5.1 Steam 库搬迁 / 多库 / 离线下的 mod 路径重定位（`ModPathRelocator`）

库里的 `dirPath` / `archivePath` 是绝对路径；玩家把 Steam 库从 D: 搬到 F:、挂载移动硬盘、装多个库或临时离线后，这些旧路径会集体失效（早期实测 313 行只有 2 行仍有效）。约定：

- **有效 = 内容校验**：候选目录必须含 `descriptor.mod`（其中 `remote_file_id`/`steamId` 与工坊 id 一致）或 `.metadata/metadata.json`；空目录 / 错盘同名不算有效，避免把空骨架当 mod。
- **候选顺序（确定性 tie-break，禁止仅按注入序）**：装这个游戏的库（`InstallRoot\..\..` 上溯出的库根）→ 原路径（有效即用）→ 把旧路径里 `steamapps\workshop\content\<appid>\<id>` 尾巴拼到各库根 → `steamapps\workshop\content\<SteamAppId>\<工坊 id>` → 本地 mod 相对 `gameDataDir`/`ModDir` 的尾巴 → 跨库按叶子目录名兜底。`OrdinalIgnoreCase` 去重但保留首次出现的真实大小写。
- **失败即 `Path=null`**：写盘侧遇到解析失败一律「跳过 + `WarnMissingPath`」，**绝不回写旧盘路径**；V0（只写 `gameRegistryId`）不因路径缺失跳过，V1/V1_1 目录型/压缩包型解析失败会从加载文件里剔除。
- **身份统一**：`ModIdentity` 用 `注册 id → 工坊 id → 相对目录 → id` 作匹配键，`MergeWithCatalog` 用别名集合（reg/steam/relative-tail/dir）兜底，所以库搬家后同一 mod 不会在播放集里重复；本地 mod 的 `ModId` 取「gameId + 相对 ModDir 路径 + 名称」的哈希，盘符变但 Guid 不变。
- **库来源单一**：`LibrarySnapshot`（可 `Invalidate()`）替代旧的 `Lazy`/`??=`，缩略图 / 目录扫描 / 播放集路由 / 路径重定位共享同一份；`SteamLibraryLocator.FindLibraries` 除注册表 + vdf 外，还合并「上次成功提示」(`SteamLibraryHintStore`) + Steam 默认位置自举 + Paradox 独立库，离线也能找回。
- **读边界重定位**：`PlaySetRepositoryRouter.GetPlaySetModsAsync/GetModLibraryAsync` 对官方库与自有库统一重定位，是唯一读闸门；`PlaySetEditor.SaveAsync` / `ActivePlaySetLoadFileWriter` 写库与写 `content_load.json` 前再重定位一次；EU5 `PlaysetsJsonRepository.ResolveModPath` 写回前也重定位。
- **修复入口**：`ModPathRepairer` 的 `Relocate` 只改库里路径 + V0 改写 `ugc_*.mod` 的 `path=`；订阅 mod 只告警、绝不 `MoveDirectory`（内容是 Steam 管的）。
- **批量对账（写回库）**：`ModPathReconciler.PlanAsync` 用同一套重定位口径扫描激活播放集（`ActivePlaySet`）或全库（`AllLibrary`），只把「磁盘上校验过、且与原值不同」的新路径收进 `ModPathUpdate`；找不到内容的只记 `Unresolved`，**不猜路径、不删行、不搬文件**。`ApplyAsync` 走 `IPlaySetRepository.UpdateModPathsBatchAsync`：官方 sqlite 单事务 + 单次 `.pdxnext.bak` 备份，自有库同语义按 gameId 写；EU5 / CS2 无独立路径列，空操作。**规划必须从原始仓储读**（`PlaySetRepositoryRouter.RawFor` 解析出的 sqlite 实现）：Router 的读边界已经把旧盘路径换成新路径，从它读会误判「无需写回」，库里的旧路径永远修不掉。后台入口 `PathReconciliationService.RunInBackgroundAsync` 在冷启动游戏发现完成、游戏库 / Mod 库刷新、修 mod 路径后触发，先 `AppServices.InvalidateLibrarySnapshotAndCaches()` 让库快照与扫描缓存一起失效再对账。
- **启动前对齐加载文件**：官方启动器可能在我们不参与时按它自己那份陈旧库写坏 `content_load.json` / `dlc_load.json`（2026-12-02 真机：20 条路径指到不存在的 `D:\app\Steam`）。全部启动入口经 `AppServices.CreateLaunchRequestAsync`，先跑 `ModPathReconciler`（激活播放集范围），再跑 `ActivePlaySetLoadFileWriter.EnsureAlignedAsync`：读现有加载文件，与 `PlaySetEditor.BuildLoadFileContent(..., relocator)` 重算的期望值用 `PlaySetEditor.CompareContent` 比对，**只在有差异时原子重写**（幂等）。任一步失败只 Warn，不阻断启动。设置里的 `PreferredLaunchExePaths` 同时按文件名找回新 exe 或回落标准 exe。


**Cities: Skylines 的 mod 不走这套**（2026-10-30 实测）：没有 `.mod` 描述符，也没有 `manifest.txt`。
内置 mod 在 `<root>\Files\Mods\<Name>\`（`Source\<Name>.cs` + 可选已编译 `<Name>.dll`），
订阅 mod 原样躺在 `<steamapps>\workshop\content\255710\<publishedFileId>\`（85 个目录：45 个含 `.dll`、
42 个含 `.crp` 资产、2 个重叠、0 个两者皆无），由游戏内 Colossal Mods Domain 枚举加载，
开关状态存在游戏自己的 `.cgs` 设置里。详见 §11.1。

## 6. 主题

安装目录素材：<root>\launcher\assets\（CK3/V3）、<root>\assets\（Stellaris）、<root>\Launcher-assets\（PA）。

theme-settings.json 结构：{appIcon:{appIconPath}, appTaskbarIcon:{appIconPath}, background:{backgroundImage}, logo:{imagePath}, button:{backgroundImage,color,fontSize,fontWeight,fontPath,textShadow}, buttonHover:{color,...}, modsPlaceholder:{imagePath}, newsPlaceholder:{imagePath}}。
颜色是 hsla(H, S%, L%, A) 或 #RRGGBB，**必须自己转换**。

三层解析：联网缓存 → 安装目录 → 内置占位。
联网只覆盖 6 个键：appIcon / appTaskbarIcon / background / logo / button（button.backgroundImage）/ buttonFont（button.fontPath）；颜色 / 悬停色 / 字号 / 字重 / 阴影**永远**取安装目录的 theme-settings.json。
（官方 `getAssets` 有 12 个素材描述符，多出 buttonHover / buttonDisabled / buttonText 三组背景图与字体；本项目暂只实现上述 6 个，其余仍按安装目录渲染。）

**按钮渲染语义（2026-10-27 修正，之前一直理解错）**：`button.color` 是**文字色**（官方 schema 原文 `Color of font on element`），底色只由 `button.backgroundImage` 提供；`buttonHover.color` 是悬停时的文字色。代码里这两个字段叫 `ThemeSpec.ButtonTextColor` / `ButtonHoverTextColor`（旧名 `ButtonColor` / `ButtonHoverColor` 已废弃 —— 旧名会诱导后人继续把它当底色）。

官方尺寸 `min-width: 14.5rem` × `height: 4.1667rem` = **232×66 px**（按 16px 根字号）；背景默认 `background-size: auto 4.1667rem`（高固定 66.7px、宽自动、可重复），图自然高 >66px 时改成 `background-size: 100%`。本项目简化为 `Stretch=Fill` 一次铺满 —— 不裁掉 V3 那种带金珠边框的图。

状态语义：悬停 `filter: brightness(115%)`（本项目用 8% 白色叠加层，不改 Button.Background）、按下 `transform: scale(.85)`（`CompositeTransform`）、禁用 `opacity: .8 + grayscale(100%)` 且 `pointer-events: none`（本项目用 55% 透明 + 40% 文字色 + `IsEnabled=false`）。

未实现：`localizedImages`（play / resume / getStarted 各三态的整图按钮，**实测 4 个已装游戏都没用**）、`buttonDisabled` / `buttonText` 素材、`height`、`effect3dDisabled`、`hoverAnimationDisabled`。

合并顺序：联网缓存命中某键就用缓存文件，未命中回落安装目录；`ThemeSpec.Source` 三态 —— 有任意缓存 → OnlineCache、否则安装目录有任意图 → InstallDir、否则 BuiltInPlaceholder。

## 7. 联网主题子系统

POST https://api.paradox-interactive.com/metadata/graphql ，**匿名**，body：
{"operationName":"GetMetadata","query":"query GetMetadata($gameIds: [ID]) { games(ids: $gameIds) { id name themeSettings { appIcon appTaskbarIcon background button { backgroundImage color fontName fontPath fontSize fontWeight textShadow } buttonHover { backgroundImage color fontName fontPath fontSize fontWeight textShadow } buttonDisabled { backgroundImage color fontName fontPath fontSize fontWeight textShadow } buttonText { backgroundImage color fontName fontPath fontSize fontWeight textShadow } logo } alternativeExecutables { label { en zhhans } exeArgs exePath } browserDlcUrl browserModUrl dlcPath exeArgs exePath formatVersion } }","variables":{"gameIds":["ck3"]}}
headers：Content-Type: application/json、User-Agent: ParadoxLauncher/<ver>、x-pdx-launcher-version: <ver>。

返回的图片 URL 形如 https://metadata-assets.paradox-interactive.com/ck3/launcher-background-image-623e232b92afa1cbb5a8（**无扩展名**，Content-Type 不可信 —— 必须按 magic bytes 判型）。

缓存：<程序目录>\data\theme-cache\<gameId>-<assetKey>-<urlHash8>.<ext>（**绝不写 P社的 cache 目录**）。
`<urlHash8>` = 素材 URL 的 SHA-256 前 4 字节小写十六进制（8 个字符）。文件名带 URL hash 是有意为之：新版本换了图 → URL 变 → 文件名变 → BitmapLoader / WinUI / FontLoader 里以路径为键的图片与字体缓存自动失效，不需要额外的失效通知。
索引：同目录 `<gameId>.assets.json`，记录每个键的 url / fileName 与 `lastCheckedUtc`（**主题的「上次检查时间」只写这里，不写 settings.json**）。
TTL **24 小时**（86,400,000 ms）；URL 未变且文件存在时发 `If-None-Match` / `If-Modified-Since` 条件请求，304 只推进检查时间、不重写文件。扩展名/文件名变化时删除同一键的旧文件。
下载：流式写 <target>.part → 原子改名；失败/取消删 .part 并保留旧图；并发 2；可取消。
白名单域名：metadata-assets.paradox-interactive.com、store.steampowered.com、api.paradox-interactive.com、braze-images.com（官方公告图，见 7.3；**只放行主域，子域一律拒绝**）。
magic：PNG 89 50 4E 47、JPEG FF D8 FF、GIF "GIF8"、SVG 含 "<svg"、字体 00 01 00 00 / "OTTO"（CFF OpenType）/ "true"、WOFF wOFF、WOFF2 wOF2。拒绝 <256 B 或 >40 MB（阈值一路下调：4 KB → 1 KB → 256 B。官方 cache 实测 ck3-buttonBackgroundImage 3,818 B、stellaris 4,495 B、**cities_skylines-buttonBackgroundImage 仅 361 B**（IHDR 8×50 + 单个 IDAT + IEND，结构完整），都是合法 PNG；阈值必须低于 361 B，否则 CS1 的主题刷新永远停在「部分失败」并每 10 分钟重试）。

实测：代理 127.0.0.1:7890 可用，HTTP 200，Content-Length 1851934 恰好等于本机 victoria3-background 字节数；**下载速度 ~10 KB/s**（1.8 MB 约 2 分钟）。

### 7.1 代理配置（`data\settings.json`）

| 键 | 取值 | 说明 |
| --- | --- | --- |
| `proxyMode` | `"direct"` / `"system"` / `"manual"` | 缺省（旧配置）时按 `proxyUrl` 是否有值推断：有→`manual`，无→`direct`。额外一步：启动时若该键为空且 `proxyUrl` 也为空、探测到可用系统代理，应用会把它写成 `system` 并落盘；显式 `direct` 与旧配置的 `proxyUrl` 都不会被改写 |
| `proxyUrl` | `"http://127.0.0.1:7890"` | 只在 `manual` 下使用；缺 scheme 自动补 `http://`，两端引号会被去掉 |

- `direct`：不构造代理，环境变量与 WinINET 设置都不读。
- `system`：读 `HKCU\Software\Microsoft\Windows\CurrentVersion\Internet Settings` 的 `ProxyEnable`(`dword` 1/0)、`ProxyServer`、`ProxyOverride`、`AutoConfigURL`。
  `ProxyServer` 支持单值 `host:port`，也支持 `http=a:1;https=b:2` 分号写法（取 `http` 那一份，两侧不同会提示）。
  `ProxyEnable=0` 或没配时回落 `http_proxy` / `https_proxy` / `all_proxy`（含全大写）；检测到 `AutoConfigURL` 一律直连（.NET 不执行 PAC）。
- `manual`：只用 `proxyUrl`；只接受 `http`/`https`，SOCKS 与其它 scheme 会直连并写日志原因。
- `ProxyOverride` 的 `<local>` 映射成 `WebProxy.BypassProxyOnLocal`，其余项转成锚定正则（`*`→`.*`、其余字符转义）交给 `WebProxy.BypassList`。
- 地址里带 `user:pass@` 时解析成 `NetworkCredential` 交给 `WebProxy.Credentials`；handler 另外设 `DefaultProxyCredentials = CredentialCache.DefaultCredentials` 以应对 407 质询。

未安装游戏的封面：https://store.steampowered.com/api/appdetails?appids=<id> → header_image / capsule_imagev5，缓存 theme-cache\steam-store-thumbnails\<appid>，TTL 7 天。

### 7.2 DLC 简介（可选联网）

Victoria 3 的 `*.dlc.json` 自带 `description.en`，本地即可显示；**CK3 / Stellaris 的 `*.dlc` 完全没有简介字段**（已核对全部 25 + 31 个文件），要显示简介必须联网：

    GET https://store.steampowered.com/api/appdetails?appids=<steam_id>&l=<language>
      → data.short_description（为空时退 detailed_description 并去 HTML）→ 压空白、截断 400 字
      → success:false（已下架 / 区域不可用，例如 Stellaris 的 447680）与解析失败都写空文本做负缓存

`l=` 由界面语言推出（`SteamStoreLanguage.FromUiLanguage`）：中文界面 `schinese`，英文界面 `english`。**必须一个 appid 一次请求**：`appids=A,B` 逗号批量会 400 且 body 为 `null`；也不要加 `filters=`——`filters=short_description` 会 200 但 `data` 整个缺失，等于把简介写成负缓存。

缓存 `<程序目录>\data\dlc-descriptions.json`（`CacheVersion = 2`）：

    {
      "version": 2,
      "lastFailureUtc": null,
      "languages": {
        "schinese": { "<steamId>": { "text": "...", "fetchedUtc": "2026-10-27T03:00:00+08:00" } },
        "english":  { ... }
      }
    }

- **按商店语言分桶**：切界面语言不会把另一种语言的文本当成自己的缓存，也不会互相覆盖。
- v1 的扁平 `entries` 读到后自动迁移进 `schinese` 桶并回写一次（`MigrateLegacyEntries`）。
- 正缓存天数由设置项 `dlcDescriptionCacheDays`（1..365，默认 **7**）在每次调用时传入，**不落进缓存文件**——改天数立即对下一次读取生效。
- 并发 3（`MaxConcurrentRequests`）；首批网络错误即 `abort` 放弃本批，并写 `lastFailureUtc`，30 分钟内不再联网（`FailureBackoff`）。
- 过期条目先进结果再后台刷新（先用旧文本渲染）；空文本（下架/解析失败）同样按正缓存天数做负缓存，重启前不会重复请求。
- 失败只影响简介显示，不挡住列表；设置页「联网获取 DLC 简介」关闭后只用本地描述 + 已有缓存。

UI：DLC 列表左侧固定 208×117 缩略图（尺寸写死在 Border 上，文字多长都不会被压小），右侧标题（最多 2 行）+ 简介（次要色，最多 2 行，无简介时整行折叠，ToolTip 显示全文）。

### 7.3 官方公告（Braze content cards，可选联网）

官方启动器底部那几张公告卡不是本地资源，而是 Braze content cards：

    GET https://api.paradox-interactive.com/communication/braze/contentcards/<gameId>?distributionPlatform=<platform>
      → 顶层按 slot 分组：{ "main": {...}, "secondary-1": {...}, "secondary-2": {...} }

- `distributionPlatform` 来自 `launcher-settings.json` 的 `distPlatform`（缺省 `pdx`；Steam 版通常为 `steam`）。不同平台必须使用不同缓存，避免把官方给独立版的卡片显示给 Steam 版。
- slot 名与顺序固定为 `main` → `secondary-1` → `secondary-2`（对应官方渲染常量 `MAIN` / `SECONDARY1` / `SECONDARY2`）。旧格式 slot 下是 `contentGroups[]`；官方 2026 新版返回 `contentCards[]`，卡片字段为 `title` / `description` / `imageUrl` / `url` / `weight` / `extras` / `filter`，`contentItems` 也可能是对象而非数组（`Object.values` 语义）。
- 每组 `settings.visible.from` / `visible.until`（ISO 8601）限制时间窗，`settings.weight`（缺省 1）决定同 slot 内优先级：**取当前时间可见且 weight 最大的组，同 weight 取先出现的**；组内按顺序取第一条有内容的 `contentItems[]`（官方每 slot 上限 8 条）。
- 条目内容在 `contentItems[0].content`：`title` / `text` 可能是字符串，也可能是 `{en, zhhans, ...}` 的多语言对象（**优先 `en`，没有 en 就取任意语言**；实测官方标题/正文均为空串，卡片只有图）；`image.src`（也接受 `cacheSrc`、`backgroundImage` 里的 css `url(...)`）；`link` 可能是字符串或 `{href}`。
- 四个字段（title / text / image / link）全空的条目视为不存在 —— 该 slot 等于没有公告。

实测（2026-10）：`ck3` / `stellaris` / `eu5` / `hoi4` / `imperator_rome` / `aow4` 返回 200 且有内容；`victoria3` / `eu4` / `millenia` / `cities_skylines_2` 返回 **404**（顶层也可能是 `{}`）。CK3 三 slot 各 1 组，`visible.from`=2024-01-01、`until`=2099-12-31（等同常显），`contentType`="image+button"，`secondary-2` 的 link 是深链 `pdxlaun://accountonboarding`。

主页渲染对齐官方 `.news`：三块固定尺寸的**纯图块** —— main 451×230、两个 secondary 各 246×230，间距 21；圆角 4、外圈 1px 黑 40%（`#66000000`）+ 内圈 1px 白 10%，**没有内层卡片、没有内边距**；悬停叠 50% `#131724` 遮罩；只有 `title` 非空时才在左下角叠 24px 白字 + 180° 底部渐变（正文不渲染，官方也不渲染）。图用 WinUI `Image` + `UniformToFill` 等价实现 CSS `background-size:cover`。多卡轮播的进度段叠在卡内底部（官方 `.slick-dots` 用负偏移），**不占额外高度**，卡片始终保持 451/246×230。

新版扁平卡片的 `extras` 过滤口径与官方一致：`game`（逗号分隔 gameId）、`distributionPlatforms`、`sections`、`numberOfLauncherStarts` / `minNumberOfLauncherStarts` / `maxNumberOfLauncherStarts`，以及 `filter.owns` / `filter.and` / `filter.or`（DLC id 同时认 PopsId 与 Steam appid）。可见卡片按 `weight` 做加权随机选组，随机源可注入自检；旧格式仍按最大 weight 选组。

缓存（数据目录，`PdxDataRoot`）`news-cache\news-cards.json`：`{version: 2, entries: {<gameId>:<platform>: {fetchedUtc, lastFailureUtc, lastImageFailureUtc, items: [...]}}}`；图片落在同目录 `images\<md5(url) 小写十六进制>.<ext>`（**用整条 URL 的 MD5，不用接口里那个会随内容变的 hash 段**，命中即复用，不重下）。旧 version 1 缓存直接丢弃重建。

- TTL **15 分钟**；HTTP 404 视为「该游戏没有公告」并写空条目做**负缓存**（同样 15 分钟），不算错误、不告警。
- 失败（网络 / JSON / IO）保留上次内容并记 `lastFailureUtc`，**30 分钟内不再重试**；失败只影响公告区，主页其余部分照常。
- 公告图（`braze-images.com`）在部分网络下直连不可达，所以单张图限时 **8 秒**：超时即视为图片域不可用，本轮**不再尝试剩余图片**（避免每张都干等）；此时**不推进 `fetchedUtc`**（15 分钟 TTL 不生效），只写 `lastImageFailureUtc`，**5 分钟后自动重试**补图。图没取到的卡都是纯图卡（标题/正文为空）→ 主页按空卡隐藏，图补齐后自动出现。
- 图片快速失败（404 / 域名不在白名单 / magic 不识别）只丢那一张图，其余照常，仍按成功缓存 15 分钟。
- 设置页「联网获取官方公告」关闭后**绝不发起任何请求**，只读本地缓存；没有缓存就整块隐藏公告区。
- 主页内容区右键为公告专用强刷：越过 TTL 与失败退避重新请求，仍复用已下载图片；不重载主题、播放集与存档。
- 深链 `pdxlaun://` 不交给浏览器（不是 http/https）：卡片**不置灰**（官方卡也没有禁用态），点击时在公告区下方弹一行「当前版本暂不支持跳转」的提示。
- 已知限制：GIF（main 图是 .gif）只显示首帧 —— `BitmapImage` 不播放动画。

## 8. 启动

    exePath 绝对化 = Path.GetFullPath(Combine(InstallRoot, launcherSettings.exePath))
    cwd          = Path.GetDirectoryName(exePath)          // exe 自己所在目录
    args         = --pdx-launcher-session-token <token> --paradox-account-userid <userId>
                   + launchRequest 的额外参数 + launcherSettings.exeArgs
    启动方式     = detached，stdio 全部不重定向（stdin/stdout/stderr 都不捕获）

官方启动前会先写加载文件（我们改为 UI 里显式保存时写，启动时读当前状态）。

--continuelastsave 只在 isGameContinued 时加；官方启动日志实测上述凭据必须位于最前。

## 9. dlc_signature（默认不写）

md5( pad255(normalizedMachineId) + 按 name 排序的每个 dlc.rawBytes + "DontStealMyGamePlz__WINNERS_DONT_USE_DRUGS__DONT_COPY_THAT_FLOPPY\0" ) → 32 位小写 hex，UTF-8 **无换行无 BOM**。
normalizedMachineId = MachineGuid（HKLM\SOFTWARE\Microsoft\Cryptography\MachineGuid，本机 96e94400-f07f-440d-9979-6a1e82468b15）经"每字符后插 NUL"变换（72 字符），再 Buffer.alloc(255).write()。
已用 Stellaris 验证可复现：812abb4563023f364077c823548eb05b。CK3 的盘上值无法复现（历史版本写的）⇒ **默认不写**，只在设置页提供"手动重算"按钮。

## 10. 文件归属

| 文件 | 谁写 | 启动必需 |
| --- | --- | --- |
| dlc_load.json / content_load.json | **启动器** | **是** |
| dlc_signature | 启动器 | 仅 Steam/PDX DRM 校验 |
| game_data.json | 启动器 | 否（游戏不读） |
| continue_game.json | **游戏** | 否（启动器只读，用于"继续游戏"展示） |
| pdx_settings.txt | 双方 | 否（游戏自建） |
| mods_registry.json | 旧启动器 | 否（只读遗留） |
| playsets.json（EU5） | **游戏** | 否（官方启动器从不写） |

## 11. Prison Architect（支持等级：仅启动）

本机实测（F:\SteamLibrary\steamapps\common\Prison Architect，appid 233450）：

- `Launcher\launcher-settings.json`：gameId `prison_architect_pc_console`、formatVersion **1**、exePath `../Prison Architect64.exe`、
  exeArgs `["--launched-from-launcher"]`、dlcPath `"./"`、gameDataPath `%USERPROFILE%/AppData/Local/Introversion/Prison Architect`。
- 游戏数据目录（gameDataPath）在本机**不存在**（游戏从未启动过），也没有 `launcher-v2.sqlite`。
- 本体 exe 内**没有** `content_load` 字样 ⇒ 它不读启动器写的加载文件。
- 安装目录下**没有任何** `*.dlc` / `*.dlc.json` ⇒ DLC 只由 Steam 授权控制，扫目录无意义。
- mod 走 `gameDataDir\mods\<name>\manifest.txt`（复数 mods 目录），与 PDX 的 `<gameDataDir>\mod\*.mod` 不同构。

⇒ 结论：**只负责启动**。启动器不读它的 sqlite、不写加载文件、不扫 DLC 目录；
播放集 / Mod / DLC 由游戏本体管理（游戏内 MOD 菜单 / Steam 创意工坊），UI 上对应导航项置灰。

## 11.1 Cities: Skylines（支持等级：仅启动）

本机实测（F:\SteamLibrary\steamapps\common\Cities_Skylines，appid 255710）：

- `launcher-settings.json` **在安装根**（无 `launcher` 子目录）：gameId **`cities_v2`**、formatVersion 1、
  exePath `Cities.exe`、gameDataPath `%LOCALAPPDATA%/Colossal Order/Cities_Skylines`、
  themeFile `LauncherAssets/theme-settings.json`、browserDlcUrl `https://store.steampowered.com/dlc/255710`，
  还带两个启动器专用开关 `steamWorkshopDisabled` / `steamModsMigrationDisabled`（本启动器**不解析**）。
- **没有 `dlcPath`** ⇒ 读取层按 `"./"` 兜底，DlcPath 落到 settings 所在目录（= 安装根）。
- 身份归一：官方内部 id 是 `cities_v2`，但 Paradox 元数据 API、`GameSteamAppIds`、`SteamWorkshopGames`
  都只认 `cities_skylines`。`KnownGames.CanonicalizeGameId` 在发现阶段折过去；
  **公告接口反过来只认原始 id**（实测 `contentcards/cities_v2` → 3 张卡，`contentcards/cities_skylines` → `{}`），
  由 `KnownGames.GetNewsFeedGameId` 单独兜住，缓存键也用它。
- 本体不读加载文件：全安装 229 个 dll/exe + 64 个 >60 MB 大文件流式扫
  `content_load` / `enabledMods` / `disabledDLC` / `enabledUGC` / `dlc_signature` / `Addons` **全部 0 命中**。
- 安装目录下**没有** `*.dlc` 文件 ⇒ 扫目录无意义；DLC 归属纯靠 Steam 授权（`ColossalNative.dll` 导出
  `IsDLCInstalled` / `GetDLCCount` / `IsDlcAvailable` / `RegisterDlcIdMapping`）。
- mod 由游戏内 **Colossal Mods Domain** 加载（`Cities_Data\Managed\ColossalManaged.dll`）：
  枚举 `*.dll` 反射找 `IUserMod` / `ILoadingExtension` / `IThreadingExtension` 并实例化，
  `Source\*.cs` 运行时用 Roslyn 编译；路径是 `Files\Mods\`（内置）与
  `F:\SteamLibrary\steamapps\workshop\content\255710\<publishedFileId>\`（订阅，**不复制**，
  通过 `ColossalNative.dll` 的 `Workshop::GetSubscribedItems` / `GetSubscribedItemPath` 走 `ISteamUGC`）。
  开关状态存在游戏自己的 `modsSettings` / `.cgs` 与 PlayerPrefs 键（`disableMods` / `noWorkshop`）。
- 补丁可行：`steam_api64.dll`（239184 B，x64）就在安装根，`Cities.exe` 无 SteamStub/DRM，
  `ColossalNative.dll` 运行时 `LoadLibrary("steam_api64.dll")`（不在导入表）⇒ 放入 loader + `cream_api.ini` 即生效。
  `cream_api.ini` 的 CS1 区块 94 条已覆盖商店 79 个已发售 DLC，仅缺 4771370/4771380/4771390
  三个 `release_date: "Coming soon"` 未发售条目。

⇒ 结论：**只负责启动**，理由与 Prison Architect 不同（这里不是 schema 问题，而是本体压根不读加载文件）。

## 12. 本启动器数据根目录（`PdxDataRoot`）

- 规则：**全部软件数据都在程序目录下**，不写 `%LOCALAPPDATA%`。解析顺序：
  `<exe 目录>\data-root.txt`（文件里写一行绝对路径，逃生口）→ `<exe 目录>\data` →
  `<exe 目录>\..\PdxNext-data`（程序目录不可写时）；全不可写仍返回 `<exe 目录>\data`，
  由上层降级（日志退化成 Debug.WriteLine），**绝不回退 C 盘**。
- 布局：`data\pdxnext.sqlite`（**自有库，唯一事实源**，见第 20 节；settings / session / 六份缓存索引全在库里）、`data\logs\pdxnext.log`、以及只放图片的目录 `data\theme-cache\`、`data\news-cache\`、`data\mod-cache\`、`data\image-cache\`、`data\workshop-info\`。
- `data\workshop-info\` 是「创意工坊」页的信息与图片缓存（索引 + 封面 + 详情截图，见 §19）；页面只认本地路径（`XamlImage.FromPath`），下载失败就留占位图标。
- **已废弃、启动时自动清理**：`data\workshop-covers\`（旧封面根，改路径后遗留）与 `data\online-mod-covers\`（已回退的 Mod 库在线视图遗留），以及工坊详情 `shots\` 下 `shot_NN` 形式的旧命名截图。清理由 `src/PdxLauncher.Core/Storage/LegacyCacheCleaner.cs` 在 `App.xaml.cs` 的 `ComposeServices` 里跑一遍（幂等、失败只记 Warn），见 §19.7。
- `settings.json` 里与游戏选择有关的两项（2026-10-28 新增，向后兼容，缺省即走默认规则）：`lastGameId`（如 `"ck3"`）、`lastGameInstallRoot`（安装根绝对路径，游戏搬库后仍能认回）。写入时机只有「用户切游戏」，由 `AppServices.SelectGame` 调 `SaveSettingsDeferred()`；启动时 `GameSelection.Select(games, lastGameId, lastGameInstallRoot)` 按「双命中 → 仅 gameId → 仅安装路径 → 可管理内容 → 可支持 → 第一项」的顺序挑。
- 迁移：首次启动若目标 `data` 里既没有 `settings.json`（也没有库内 `settings` 键）也没有 `.migrated-from-localappdata`，
  就把旧 `%LOCALAPPDATA%\PdxNext` 的 settings / dlc-descriptions / theme-cache / news-cache / mod-cache
  **复制**过来（不搬 logs、永不删源、已存在的文件跳过）。设置页「程序数据目录」卡片显示绝对路径并提供「打开目录」；
  旧 C 盘数据的自动迁移仍保留，但手动清理入口已移除。
- 复制落地后由 `LegacyJsonImporter` 把这些 JSON **入库**并把原文件改名成 `<名>.migrated.bak` 留档（见 §20.4）。
- 发布：`publish.cmd` 覆盖 `dist\PdxNext` 与暂存目录前都会把 `data` 搬到 `*.__data__`，发布后搬回。

## 13. 界面档位（背景显示方式 / Mod 缩略图大小）

`data\settings.json` 里两个纯显示档位，都只影响 UI 渲染；不认识的值经 `Normalize` 回退到默认档，不会报错。

| 键 | 取值 | 缺省回退 | 作用 |
| --- | --- | --- | --- |
| `backgroundDisplayMode` | `cover` / `fill` / `fullBlur` / `fullPlain` / `center` | `cover` | 整窗背景（`ShellBackgroundRect` + `ShellBackgroundBrush`）的铺图方式 |
| `modThumbnailSize` | `small` / `medium` / `large` | `medium` | Mod 库 / Mod 页左侧缩略图边长：32 / 48 / 72 DIP |

背景五档 → `ImageBrush` 的换算（`src/PdxLauncher.App/Services/BackgroundDisplayModeCatalog.cs:55-70`，AlignmentY 一律 `Center`）：

| 档 | 中文名 | Stretch | AlignmentX | 模糊铺底层 | 视觉 |
| --- | --- | --- | --- | --- | --- |
| `cover` | 覆盖（默认） | UniformToFill | Left | 无 | 铺满整窗，超出部分左对齐裁掉 |
| `fill` | 填充 | Fill | Center | 无 | 强行拉伸铺满，比例失真 |
| `fullBlur` | 完整（模糊底） | Uniform | Center | 有（`ShellBackgroundBlurRect`，96 px 宽解码后拉伸） | 完整图居中，空白处用同一张模糊图补，无纯色边 |
| `fullPlain` | 完整（纯色边） | Uniform | Center | 无 | 完整图居中，空白处露出 `PdxWindowBackgroundBrush` 底色 |
| `center` | 居中（原始像素） | None | Center | 无 | 1:1 原始像素居中，超出窗口的部分裁掉 |

- 整窗遮罩（`ShellScrim`，含标题栏顶部渐隐带）只在有背景图时才有意义；是否显示由「背景遮罩」开关决定（默认关，关 = 主页背景图原样显示），高对比度模式始终保留。
- 内容页灰纱（`PdxPageVeilBrush`）恒定：深色主题 #991B1B1F / 浅色主题 #99FFFFFF / 高对比度纯黑，保证背景图上的正文可读；主页 XAML 用 `Background="Transparent"` 保持无纱。内容宿主底色恒透明（高对比度黑），不受开关影响。
- 切档**不重新解码大图**，只改 `ImageBrush` 的 Stretch / 对齐；`fullBlur` 首次需要模糊铺底时才懒加载那 96 px 的副本。
- 设置页改档立即重画（`MainWindow.OnBackgroundDisplayChanged` 派发到 UI 线程），重启后从 settings.json 恢复。

Mod 缩略图：`ModThumbnailSizes.Pixels()` 返回 DIP（32 / 48 / 72），XAML 里按系统缩放换算；150% DPI 实测行高 55 / 72 / 108 px。联网缩略图缓存（`mod-cache\mod-thumbnails`）与档位无关，只受缓存天数与尺寸上限约束。

导航顺序固定为：当前游戏 → 播放集 → Mod 库 → DLC → 游戏库（`MainWindow.xaml:157-205`，AutomationId `navHome` / `navPlaySets` / `navModLibrary` / `navDlc` / `navLibrary`），设置入口固定在左下角（`navSettings`）。


## 14. 界面语言与多语言文案（i18n）

界面文案全部来自 `src/PdxLauncher.App/Strings/<language>/<area>.json`，**代码里不再手写界面文字**（日志与注释仍用中文，不进文案表）。

- 语言只有两档：`zh-CN`（简体中文，默认）与 `en-US`（English）。`data\settings.json` 的 `uiLanguage` 缺失或为 `null` 表示**跟随系统**（系统 UI 语言是 `zh*` 就用中文，其余用英文）；写了不支持的值按 `zh-CN` 处理。
- 启动时在 `App.OnLaunched` 里 `ComposeServices()` 之后、任何页面 XAML 加载之前 `Localizer.Instance.Apply(...)`；设置页改语言**立即生效，不需要重启**。
- 只改 `CultureInfo.DefaultThreadCurrentUICulture`，不动 `CurrentCulture`（数字/日期格式不跟着变）。

区域文件（键前缀 = 文件名，各区域键集在两种语言之间必须完全一致）：

| area | 覆盖范围 |
| --- | --- |
| `common` | 通用按钮/状态（确定、取消、关闭、清空、复制路径、`{0} 天`、`{0} 个文件`…） |
| `settings` | 设置页全部卡片（主题 / 代理 / 界面 / 启动 / 数据 / 程序数据目录 / Mod 缩略图 / 缓存 / 危险区）与下拉选项说明 |
| `shell` | 外壳：导航项、窗口置顶、版本号、播放集保存/校验错误 |
| `home` / `library` | 当前游戏页与游戏库 |
| `mods` / `modlib` | Mod 页与 Mod 库页 |
| `dlc` | DLC 页 |

生成流程：

    dotnet build PdxLauncher.sln -c Release -m:1              # 源生成器读取 resw 并生成 Localizer 属性
    python src/PdxLauncher.Localization.Generator --check    # 只校验：键集一致 + 值合法 + 生成结果最新（不过期）
    bash tools/build-app.sh             # 先跑生成器再 dotnet build（Windows 控制台需 PYTHONIOENCODING=utf-8 否则中文输出乱码）

- 生成物**不落盘**：`src/PdxLauncher.Localization.Generator` 在编译期把每个 resw 资源映射成一个 `Localizer` 只读属性（`AppName`）与一个 `Keys.Xxx` 常量（ViewModel 里 `T(Keys.Xxx, args)` 用）；切换语言时换 `ResourceContext` 并对每个键发一次 `PropertyChanged`，XAML 全部用 `{x:Bind L.Xxx, Mode=OneWay}` 绑定。
- 值里允许 `{0}`/`{1}` 占位（两种语言的占位序号必须一致）；不允许首尾空格、不允许空值；段名只能是小写字母开头的标识符片段。
- ViewModel 继承 `LocalizedObservableObject` 即可在切语言时自动给自身公开属性补发通知（`Localizer` 只存**弱引用**，不会钉住已关闭页面的 ViewModel）；需要重算缓存文本的覆盖 `Relocalize()`。
- 代码里拼出来的文案（InfoBar、对话框、状态栏）不要存成品字符串：存 `(key, args)` 再 `T(...)`，否则切语言后残留旧语言。

## 15. 缓存管理与可清理范围

设置页「缓存」卡片列出五行，每行显示 `<占用字节>，<文件数>`、路径与「清空」按钮；标题栏汇总给出总占用，并提供「刷新统计」与「清空全部缓存」。占用是**每次进入设置页/点刷新时现算**（`CacheStorage.Measure(fileSystem, documents, key, folderPath)`：库内 JSON 的字节数 + 图片目录递归求和），不做后台跟踪。

索引 JSON 已经搬进自有库（见 §20），磁盘上只留下纯图片，所以每行都是「**库键** + **图片目录**」两段。清空动作先删库键再删目录。

| key | 库键 | 图片目录 | 清空动作 |
| --- | --- | --- | --- |
| `theme` | `cache:theme-assets:<gameId>`（每个游戏一条） | `data\theme-cache`（元数据下发的背景/字标，见第 7 节） | 先删全部 `cache:theme-assets:*`，再删整个目录；下次启动按 TTL 重新拉取 |
| `news` | `cache:news-cards` | `data\news-cache`（公告图） | 删缓存键与公告图目录，并丢弃内存副本 |
| `modThumbnails` | `cache:mod-thumbnails` | `data\mod-cache`（缩略图文件） | 清索引表后删索引键与图片目录 |
| `dlcDescriptions` | `cache:dlc-descriptions` | —（无图片） | 删缓存键；内存里的负缓存随之失效 |
| `images` | —（纯磁盘） | `data\image-cache`（DDS 转好的 PNG，见第 16 节） | 删整个目录并丢掉内存索引；下次打开 DLC / Mod 页自动重建 |
| `translations` | `cache:translations` | —（无图片） | 删缓存键；译文重新拉取 |

- 创意工坊页另有两条索引（`cache:workshop-info` + `cache:workshop-pages`），归在「清空全部缓存」里一并删，不单独占一行。

- 清理是**尽力而为**：文件被占用/无权限时只写 Warn 日志，界面提示「清理失败」，不会抛到 UI。
- 清理后立即重算该行与总计；状态栏给出「已清空 <行名>，释放 <大小>」。
- 「清空全部缓存」需要二次确认（自绘 `ConfirmOverlay` 浮层，取消在左、确认在右），只删上表五个位置，**不动** `pdxnext.sqlite` 里的 `settings` / `session` / 播放集与 mod 表、`logs`、游戏安装目录与存档。
- 这五行与「Mod 缩略图缓存天数」「DLC 简介缓存天数」相互独立：清空不会改设置，改设置也不会立刻删已有缓存（过期判定在读取时进行）。

## 16. DDS 图像（EU5 的 DLC / mod 缩略图）

WinUI 的 `BitmapImage` **解不了 DDS**，而 EU5 的 DLC 缩略图全是 `thumbnail.dds`：

| 位置 | 真机实测 |
| --- | --- |
| `<install>\game\dlc\<pack>\thumbnail.dds` | 4 个已装 DLC：D008/D015/D017 为 **500×500、未压缩 BGRA8**（`pfFlags=0x41`，掩码 `R=0x00FF0000 G=0x0000FF00 B=0x000000FF A=0xFF000000`，pitch=2000，9 级 mip）；D009 为 **128×128、DXT5(BC3)**（`pfFlags=0x4`，8 级 mip）。`D000_shared`（hidden）为 128×128；数据均从偏移 **128** 开始，mip 链紧密排列、无行填充 |
| `<install>` 抽样 400 个 `.dds` | DXT5(BC3) 327、DXT1(BC1) 51、`DX10/dxgiFormat=98`(BC7) 2、未压缩 20 |
| mod | 22 个 EU5 工坊 mod **22/22 都有 `.metadata\thumbnail.png`**（7.6 KB–920 KB，512×512 或 100×100；个别文件扩展名是 `.png` 但内容实为 JPEG，WinUI 按内容嗅探仍能显示），只有 **6 个**在 mod 根目录另有 `thumbnail.png` 副本；`.metadata/metadata.json` 的可选键是 `picture`（13/22 带，值多为 `thumbnail.png`，相对 `.metadata` 目录）。解析规则见 §5 |

DDS 头偏移（小端）：`0` magic(`DDS `) / `4` size=124 / `8` flags / `12` height / `16` width / `28` mipCount / `76` pfSize=32 / `80` pfFlags / `84` fourCC / `88` rgbBitCount / `92..104` RGBA 掩码；`fourCC == "DX10"` 时另有 20 字节扩展头（`128` dxgiFormat）。

### 16.1 解码库 `src/PdxLauncher.Imaging`

纯托管、零 NuGet（PNG 编码用 BCL `System.IO.Compression.ZLibStream`），可在离线自检里跑：

```csharp
bool ok = DdsImage.TryReadInfo(bytes, out DdsImageInfo info);      // 只读头：宽高 / 格式 / mip / 数据偏移与长度
DdsDecodeResult r = DdsImage.Decode(bytes, maxDimension: 512);     // 只解 mip0，默认不抽稀
DdsDecodeResult f = DdsImage.DecodeFile(path);
byte[] png = DdsImage.EncodePng(r.Pixels);                          // PixelBuffer(Width, Height, Rgba32)
```

支持：BC1/BC2/BC3（DXT1/3/5）、BC4/BC5、BC7（mode 0..7，表与算法移植自 Richard Geldreich `bc7enc_rdo`，MIT/公有领域）、未压缩 32bpp（BGRA8/RGBA8/BGRX8）与 24bpp。**明确失败**（返回中文 `Error`，从不抛）：ASTC、BC6H、浮点格式、数组/立方体/3D 纹理、mip 不连续、数据截断。

### 16.2 显示链路

1. `DlcCatalog` 的同目录缩略图候选顺序含 `.dds`；`ModThumbnailResolver` 的图片扩展名也含 `.dds`。
2. `src/PdxLauncher.App/Services/ImageArtCache.cs`：把 DDS 用上文的库解成 RGBA，再编码 PNG 落到 `data\image-cache\<hash>.png`（`hash = SHA-256(路径小写 + 长度 + mtime + PolicyVersion)`），内存里记住「源路径 → PNG 路径」。解码上限 1024 边长、源文件上限 64 MB、并发 2。
3. 列表页在**建行之前** `PrewarmAsync(...)`：`DlcViewModel` / `ModLibraryViewModel` / `ModsViewModel`。因为缩略图列是 `x:Bind ... Mode=OneTime`，行创建后再转 PNG 不会刷新。
4. `XamlImage.FromPath` 遇到 `.dds` 就换成缓存 PNG；还没转好时返回 `null`，`FallbackImage` 显示占位图标（不会闪错图）。
5. DLC 卡片的图片框固定 208×117（16:9）。本地缩略图是横图（280×160）时用 `UniformToFill` 填满；Steam 头图（460×215）和 EU5 的 500×500 方图用 `Uniform` 完整显示——方图若填满会被上下各裁约 22%，盾徽/建筑只剩中间一条。EU5 行优先联网取 Steam `header_image`，本地方图只作离线兜底（`DlcRowViewModel.FillsImageBox` / `NeedsSteamArtwork`，`DlcViewModel.FillArtworkAsync`）。

### 16.3 自检与清理

- `tests/PdxLauncher.Checks/DdsChecks.cs`：头解析、未压缩 BGRA8/24bpp、BC1/BC3、BC7 mode1/mode6、各类拒绝路径，外加一张真机 `thumbnail.dds`（500×500）。`PlaysetJsonChecks` 另有「png 优先于 dds / 只有 dds 时选中 dds」两条。
- 缓存清理见第 15 节的 `images` 行：删 `data\image-cache` 并丢弃内存索引，下次打开 DLC / Mod 页重建。

## 17. PDX Mods 平台 API 与 CS2 的 `playset_config.json`

这套协议**没有公开文档**，来源有三处：官方 Electron 启动器 `app.asar` 里 `modsApi` / `accountApi` 的逐字核对、本机 curl 实测（2026-10-27），以及官方 `PDX.SDK.dll` 的反编译。

**2026-11 起直接使用官方 SDK**：PdxNext 已把 `PDX.SDK.dll` 连同 `PDX.SDK.Contracts` / `PDX.SDK.Network` / `External` 一起随仓提交到 `sdk/pdx/`，运行时由 `PdxLauncher.Core.PdxSdk.PdxSdkHost` 直接调用（登录态订阅、下载、PGP 验签、播放集缓存都交给它）。反编译参考在 `docs/PDX-SDK/`。

下文的 HTTP 表仍保留，因为它描述的是「匿名浏览」那一半：`PdxModsClient` 仍用纯 HTTP 做搜索/详情，不要求登录，也不依赖 SDK。

SDK 的落点与关键配置（照 Skyve 的 `WorkshopService.Initialize()`）：

| 项 | 值 |
| --- | --- |
| `DiskIORoot` | `<dataRoot>\pdxsdk\<Paradox userId>`（SDK 自己的 `database.json`、缓存） |
| `Mods.RootPath` | `<gameDataDir>\.cache\Mods`（必须与游戏/Skyve 共用，否则播放集不互通） |
| `Environment` / `Ecosystem` | `Live` / `Steam` |
| `Mods.UsePatching` | `true` |
| `DefaultHeaders.User-Agent` | `PdxNext/<version>` |
| 会话复用 | 把 `PdxSession` 的 `SessionToken`/`RefreshToken` 写进 `<DiskIORoot>\database.json`，再 `Account.Startup()` |

`database.json` 是 SDK 的明文会话缓存（字段 `SessionToken` / `RefreshToken` / `TrustLevel` / `Namespace` / `UserId` / `LoggedIn` 等）；本启动器自己的会话仍由 `PdxSessionStore` 用 DPAPI 保护，登出/切换账号时同步删除这份镜像。


### 17.1 端点与鉴权

| 用途 | 方法与 URL | 是否需登录 |
| --- | --- | --- |
| 搜索 / 浏览 | `POST https://api.paradox-interactive.com/mods` | 否 |
| 详情 | `GET https://api.paradox-interactive.com/mods?modId=<id>&os=windows&arch=x64` | 否 |
| 登录 | `PUT https://api.paradox-interactive.com/accounts/sessions/launcher-v2` | 否 |
| 续期 | 同上，body 换成 `{"renewal":{"token":"…"}}` | 携带 refresh token |
| 账号资料 | `GET https://api.paradox-interactive.com/accountdetails` | 是 |

- 鉴权头**不是** `Bearer`，而是把整段 JSON 塞进 `Authorization`：`{"session":{"token":"<SessionToken>"}}`。
- 登录头同样是 JSON：`{"hawk":{"email":"…","sha256(password+salt)":"…","rememberMe":true}}`。那个键名**就是** `sha256(password+salt)` 这 20 个字符，写错服务端判为缺字段。
- 密码哈希：`lower(hex(sha256(password + "64DC4DC6508F4A9D823179D4D99DB4EE")))`。盐是协议的一部分，不是机密。
- 401/403 一律当作凭据错误，**不区分**「邮箱不存在」与「密码错」（避免账号枚举）。

### 17.2 搜索请求体

```json
{
  "gameNames": ["cities_skylines_2"],
  "orderBy": "desc",
  "sortBy": "best",
  "pageSize": 24,
  "page": 0,
  "states": ["published"],
  "searchQuery": "可选，仅关键词非空时发"
}
```

- `sortBy` 白名单（400 报文里逐字列出）：`activationOrder` / `created` / `displayName` / `popularity` / `rating` / `updated` / `best`。
- **`activationOrder` 只在 `onlyInstalled` 场景可用**，普通搜索传它必 400 → 界面的排序枚举故意不含它。
- `pageSize` 实测 200 仍可用；客户端防御性 clamp 到 `[1, 200]`。
- `searchQuery` 官方启动器**不发**，但服务端支持（实测 `Traffic` → 994 条）。这是本启动器比官方桌面端强的一处。
- CS2 全量已发布 mod：**27,364**（`totalCount`，2026-10-27 实测）。

### 17.3 响应结构

搜索：顶层 `{ totalCount, mods: [...] }`（**不是数组**）。每个 mod 的关键字段：

| 响应字段 | 映射到 `PdxModsSummary` | 备注 |
| --- | --- | --- |
| `modId` | `ModId` | 数字字符串，如 `"163638"` |
| `displayName` | `DisplayName` | 缺失时回落 `name` |
| `author` | `Author` | |
| `shortDescription` | `ShortDescription` | |
| `requiredVersion` | `GameVersion` | 形如 `1.6.*` |
| `userModVersion` | `UserModVersion` | |
| `modVersion` / `latestVersion` | `Version` | |
| `rating` / `ratingsTotal` | `Rating` / `RatingsTotal` | |
| `installedCount` | `Subscriptions` | 注意字段名是 installedCount，不是 subscriptions |
| `updated` / `latestUpdate` | `UpdatedOn` | ISO 8601 带 Z |
| `creationDate` | `CreatedOn` | |
| `displayImagePath` | `CoverUrl` | 全 URL，指向 `modscontent.paradox-interactive.com` |
| `tags` | `Tags` | 字符串数组 |

详情：顶层 `{ result, modDetail: {...} }`。`modDetail` 里额外有 `longDescription`、`changelog`、`screenshots[].image`、`externalLinks[].{url,type,displayName}`、`metadata.size_in_memory`（字符串形式的字节数）、`enabled`（是否已装）。

**`os` / `arch` 是必填的**：缺了返回 400，报文 `Mod is corrupted or chosen operating system is not supported`。

### 17.4 错误映射

客户端一律转成 `AppResult` + `ErrorKind`，不把英文串抛给界面：HTTP 0 → `Io`，401/403 → `Unauthorized`，404 → `NotFound`，400 → `Invalid`，其余 → `Io`；JSON 解析失败 → `bad-json`。

### 17.5 CS2 的 mod 状态文件（`{gameDataDir}\.cache\Mods\`）

本机实测路径：`%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\.cache\Mods`。

| 文件 | 内容 |
| --- | --- |
| `playset_config.json` | 播放集与 mod 启用状态，**游戏本体直接读**，是权威来源 |
| `playset_config_lock.json` | 官方启动器的写锁；存在且未过期时我们不许写 |
| `playset_sync.json` | 本地播放集 id ↔ 后端数字播放集 id 的映射 |
| `pdx_mods_cache.json` | 已安装 mod 的元数据缓存（显示名、版本、封面 URL、依赖） |
| `mod_directory.json` | mod 根目录登记（`pdx_mods` / `local`） |
| `pdx_mods\<modId>_<version>\` | 已落地的 mod 本体 |

`playset_config.json` 结构：

```json
{
  "playsets": [{
    "id": "c6b32019-...",
    "isOffdisk": false, "isImmutable": false, "isAutoSorted": false,
    "createdAt": "...", "modifiedAt": "...", "modifiedWith": "Cities: Skylines II",
    "presentation": { "name": "20250512", "thumbnailUrl": null },
    "mods": [{ "source": "pdx_mods", "sourceId": "74238", "sourceVersion": "37", "isEnabled": true }]
  }],
  "activePlaysetId": "c6b32019-...",
  "configVersion": 1
}
```

与 Clausewitz 系（sqlite 播放集）的三个本质差异，全部由 `PlaysetConfigDocument` 吸收：

1. 播放集自带真 GUID（`id`），不需要像 EU5 那样从名字哈希。
2. mod 项只有 `source + sourceId`，**没有位置字段 —— 数组下标就是加载顺序**。
3. `activePlaysetId` 为空时官方**整键删除**，不写 `null`。

写入规则：只改已知节点、未知键原样保留（`JsonNode` 就地改），紧凑 JSON（与 C# 侧 PDX.SDK 一致；官方 Electron 是 2 空格缩进，两种格式彼此都能读）。写前备份，`MaxBackups = 20`，原子替换；写时对 `playset_config_lock.json` 加锁。

### 17.6 一个易踩的坑：`formatVersion=1.1` 不等于 V3

CS2 的 `launcher-settings.json` 写的也是 `formatVersion=1.1`，与 V3 的 `ContentLoadV1_1` **同值**。若按 `formatVersion` 推断加载文件格式，就会给 CS2 写 `content_load.json` —— 而 CS2 根本不读它，于是「mod 管理管不到天际线 2」。

判定必须走别的信号：`modsCompatibilityStandardConfig` 存在，或 gameId 是 `cities_skylines_2`。实现在 `LoadFileFormat.cs` 与 `ModCatalogRouter` / `PlaySetRepositoryRouter`，判定只发生在这两处。

## 18. Steam 创意工坊（列表 / 详情 / 可用性探测）

2026-10-28 实测，全部**匿名可用、无需 key**。实现：`src/PdxLauncher.Core/Online/SteamWorkshopClient.cs` + `SteamWorkshopHtmlParser.cs`。

### 18.1 列表（HTML + 内嵌 SSR JSON）

```
GET https://steamcommunity.com/workshop/browse/?appid=<appId>&section=readytouseitems
    &browsesort=<trend|toprated|mostrecent|lastupdated|totaluniquesubscribers|textsearch>
    &num_per_page=<n>&p=<1-based>&searchtext=<关键词>&days=<1|7|30|90|180|365|-1>
```

- `browsesort` **只认这五个排序值**（2026-11-03 实测 5 个 appid）：`trend`（最热门）/ `toprated`（最受好评）/ `mostrecent`（最近发行）/ `lastupdated`（最新更新）/ `totaluniquesubscribers`（不重复订阅者总计）。写 `mostupdated` / `mostsubscribed` / `mostpopular` 服务端**不报错、静默回落成 `trend`**（列表与「最热门」逐项相同），所以别按老文档猜参数名。
- 关键词与排序**并存**：`searchtext=` 与 `browsesort=` 可以同时给，服务端照样按 `browsesort` 排序并在 SSR 的 `browse_sort` 里回显。
- `days` 只对 `trend` / `toprated` 有意义；`days=0` 会被当成「不传」（回落成默认 7 天），「发布至今」要用 `days=-1`（Steam 网页自己的 All time 就是 -1）。

- `User-Agent: ParadoxLauncher/1.0` 实测可用；必须跟随重定向（`/workshop/browse` 会 302）。
- 数据在 `<script type="application/json" id="valve-ssr-data">` 里。`parse` 两条路径都要试：
  - `data["props"]["pageProps"]["renderContext"]["queryData"]`（旧样本）
  - `data["renderContext"]["queryData"]`（**现网真实页面**）
- `queryData` 本身是**字符串**，要再 `JsonNode.Parse` 一次；里面是 `{"queries":[{"queryKey":["workshop_browse",...],"state":{"data":{"total_count":N,"total_pages":M,"results":[...]}}}]}`。
- `queries` 里前面可能混着 `AOWarningCookie` 等 `data=null` 的项，取第一个带 `results` 的。
- 条目字段：`publishedfileid`（字符串）、`title`、`short_description`、`preview_url`、`creator`（SteamID64 字符串）、`consumer_appid`、`subscriptions`、`favorited`、`lifetime_subscriptions`、`views`、`time_created` / `time_updated`（Unix 秒）、`file_size`（**字符串**）、`tags[{tag,display_name}]`、`star_rating`（**`-1` 表示无人评分**）、`total_votes`。
- `num_per_page` 上限 50（>50 静默回落 30）；`p` 从 1 开始。

### 18.2 详情（keyless 表单 POST）

```
POST https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/
Content-Type: application/x-www-form-urlencoded

itemcount=1&publishedfileids[0]=<publishedfileid>
```

- **GET 会 405，JSON body 会 400**，必须表单编码 —— 这就是 `IHttpFetcher` 新增 `PostFormAsync` 的原因（原有接口只有 JSON POST）。
- 响应：`{"response":{"publishedfiledetails":[{"title","description","file_size","preview_url","time_created","time_updated","filename",...}]}}`；失败时该数组为空或含 `result: 9`。
- 详情页 `sharedfiles/filedetails/?id=` **没有** SSR JSON，别去刮 HTML。

### 18.3 「这个游戏有没有 Steam 工坊」

```
GET https://store.steampowered.com/api/appdetails?appids=<appId>&filters=categories&cc=us&l=english
```

判定：`{"<appId>":{"success":true,"data":{"categories":[{"id":30,"description":"Steam Workshop"},...]}}}` —— 分类里出现 `Steam Workshop` 才算有工坊。实测：CK3(1158310)/V3(529340)/Stellaris(281990)/HOI4(394360)/CS1(255710)/EU5(3450310)/EU4(236850)/PA(233450) 有；**CS2(949230) 没有**（它的 `workshop/browse` 也会 302 回 `/workshop`）。

**appId 从哪来**：优先用安装信息里的 `GameInstallation.SteamAppId`（读 Steam `appmanifest` 才有）；独立启动器/独立版读不到时，退回内置映射表 `src/PdxLauncher.Core/Online/GameSteamAppIds.cs`（ck3 / stellaris / hoi4 / eu4 / victoria3 / cities_skylines_2 / cities_skylines / eu5 / prison_architect_pc_console）。解析入口：`WorkshopSourceChooser.ResolveAppId(int? steamAppId, string? gameId)`。

**双路兜底**：`appdetails` 网络失败或 JSON 坏掉时，不判「没有工坊」，改为抓 `workshop/browse` 落地页并用 `SteamWorkshopHtmlParser.Parse` 判定（有 SSR 列表 → 有工坊；CS2 那种 302 到 `/workshop` 的空落地页 → 没有）。两路都失败才返回 `steam-workshop-probe-http`，页面按「Paradox Mods + 探测失败」降级。结果按 appId 内存缓存。

### 18.4 白名单

`OnlineHosts` 里新增两个精确主机（禁子域）：`steamcommunity.com`、`api.steampowered.com`。`images.steamusercontent.com`（封面图 CDN）与 `store.steampowered.com` 原本就在。`XamlImage` 只认本地文件，封面仍要先经 `AssetDownloader` 落到 `data\workshop-info\steam\` 或 `data\workshop-info\pdx\`（见 §19）。

**2026-12-05 追加**：放行 `steamuserimages-a.akamaihd.net`（Akamai 时代的老用户内容 CDN）。
工坊详情页的画廊原图与部分正文配图仍指向这里，真机日志里 30 条「素材域名不在白名单内，拒绝下载」
全部是它；不放行会让详情图片墙成片空白。`RequestThrottle` 给它配了与
`images.steamusercontent.com` 同档策略（4 并发 / 100 ms / 冷却 5–30 分钟）。只放行精确主机，不做子域通配。

### 18.5 订阅 / 安装状态（Steamworks 宿主子进程，keyless 网页拿不到）

上面 18.1–18.4 三路网页接口**都只能看公开数据**：某个条目有多少订阅、描述是什么，但拿不到「当前账号订阅了哪些」「装没装」「要不要更新」「本地是否禁用」。这些只有 Steamworks 自己的 `ISteamUGC` 知道，必须以游戏的 appId 调 `SteamAPI_Init`。

实现：`src/PdxLauncher.Core/Steam/SteamWorkshopHostOperation.cs`（原生绑定）+ `SteamHostRunner.cs`（子进程入口）+ `src/PdxLauncher.App/Services/SteamHostClient.cs`（起进程）。**一次查询一个短命子进程**，子进程退 Steam 立刻除名（原因见 `DEVELOPMENT.md` 的「已知限制」第 9 条）。

```
PdxLauncher.App.exe --steam-host workshop-subscribed --api <steam_api64.dll> --appid <appId>
PdxLauncher.App.exe --steam-host workshop-batch --api <dll> --appid <appId> --request <base64 json>
PdxLauncher.App.exe --steam-host workshop-state --api <dll> --appid <appId> --fileid <id>
```

`workshop-batch` 的 `--request` 是 `WorkshopBatchRequest(Op, Ids, Flag)` 的 camelCase JSON 再 base64：`Op` ∈ `state` / `disable` / `enable`（`WorkshopBatchOps`），`Ids` 最多 512 条。

| 用的导出 | 拿到的信息 |
| --- | --- |
| `GetNumSubscribedItems(false)` + `GetSubscribedItems` | 当前账号在该 appId 下订阅的全部工坊 id（上限 4000，超出置 `Truncated`） |
| `GetItemState` | `EItemState` 位：Subscribed(1) / Installed(4) / NeedsUpdate(8) / Downloading(16) / DownloadPending(32) / DisabledLocally(64) |
| `GetItemInstallInfo` | 磁盘占用、安装目录名、安装时间 |
| `GetItemDownloadInfo` | 已下载 / 总字节（算得出百分比） |
| `SetItemsDisabledLocally(ids, n, bool)` | 工坊层的「订阅但本地禁用」，和退订是两件事 |

位映射只在 `src/PdxLauncher.Core/Steam/WorkshopItemStateBits.cs` 一处，产出 `WorkshopInstallState`（`IsSubscribed` / `IsInstalled` / `IsDownloading` / `NeedsUpdate` / `IsDisabledLocally` / `IsDownloadPending` / `SizeOnDisk` / `Folder` / `BytesDownloaded` / `BytesTotal`）。

**`GetItemState` 返回 0 不能当成「确定没订阅」**：子进程刚 Init、Steam 还没把订阅集合同步过来时也会是 0。所以 `ReadStateDetail` 在 `raw == 0` 时返回 `WorkshopInstallState.Unknown`（null ≠ false），只有订阅动作确认（`ReadStateForConfirm`）才把 0 当「确实没订阅」。前端的未知态由 `WorkshopStateText.Resolve` 映射成不显示徽标。

**缓存**：`src/PdxLauncher.Core/Online/WorkshopStateCache.cs`，内存、TTL 60 秒、按 appId 分桶，不落盘（状态变化太快，落盘没意义且要处理失效）。Mod 库页与创意工坊列表页共用 `src/PdxLauncher.App/Services/WorkshopStateReader.cs` 的「缓存 → 子进程 → 失败退旧快照」三段逻辑；列表页把状态填入 `WorkshopRowViewModel.SteamState`，界面只在缓存过期时才起一次子进程。详情页改订阅后都会立刻 `Invalidate` 再重载，避免返回列表时看到最长 60 秒的旧徽标。

**字节数怎么展示**：`GetItemDownloadInfo` 的 `BytesDownloaded` / `BytesTotal` 经 `WorkshopStateText.Resolve` 一并带回（`WorkshopStateBadgeInfo`），文案由 App 侧 `SteamStateBadgeFormatter` 用 `ModSizeText` 格式化——徽标显示「Steam 下载中 42% · 1.2GB/4.5GB」，详情页显示「下载中 42% · 已下载 1.2GB / 4.5GB」。总量为 0（Steam 还没给出）时退回只有百分比的短文案，排队中（`DownloadPending`）本身没有字节数，只显示「排队中」。

**降级**：宿主不可用（没有 `steam_api64.dll`、Steam 没运行、设置里关掉了）时，详情页仍回退 `WorkshopSubscriptionReader` 读 `steamapps/workshop/appworkshop_<appid>.acf`（只有 subscribed / installed 两个布尔），Mod 库页与创意工坊列表页则整列不显示 Steam 状态。

### 18.6 发布请求的扩展字段（`workshop-publish`）

发布同样走宿主子进程，请求体是 `ModPublishRequest` 的 camelCase JSON 再 base64，放在 `--request`：

```
PdxLauncher.App.exe --steam-host workshop-publish --api <steam_api64.dll> --appid <appId> --request <base64 json>
```

```jsonc
{
  "appId": 1158310,
  "publishedFileId": null,          // null = 新建条目（走 CreateItem + 法律协议检查）
  "contentPath": "D:\\mods\\MyMod",
  "previewPath": "D:\\mods\\cover.png",   // 主封面，单张
  "title": "……",
  "description": "……",
  "changeNote": "……",
  "tags": ["Gameplay"],
  "visibility": 0,                  // 0 公开 / 1 仅限好友 / 2 隐藏 / 3 非公开
  "contentDescriptors": [2],        // 1 裸露 2 暴力血腥 3 仅限成人色情 4 频繁裸露 5 常见成人内容
  "previewPaths": ["D:\\mods\\a.png", "D:\\mods\\b.png"],
  "previewVideoIds": ["dQw4w9WgXcQ"],
  "localizations": [{ "language": "schinese", "title": "……", "description": "……" }]
}
```

| 字段 | 落到哪个导出 | 约束 |
| --- | --- | --- |
| `visibility` | `SetItemVisibility(handle, uint)` | `ERemoteStoragePublishedFileVisibility` 四档，越界被宿主拒绝 |
| `contentDescriptors` | 先对 1..5 逐个 `RemoveContentDescriptor`，再 `AddContentDescriptor` | 1..5，越界跳过；全删后重建是为了让「取消勾选」生效 |
| `previewPaths` | 先 `RemoveItemPreview(handle, 0)` 反复删到 false，再 `AddItemPreviewFile(handle, path, 0)` | 单张 **< 1 MB**（Steam 硬限制）；最多 8 张；`ModPublishLimits` |
| `previewVideoIds` | `AddItemPreviewVideo(handle, id)` | 只支持 YouTube，`YouTubeVideoId.TryParse` 认 watch / youtu.be / embed / shorts / live / 裸 ID |
| `localizations` | 主提交成功后，每语言一次 `StartItemUpdate` → `SetItemUpdateLanguage` → `SetItemTitle/Description` → `SubmitItemUpdate` | 最多 12 种；**不重设 content / preview / visibility / tags / 描述词**；单语言失败不中断 |

`localizations` 为什么必须逐语言提交：`SetItemUpdateLanguage(handle, language)` 的语言是**绑定在 update handle 上的**
（官方文档原文：「设置标题的语言并提供将在此次项目更新中使用的描述」），一个 handle 只能承载一种语言，
所以 N 种语言必然是 N 轮「起 handle → 设语言 → 设标题/描述 → 提交」。UI 侧因此对齐 Steam 客户端的
「编辑标题与描述」对话框：表单上只有**一个**语言下拉 + 标题 + 描述，默认 english；切语言时把当前文本写进
该语言的槽位（`Dictionary<string, ModLocalizedText>`）再载入目标语言，提交时只取「非 english 且填了标题」的那些。

`ModPublication`（本地发布记录）额外保存同一批字段，供再次打开上传页时回填；旧记录只有 `public: true|false`，
读取时由 `EffectiveVisibility => Visibility ?? (Public ? Public : Private)` 兼容（0 / 2 两档，与改造前行为一致）。

宿主总超时 = `PublishTimeout × (1 + min(语言数, 12))`，见 `SteamHostRunner.RunPublish`。

### 18.7 发布结果回到界面时的展示（纯 App 侧，无新增数据格式）

发布协议本身没变，但界面呈现有三条约定（真机反馈后定下，见 HANDOFF §0.72）：

- **徽标 ≠ 副标题**：列表行右侧徽标只显示状态短文案「已发布」（`modstudio.rowPublishedShort`，经
  `ModStudioRowViewModel.PublicationBadgeText` 计算后绑定）；带工坊 id 的「已发布 · {0}」
  （`modstudio.rowPublished`）只用于副标题 `SubtitleText` 与详情面板的「发布状态」行。
  原因：`Localizer.Format(key)` 在 `args` 为空时**原样返回模板**，把带占位符的键直接绑到 XAML 会在界面上
  打出字面的 `{0}`；`LocalizationBindingChecks` 现在扫描所有 `{x:Bind L.Xxx}` 并断言模板里没有 `{n}`。
- **按钮说了就不再挂同义徽章**：同一个原则也适用于工坊详情页的订阅卡 —— 已订阅时按钮文案就是「取消订阅」，
  所以「已订阅」徽章与成功反馈行都删掉了（`WorkshopDetailInstalled` / `WorkshopDetailSubscribeOk` /
  `WorkshopDetailUnsubscribeOk` / `WorkshopDetailSteamSubscribeHintOn` 四个键一并移除）；订阅只报失败，
  而且失败文案属于当前 mod，`ResetForLoad` 必须清空 `StatusText`，否则切 mod 会串到下一个详情页。
  `WorkshopDetailSubscribeCardChecks` 守这两条。
- **上传面板的出口**：`Pane` 的三个值（Detail / Create / Upload）互斥，发布**成功**、**取消**、以及
  **在上传页切换选中的 mod** 都会回到 `Detail`；只有发布**失败**留在 `Upload`，以保留表单与错误信息供重试。
  页面是 `NavigationCacheMode="Required"`，实例常驻，所以复位必须写在视图模型里（`PublishAsync` 的取消分支、
  `OnSelectedRowChanged`），不能指望离开页面时自动清状态。
- **详情面板只有一个标题**：mod 名（`SelectedName`，Title 样式）。原先顶部还有一个「Mod 详情」小标题，
  与它重复，已删除（`modstudio.detailTitle`、`modstudio.backToDetail` 两个键一并移除）。

### 18.8 描述文本的格式与长度（BBCode + UTF-8 字节上限）

工坊条目的标题 / 描述**不是 Markdown、也不是 HTML**，而是 Steam 社区方言的 BBCode（协议里就是一段原文，
`ISteamUGC::SetItemDescription` 存什么、页面就渲染什么）。我们的处理分三层：

**一、长度按 UTF-8 字节判**（`ModPublishLimits`，`src/PdxLauncher.Core/Steam/SteamHostProtocol.cs`）：

| 字段 | 上限 | 依据 |
| --- | --- | --- |
| 标题 | 128 字节（`MaxTitleBytes`） | `sdk/public/steam/isteamremotestorage.h:52` `k_cchPublishedDocumentTitleMax = 128 + 1` |
| 描述 | 8000 字节（`MaxDescriptionBytes`） | 同文件 `:53` `k_cchPublishedDocumentDescriptionMax = 8000` |
| 更新说明 | 8000 字节（`MaxChangeNoteBytes`） | 同文件 `:54` `k_cchPublishedDocumentChangeDescriptionMax = 8000` |

`Utf8Length(string?)` 用 `Encoding.UTF8.GetByteCount`；`TryValidateTitle` / `TryValidateDescription` /
`TryValidateChangeNote` 返回 `false` 并带一段「实际字节 / 上限 / 一个汉字按 3 字节算」的文案。
拦截点有三处：`ModStudioViewModel.PublishAsync`（给用户看）、`SteamWorkshopHostOperation.Publish`
与 `SubmitLocalizationCore`（防绕过 UI 的调用）。**注意**：判的是字节不是字符，40 个汉字就已经 120 字节。

**二、BBCode → `MarkdownDocument`**（`src/PdxLauncher.Core/Text/SteamBbCodeParser.cs`）：

- 块级：`[h1]`–`[h6]` → `MarkdownHeading`；`[hr]`（含 `[/hr]`、`[hr/]`）→ `MarkdownRule`；
  `[code]`（可带 `=lang`）→ `MarkdownCodeBlock`；`[quote]` / `[quote=作者]` / `[spoiler]` → `MarkdownQuote`（嵌套上限 4）；
  `[list]` / `[olist]` → `MarkdownListItem`（按 `[*]` 切条目，可嵌套一层）。
- 行内：`[b]/[i]/[u]/[s]/[strike]` → `MarkdownStyledInline`；`[url=地址]文字[/url]` 与 `[url]地址[/url]` →
  `MarkdownLinkInline`；`[img]URL[/img]` → `MarkdownImageInline`；`[previewyoutube=ID]` →
  `MarkdownImageInline("https://img.youtube.com/vi/<ID>/0.jpg")`；`[code]…[/code]` → `MarkdownCodeInline`；
  `[noparse]…[/noparse]` → 原文；词首的裸 `http(s)://` 链接也会被识别（句末标点剔除）。
- **不认识的 `[…]` 原样保留**：正文里真实存在 `[1.13]` 这类方括号内容，不能一刀切。
- `MaxInputLength = 20000`，超出后 `IsTruncated = true`（与 `MarkdownParser` / `HtmlDescriptionParser` 一致）。

产出的 AST 与详情页共用：上传页的「预览（读者看到的样子）」直接把它交给 `Controls/MarkdownView`；
详情页在拿不到物品页 HTML 时也走这条（`WorkshopDetailViewModel` 的兜底分支），因此不会再出现
`[hr]`、`[olist]` 这类标记直接漏到界面上的情况。

**三、去标记的两份实现合一**：`PdxLauncher.App/Services/WorkshopText.ToPlainText` 现在只是委托
`PdxLauncher.Core/Text/WorkshopHtml.ToPlainText`。后者用**白名单**正则
（`\[/?(?:previewyoutube|strike|spoiler|noparse|olist|list|quote|code|h[1-6]|hr|b|i|u|s|\*)(?:=[^\]]*)?\]`
与 `\[/?(?:url|img)(?:=[^\]]*)?\]`），长标签排在短标签之前（否则 `[s]` 会把 `[spoiler]` 拦腰截断），
**绝不使用 `\[[^\]]*\]`**。

补充：`HtmlDescriptionParser` 现在把 Steam 渲染出的 `<hr>` 也映射成 `MarkdownRule`（之前该标签被静默丢弃）。


### 18.9 「我发布的条目」与真实可见性（`workshop-mine` / `workshop-mine-detail`）

**匿名 Web API 看不见隐藏条目。** 对隐藏 / 仅限好友 / 私密 / 提交未完成的条目，`POST ISteamRemoteStorage/GetPublishedFileDetails/v1/` 回的是

```json
{"response":{"result":1,"resultcount":1,"publishedfiledetails":[{"publishedfileid":"3832809800","result":9}]}}
```

`EResult 9 = FileNotFound`。**它不区分「真的没有」和「藏起来了」**，所以「查不到」不能当「不存在」。要看自己的隐藏条目，只能走本机 Steam 客户端的登录态：

| 动词 | 参数 | 原生调用 | 结果记录 |
| --- | --- | --- | --- |
| `workshop-mine` | 无 | `ISteamRemoteStorage::EnumerateUserPublishedFiles(unStartIndex)`（回调 **1312**） | `SteamHostMineResult` |
| `workshop-mine-detail` | `--fileid <id>` | `ISteamRemoteStorage::GetPublishedFileDetails(id, 0)`（回调 **1318**） | `SteamHostMineItemResult` |

- 枚举 50 条一页（`OwnPageSize = 50`）翻页，上限 `SteamHostMineResult.MaxItems = 1000`，超出置 `Truncated`；`Total = -1` 表示没读成。
- `SteamHostMineItemResult.Visibility` 取 `ERemoteStoragePublishedFileVisibility`（0/1/2/3），**`-1` = 没读到**，与「Steam 说是公开」必须分得开。
- 枚举只回 id，**不回标题**（原生接口如此），所以「从我的 Steam 条目里选」列表里显示的是 id；要标题得对每条再跑一次 `workshop-mine-detail`。
- 结构体封送尺寸：`RemoteStorageEnumerateUserPublishedFilesResult_t` → **416**（原生 412，尾部按 8 对齐）；
  `RemoteStorageGetPublishedFileDetailsResult_t` → **9760**（`char[8000]` 描述缓冲是大头，别凭直觉往小了写）。
  三个 `bool` 必须 `[MarshalAs(UnmanagedType.I1)]`，否则 C# 默认 4 字节 bool 会把后面的 `char[1025]` 整体错位。
- 访问器候选 `SteamAPI_SteamRemoteStorage_v016` … `v013`；RemoteStorage 绑定失败**不阻断** init（发布走的 UGC 接口照常可用）。

`ModPublication` 追加 `int? SteamVisibility = null`：

| 值 | 含义 |
| --- | --- |
| 0 | 公开 |
| 1 | 仅限好友 |
| 2 | 私密（只有作者本人能看到） |
| 3 | 非公开（知道链接可见，不出现在列表与搜索） |
| null | 未核实（老记录，或绑定 / 发布时没能从 Steam 读回） |

**两套可见性字段不能混用**：`Visibility` 是「提交时想设成什么」（意图，可能早已在网页上被改过），
`SteamVisibility` 是「Steam 现在说是什么」（事实，只在读回详情时写）。`EffectiveVisibility` 仍按意图回填上传表单，
行文案按事实判断：`IsUnlisted => SteamVisibility is 1 or 2 or 3`、`IsPubliclyVisible => SteamVisibility is null or 0`。

绑定语义（`ModStudioService.BindWorkshopItemAsync`）：硬性前提只有「本地目录存在 + id > 0」；读详情失败**不阻断**绑定
（Steam 没开 / 没登录 / 缺导出时手填 id 仍可绑定，`SteamVisibility` 留 null → 文案显示「已发布 · {id}」而不是「未公开」）。
发布记录键不变（`modstudio.publish.<gameId>.<sha256(path)[..16]>`），所以「绑定已有条目」与「上传」写的是同一行记录。

## 19. 创意工坊信息缓存（`data\workshop-info\`）

给创意工坊列表/详情做「同一 id 复用」的本地缓存。实现：`src/PdxLauncher.Core/Online/WorkshopInfoCache.cs`。

### 19.1 目录

```
data\workshop-info\
  workshop-info.json                     # 索引（原子写）
  steam\<id>.<ext>                       # Steam 封面
  pdx\<id>.<ext>                         # PDX 封面
  shots\steam_<id>\shot_<fnv>.{png|jpg|gif}   # 详情截图（正文配图与顶部图片墙共用）
```

封面文件名是 `{来源}/{id}`（不含扩展名，扩展名由 `AssetDownloader` 按 magic bytes 决定）；
截图文件名是 `shot_` + **URL 的 FNV-1a 32 位哈希**（8 位小写 hex），不是列表序号——
同一张图在顶部图片墙和正文里因此指向同一个文件，也不会因为「上次这一序号是别的图」而串图。

### 19.2 索引

```json
{
  "entries": {
    "steam:2216623537": {
      "source": "steam",
      "id": "2216623537",
      "gameId": "ck3",
      "name": "Renovatio",
      "author": "76561198145098971",
      "rating": 5.0,
      "ratingsTotal": 266,
      "subscriptions": 7664,
      "updatedUtc": "2026-10-05T00:00:00+00:00",
      "sizeBytes": 2372600000,
      "coverUrl": "https://images.steamusercontent.com/...",
      "coverFileName": "steam\\2216623537.jpg",
      "coverFetchedUtc": "2026-10-28T05:10:00+00:00",
      "detailText": null,
      "detailScreenshots": null,
      "detailFetchedUtc": null,
      "fetchedUtc": "2026-10-28T05:10:00+00:00"
    }
  }
}
```

- 键是 `source:id`；`source` 取 `steam` / `pdx`（大小写不敏感，统一小写落盘）。
- 写入是「合并」语义：`Upsert` 用非空新值覆盖，旧的非空字段保留（列表只刷到部分字段也不会把详情/封面信息抹掉）。
- 序列化参数与 `ModThumbnailCache` 一致：`WriteIndented` + `camelCase` + `WhenWritingNull` + `UnsafeRelaxedJsonEscaping`，走 `IFileSystem.WriteAllTextAtomic`。
- 索引损坏（JSON 坏 / IO 失败）记 Warn 并当作空索引，下次写入重建，不阻塞页面。

### 19.3 生命周期

| 内容 | 复用条件 |
| --- | --- |
| 列表条目字段 | 永久（每次列表请求 upsert 覆盖） |
| 封面文件 | 文件存在即复用（`TryGetCachedCover` 返回绝对路径，交给 `XamlImage`） |
| 详情（长描述/截图） | `detailFetchedUtc` 在 7 天内 |
| 断网回退 | 列表请求失败时 `Snapshot(source, gameId)` 按 `updatedUtc` 降序回填 |

清空：设置 → 缓存 → 「创意工坊 mod 信息」→ `WorkshopInfoCache.Clear()`（删索引 + 目录，`Count` 归零）。

### 19.4 与 Steam 列表参数的关系

排序/时间范围只影响请求 URL，不写进缓存键。「最热门 + 30 天」和「最新更新」看到过的同一 id 共用一条缓存记录。

### 19.5 列表页缓存（只在内存，不落盘）

翻页要快，靠的是进程内的一层「整页」缓存，**磁盘上没有对应文件**：

| 项 | 说明 |
|---|---|
| 类型 | `PdxLauncher.Core.Online.WorkshopPageCache`（单例，挂在 `AppServices.WorkshopPages`） |
| 键 | `来源|游戏ID|搜索词|排序|时间范围天数或 `-`|页码(0 起)`，例如 `steam|ck3||Trend|30|0` |
| 值 | 该页的 `WorkshopInfoCacheEntry` 快照数组 + `totalCount` + `totalPages` + `fetchedUtc` |
| 新鲜期 | `DefaultTtl = 5 分钟`；过期条目仍会立刻显示，同时后台静默刷新 |
| 容量 | 无上限（每页 24–30 条，几百页也只有几十 MB 上限内的字符串引用），换游戏 / 清缓存时 `Clear()` |
| 生命周期 | 进程内；重启后回到「重新抓第一页」 |

覆盖规则：同一键重复 `Set` 直接覆盖；`IsFresh` 只看 `fetchedUtc`，与 `WorkshopInfoCache` 的 7 天详情 TTL / 封面 TTL 互相独立。

### 19.6 封面并发与批量落盘

- 图片并发上限 6（`SemaphoreSlim(6)`）；同一页里已经命中磁盘的封面不再请求。
- `WorkshopInfoCache` 的写盘是「标脏 + 显式 `Flush`」：条目的 `Upsert`/`SetCover`/`SetDetail` 只改内存，全部封面处理完后一次 `Flush()`，避免一页 30 次原子写索引。
- 进程退出 / 设置页清缓存 / 下次查询结束都会 `Flush`，不丢数据。

### 19.6.1 后台补齐（2026-12-05）

列表页的 `FillCoversAsync` **只补当前可见页**，翻页 / 换游戏会 `CancelCoverFill()`，
被取消的下载不会续传 —— 真机上出现过「某一页只补了一半，剩下的永远空着」。
`src/PdxLauncher.App/Services/WorkshopCoverBackfillService.cs` 接管这部分：

| 项 | 规则 |
| --- | --- |
| 任务源 | `WorkshopInfoCache.Snapshot(steam, 当前 gameId)` 里 `CoverUrl` 非空、`TryGetCachedCover` 未命中的条目 |
| 范围 | **只补当前游戏**；换游戏 `Clear()` 后按新游戏重建 |
| 优先级 | 页面用 `RequestPriority(source, ids)` 把本页缺图条目提到队首，其次按快照顺序 |
| 速率 | 每张之间 150 ms（`DefaultInterval`），单轮上限 40 张，不叠加自己的并发（下载器内部 2 并发 + host 闸门 4 并发/100ms） |
| 触发 | 工坊页查询成功后 `StartBackgroundCoverBackfill()`；页面卸载 `StopBackgroundCoverBackfill()` |
| 失败 | 单条失败记 6 小时内存退避（`IsInBackoff`）；连续 3 张失败暂停整轮 10 分钟 |
| 记账 | 与列表/详情共用 `WorkshopImageCache.EnsureCoverAsync`（单飞 + `SetCover`），落盘结果立刻进引用集 |

### 19.6.2 本地 thumbnail.png 优先（2026-12-05）

已安装的工坊 mod 目录里通常就带着封面（实测 Stellaris 263/307、EU4 67、EU5 22/22 个 mod 都有
`thumbnail.png`）。`WorkshopViewModel.ApplyLocalThumbnail` 在建行时（缓存封面未命中之后）先走
`ModThumbnailResolver.Resolve` 找本地图：

- 命中 → 直接绑 `CoverPath`，**不发网络请求**，首帧即有图；
- 本地图**不写 `cover_file`**：它不在缓存目录里，配额清理不会碰它，也不会让「磁盘已有缓存封面」的判定
  指向一个用户可能手动删掉的路径；
- 本地图同样享受 `ThumbnailVariants` 的 96/256 变体（列表 72 DIP 用 96 档）。

### 19.6.3 单一封面落地器（2026-12-05）

`AppServices.WorkshopCovers` 是**唯一**的 `WorkshopImageCache` 实例，列表页 / 详情页 / 后台补齐全部注入它。
先前列表页直连 `IAssetDownloader`，与后台补齐各跑一套：真机上同一 URL 被并发下载两次
（日志里 `3834689425.png` 落了 2 份字节）。统一后按 URL 单飞，一次只落一份。

### 19.6.4 缩略图变体的路径规范化（2026-12-05）

`ThumbnailVariants.GenerateAsync` 曾对**所有**封面生成失败：封面相对名是 `steam/123.png`，
拼出来是 `...\workshop-info\steam/123.png`（混用分隔符），WinRT `StorageFile.GetFileFromPathAsync`
直接抛 `COMException UNABLE_TO_MASK_PATH`，96/256 两档一张也没生成过（安装版日志里已有 25 条）。
现在交给 WinRT 前先 `IFileSystem.GetFullPath`（即 `Path.GetFullPath`）统一成平台分隔符。
修后实测 30 张封面全部产出 `.96.png` / `.256.png`（源图小于 96px 的按「只缩不放」跳过）。

### 19.7 同一张图只存一份

三条规则，实现分别在 `WorkshopInfoCache.TryGetCachedCoverForUrl` 与 `WorkshopImageCache.EnsureScreenshotAsync`：

| 场景 | 规则 |
| --- | --- |
| 封面与截图是同一个 URL | 截图先问 `TryGetCachedCoverForUrl(key, url)`：命中就直接复用封面文件，不再往 `shots\` 下载第二份。Steam 详情页画廊首图常常就是封面本身，实测这类重复占 1.78 MB |
| 同一 URL 出现多次 | 文件名是 URL 哈希，天然幂等 |
| 内容相同但 URL 不同（不同 mod 复用了同一张图） | **不去重**：URL 里带 `ugc/<数字>/<hash>` 路径段，同一张图换 mod 也会换 URL，按 URL 寻址的缓存无法识别 |

### 19.8 遗留缓存清理

改过路径 / 改过命名之后留下的旧文件没有任何入口能删（设置页的缓存卡片只指向现行路径，「清空全部缓存」也只遍历这几行），所以启动时由 `src/PdxLauncher.Core/Storage/LegacyCacheCleaner.cs` 跑一遍：

| 目标 | 由来 |
| --- | --- |
| `data\workshop-covers\` | 创意工坊页早期封面根；2026-10-28 改成统一用 `WorkshopInfoCache.CoverRoot` 后废弃 |
| `data\online-mod-covers\` | 已整体回退的「Mod 库在线视图」封面根 |
| `workshop-info\shots\*_<id>\shot_NN.*` | 截图命名从序号改成 URL 哈希后留下的死文件 |

判定口径：旧命名固定是 `shot_` + 两位数字 + `.`，新命名是 `shot_` + 8 位小写 hex，按「点号落在下标 7」区分。
清理是幂等的：没有可删的东西时不做任何 IO；单项失败只记 Warn 并继续，绝不抛给调用方。

## 20. 自有库 `data\pdxnext.sqlite`

**为什么要有**：官方 `launcher-v2.sqlite` 不是我们的文件（改了要备份、字段随版本变、用户可能压根没装 P 社启动器）。
所以启动器自己维护一份事实源，官方库只在**存在时**作为读源与回写目标。

- 路径：`PdxDatabase.GetDefaultPath()` = `PdxDataRoot.Directory` + `pdxnext.sqlite`（即 `data\pdxnext.sqlite`）。
- 访问层：`src/PdxLauncher.Core/Playsets/SqliteConnection.cs`（P/Invoke `winsqlite3.dll`，不引 NuGet）。
- 封装：`src/PdxLauncher.Core/Storage/PdxDatabase.cs`；建表由 `EnsureSchema()` 用
  `CREATE TABLE IF NOT EXISTS` 幂等完成，版本记在 `meta.schema_version`（当前 `2`）。

### 20.1 表结构（v2）

| 表 | 主键 | 列 |
| --- | --- | --- |
| `meta` | `key` | `value` |
| `settings` | `id`（`CHECK (id = 1)`） | `json`、`updatedAt` |
| `session` | `id`（`CHECK (id = 1)`） | `json`、`updatedAt` |
| `documents` | `key` | `json`、`updatedAt` |
| `mods` | `(gameId, id)` | `displayName`、`dirPath`、`archivePath`、`gameRegistryId`、`steamId`、`source`、`requiredVersion`、`status`、`size`、`subscribedDate`、`thumbnailUrl`、`thumbnailPath`、`tags`、`updatedAt` |
| `playsets` | `(gameId, id)` | `name`、`isActive`、`loadOrder`、`createdOn`、`updatedOn` |
| `playsets_mods` | —（`gameId, playsetId, modId` 唯一） | `enabled`、`position` |
| `playsets_dlcs` | —（`gameId, playsetId, dlcId` 唯一） | `enabled` |
| `workshop_items` | `(source, id)` | `game_id`、`name`、`author`、`rating`、`ratings_total`、`subscriptions`、`updated_utc`、`size_bytes`、`cover_url`、`cover_file`、`cover_fetched_utc`、`detail_text`、`detail_screenshots`（JSON）、`detail_fetched_utc`、`fetched_utc`、`creator_steam_id`、`tags`（JSON）、`views`、`lifetime_subscriptions` |
| `workshop_pages` | `published_file_id` | `fetched_utc`、`payload`（整页 JSON） |

索引：`ix_mods_game`、`ix_playsets_mods(gameId, playsetId, position)`、`ix_playsets_dlcs(gameId, playsetId)`、
`ix_workshop_items_game(game_id, fetched_utc)`、`ix_workshop_items_fetched(fetched_utc)`。

**v1 → v2（2026-11-03）**：工坊条目与工坊分页从 `documents` 的一整段 JSON 改成上面两张真表。
原因：条目 500+、单条详情最大 9 KB，整份序列化每次刷新都要重写几百 KB，且启动时全量反序列化；
真表可以只读写命中的那一行，并按 `fetched_utc` 在 SQL 里淘汰最旧。迁移在 `Open()` 里由
`EnsureWorkshopImport(connection)` 完成，meta 键 `workshop-import-v2` 做幂等闸门：
读旧 `documents` 两键 → 逐条导入 → 删旧行 → 写 `done`；任一步解析失败只 Warn 并保留旧行，下次启动重试。
所有领域表都带 `gameId`，一个库服务所有游戏；跨游戏查询一律被 `gameId` 隔开（自检 `OwnPlaysetRepositoryChecks.CheckGameIsolation` 盯着这条）。

`PRAGMA`：`journal_mode=DELETE`（不产生 `-wal` / `-shm` 两个尾巴文件）、`foreign_keys=OFF`（官方库窄表没有外键，
级联删除由代码显式做）、`busy_timeout=5000`。写一律 `BEGIN IMMEDIATE` + 全局 `SemaphoreSlim` 串行。

### 20.2 为什么 settings / session / 缓存是「一整段 JSON 一行」

读取方本来就是「整份加载 → 内存对象 → 改完整份写回」（`AppSettingsStore`、`PdxSessionStore`、以及主题素材/DLC 简介/新闻/mod 缩略图四个缓存服务仍是这个形态）。
拆成列要重写 `AppSettings` 40+ 字段与嵌套 model，风险远大于收益。
**领域数据（mods / playsets）才用真关系表**，因为要按 `position` 排序、按 `gameId` 过滤、按 `modId` 聚合播放集归属。

`documents` 的键名（`src/PdxLauncher.Core/Storage/IJsonDocumentStore.cs` 的 `JsonDocumentKeys`）：

| 键 | 内容 | 原文件 |
| --- | --- | --- |
| `settings` | `AppSettings` | `data\settings.json` |
| `session` | PDX 账号会话（DPAPI 保护后的密文仍在 JSON 里） | `data\pdx-session.json` |
| ~~`cache:workshop-info`~~ | **v2 起改真表 `workshop_items`**（旧键只在迁移时读一次） | `data\workshop-info.json` |
| ~~`cache:workshop-pages`~~ | **v2 起改真表 `workshop_pages`**（旧键只在迁移时读一次） | `data\workshop-pages.json` |
| `cache:news-cards` | Braze 公告 | `data\news-cards.json` |
| `cache:dlc-descriptions` | DLC 简介（见 §7.2） | `data\dlc-descriptions.json` |
| `cache:mod-thumbnails` | Mod 缩略图索引 | `data\mod-thumbnails.json` |
| `cache:translations` | 译文缓存（引擎 + 目标语言 + 原文 → 译文） | `data\translations.json` |
| `cache:theme-assets:<gameId>` | 主题素材索引（每游戏一条） | `data\<gameId>.assets.json` |

磁盘只保留图片本身（`theme-cache\`、`news-cache\`、`mod-cache\`、`workshop-info\`、`image-cache\`），
索引 JSON 已全部入库。`workshop-info\` 目录（工坊封面/截图）另有一个磁盘配额：
`CoverDiskQuota` 启动时后台扫一轮、每次下载后再防抖扫一轮，超限按「最久没写过」删到目标量。

**2026-12-05 起配额改为按引用保护**：

| 项 | 旧 | 新 |
| --- | --- | --- |
| 上限 / 目标 | 100 / 90 MB | **200 / 180 MB** |
| 删除顺序 | 最久没写过 | 最久没写过的**孤儿文件**；仍被 `workshop_items.cover_file` / `workshop_covers.cover_file` 引用的封面不删 |
| 变体 | 一起删 | 原图的 `.96.png` / `.256.png` 随原图一起保护 |

原因：旧上限在真机上反复触发「已清理 99–125 个文件、释放 29–38 MB」，删掉刚补齐的封面并清空
DB 记账，下次进页面又要重下 —— 后台补齐等于白做。引用集由 `WorkshopInfoCache.ListCoverFiles()`
（背后是 `IWorkshopItemStore.ListCoverFiles()`，一次 `UNION` 查两张表）在每轮清理时重新取。

剩余四个 JSON 文档（主题素材、DLC 简介、新闻卡片、mod 缩略图索引）的写入走
`DebouncedDocumentFile`：500 ms 内多次改只落盘一次，窗口关闭时由 `AppServices.FlushCaches()`
统一 `FlushAll()`。`settings` / `session` 仍是立即写。

### 20.3 备份、迁移、自愈

- **迁移前备份**：`EnsureSchema()` 发现库里已有 `schema_version > 0` 且要升版本时，先把整库复制成
  `pdxnext.sqlite.bak`（失败只 Warn，不阻断启动）。
- **损坏自愈**：`Open()` 打不开或建表抛 `SqliteException` ⇒ 把库改名为 `pdxnext.sqlite.corrupt-<毫秒>` 留供事后分析，
  然后重建一份空库并 Warn。**绝不因为库坏了让应用起不来**（自检 `PdxDatabaseChecks.CheckCorruptDatabaseRecovers`）。

### 20.4 遗留 JSON 入库

`src/PdxLauncher.Core/Storage/LegacyJsonImporter.cs` 在启动早期跑一遍（`App.xaml.cs`）：

1. 按 §20.2 的映射把 `data\*.json` 逐个写进库；
2. 库里**已有该键就不覆盖**（只记 Info），避免把用户新改的设置被旧文件盖掉；
3. 处理成功后把原文件改名成 `<名>.migrated.bak`（保留不删，便于回退）；
4. 最后写 `meta.legacy-json-imported = <毫秒>;files=<N>;imported=<M>`。

上一级迁移链是 `DataRootMigrator`（`%LOCALAPPDATA%\PdxNext` → `data\`，只复制不删源），
再往下才轮到 `LegacyJsonImporter` 入库。两步都幂等。

### 20.5 与官方 `launcher-v2.sqlite` 的双向同步

`src/PdxLauncher.Core/Playsets/LauncherDbProjector.cs` 只治理 sqlite 类格式（`playsets.json` / `playset_config.json` 走原来的仓储，不参与投射）。

| 场景 | 行为 |
| --- | --- |
| 官方库**存在** | 读：先按需 `ImportAsync`（官方 → 自有），再从主库读；写：写主库成功后镜像另一侧 |
| 官方库**不存在** | 只写自有库，并挂 `meta.pending-projection:<gameId>`；**绝不创建 `launcher-v2.sqlite`** |

meta 标记：

| 键 | 含义 |
| --- | --- |
| `imported:<gameId>` | 已从官方库导入过；值 = 当时官方库的 mtime（毫秒），mtime 变新就重导 |
| `projected:<gameId>` | 已把自有库投射回官方库 |
| `pending-projection:<gameId>` | 官方库缺席时积压的投射任务；官方库下次出现时由 `PrepareForReadAsync` 自动补做 |

投射做四件事：`UpsertPlaySetsAsync`（播放集本体）→ 每集 `SavePlaySetModsAsync` / `SavePlaySetDlcsAsync` →
`UpdateModRowsAsync`（把路径、显示名、来源回写到 `mods` 表）。`UpdateModRowsAsync` 对**路径类列用 `COALESCE(?, 列)`**，
空值不覆盖官方已有值；`source` **只在有工坊 id 时才写成 `steam`**，绝不把官方的 steam 行降级成 local。

`src/PdxLauncher.App/Services/PlaySetRepositoryRouter.cs` 是这套策略的唯一入口：
`For(game)` 决定用哪个仓储，所有读写都包在 `ReadAsync` / `WriteAsync` 里；
格式分派只发生在路由层，View 与 VM 不许碰格式判断。

### 20.6 加载文件跳过规则（为什么某个 mod 进游戏没生效）

`src/PdxLauncher.Core/LoadFiles/ModLoadRules.cs` 的 `DescribeSkipKey` 是唯一判据，
`PlaySetEditor.BuildLoadFileContent` 现在返回 `LoadFilePlan(Content, Skipped)`，被跳过的行会同时进日志：

| 键 | 触发条件 | 影响格式 |
| --- | --- | --- |
| `mods.warnNoPath` | `dirPath` 与 `archivePath` 都为空（库里就丢了路径） | 全部 |
| `mods.warnNoRegistryId` | `gameRegistryId` 为空 | formatVersion 0（`dlc_load.json` 的 `enabled_mods` 只认注册名） |
| `mods.warnNoArchive` | 没有 `archivePath` | formatVersion 1（`content_load.json` 的 `enabledMods` 只收压缩包） |
| `mods.warnMissingPath` | 路径在磁盘上不存在 | 全部 |
| `mods.warnNonAsciiPath` | 该游戏不支持非 ASCII 路径，且路径末段含非 ASCII | Victoria 3 |
| `mods.warnNonAsciiParent` | 同上，但末段是 ASCII、某一级父目录含非 ASCII | Victoria 3 |

停用行、以及 `playset_config.json`（CS2）永远返回 null——CS2 不写加载文件。

### 20.7 Victoria 3 的非 ASCII 路径限制

Victoria 3 **无法加载任何路径里含非 ASCII 字符的 mod**（Vic3 wiki "Mod structure"，Paradox 官方论坛 2024-04-21 同题帖确认）。
表现是：`content_load.json` 里明明写了这条路径，进游戏后 mod 就是不生效，而且游戏日志里**什么都不报**。

- 判定：`src/PdxLauncher.Core/Games/GamePathRules.cs` 的 `RequiresAsciiPaths(gameId)`，目前只有 `victoria3` 为 `true`。
- 缓解：播放集页每行出警告；「修复 mod 路径」能自动把本地 mod 目录改成 `mod_<modId 前 8 位>`（撞名自动 `_2`/`_3`），
  改名成功后才写库，写库失败会把目录移回原处。
- 如果**父目录**就含非 ASCII（例如 `C:\Users\张三\Documents\...`），启动器不自动改名（那会动用户整个文档库），
  只出 `mods.warnNonAsciiParent` 提示；解法是改 `launcher-settings.json` 的 `gameDataPath`，
  或用 `Victoria 3\launcher\launcher-settings.json` 把本地 mod 目录挪到纯 ASCII 路径。
- CK3 / Stellaris / EU4 没有这个限制，中文目录名的本地 mod 照常加载。

### 20.8 来源（本地 vs 订阅）的判定

`src/PdxLauncher.Core/Playsets/ModOrigin.cs`：

- `source` 列是唯一权威（`local` / `steam` / `paradox` / `pdx_mods`）；`local` ⇒ 本地，其余三种 ⇒ 订阅。
- **不能只看 `steamId` 是否为空**：真机 CK3 有一条 `source=local` 却带 `steamId=3613769385` 的行（用户手工塞的工坊 mod）。
- `source` 缺失时退回「有工坊 id ⇒ 订阅，否则本地」。
- Mod 库页与播放集页都显示来源徽标；Mod 库页另有「全部 / 本地 / 订阅」筛选下拉框。

---

## 21. 翻译设置（settings 文档里的翻译字段）

翻译相关的设置全部存在**自有库的 `settings` 文档**里（原 `data\settings.json`，已入库，见 §20.2），和别的设置混在同一段 JSON 里。

| 键 | 类型 | 缺省 | 作用 |
| --- | --- | --- | --- |
| `translateEnabled` | bool | `true` | 翻译总开关；关掉后所有译文请求都不发 |
| `translateEngineMode` | string | `auto` | 引擎档位：`auto` / `custom` / `builtin` / `microsoft` / `google-cloud`；不认识的值按 `auto` 处理 |
| `translateBaseUrl` | string? | `null` | 自填 OpenAI 兼容 API 的地址（仅 `custom` / `auto` 用） |
| `translateApiKey` | string? | `null` | 自填接口的密钥（仅 `custom` / `auto` 用） |
| `translateModel` | string? | `null` | 自填接口的模型名（留空则不请求） |
| `translateMicrosoftKey` | string? | `null` | 微软 Azure Translator 的**订阅密钥**（仅 `microsoft` / `auto` 用） |
| `translateMicrosoftRegion` | string? | `null` | 微软翻译的**区域**（如 `eastasia` / `global`；与密钥缺一不可） |
| `translateGoogleKey` | string? | `null` | 谷歌 Cloud Translation 的 **API Key**（仅 `google-cloud` / `auto` 用） |
| `translateTargetLanguage` | string? | `null` | 目标语言；留空 = 跟随界面语言（界面中文→`zh-CN`，英文→`en-US`） |
| `translateNamesEnabled` | bool | `true` | 翻译名称（工坊列表 / Mod 库 / 播放集 mod 行） |
| `translateDescriptionEnabled` | bool | `true` | 翻译简介（工坊详情页） |
| `translateChangelogEnabled` | bool | `true` | 翻译更新日志（工坊详情页） |
| `translateCommentsEnabled` | bool | `true` | 翻译评论正文 |
| `translateCacheDays` | int | `30` | 译文缓存保留天数（1–365），超期在读取时判定 |

- 三种机翻凭据**互不复用**：`translateApiKey` 属于自填接口，`translateMicrosoftKey` 属于微软，
  `translateGoogleKey` 属于谷歌云。填错地方不会生效，也不会互相顶掉。
- 微软翻译**必须同时有密钥与区域**（Azure 免费层 F0 每月 200 万字符），没有免密钥的公开端点；
  谷歌 Cloud Translation v2 需要 API Key（免费层每月 50 万字符）；
  而档位 `builtin` 用的是谷歌**公开网页端点**（无需任何凭据，非官方端点，随时可能变）。
- **密钥是明文存在本地 settings 文档里的**（UI 用密码框显示，日志绝不打印密钥）。
  这台机器上的其它程序如果能读这个库文件，就能读到这些凭据；共享电脑或备份时请留意。
- 译文本身不落单独文件，缓存在库键 `cache:translations` 里（键 = SHA256(引擎 + 目标语言 + 原文)），
  见 §15 的「译文缓存」行与 §20.2 的文档键表。
- 同一份文档里另有一张 `names` 表，专门存 **mod 名称译名**：键 = `Guid.ToString("N") + "\n" + 目标语言`
  （mod 主键 + 语言，**不含引擎与原文**，所以换引擎、换缓存天数都不会丢）。条目里带 `sourceName`，
  回填时与当前展示名逐字比对，改过名就视为失效重新翻译。Mod 库、播放集页（右栏与左栏候选）、添加模组页
  三处共用这张表（`Services/ModNameTranslator`），因此同一个 mod 在三处显示同一句译文。
  上限 4000 条（`TranslationCache.MaxNameEntries`），超出按 `updatedUtc` 淘汰最旧的。

## 22. 游戏崩溃与启动日志（崩溃分析页）

崩溃分析页只读当前游戏 `<GameDataDir>` 下的崩溃包与日志，不启动游戏、不写游戏目录。分析主体是纯本地的；若将来要补充联网信息（例如读取 Mod 工坊页的作者说明），必须走项目统一的联网出口（`OnlineHosts` 白名单 + `HttpFetcher`），失败一律降级为空证据，不能影响页面打开。

### 22.1 崩溃包

```
<GameDataDir>\crashes\<exe>_<MMDDHHmmss>\
  exception.txt      # Application / Version / Date/Time / Unhandled Exception C0000005 (...)
  meta.yml           # AppName / AppVersion / SCM* / GPUName / SystemMemory / DLC_N / Mod_N
  minidump.dmp       # 只统计大小，页面不解析
  logs\              # 崩溃瞬间的 error.log / game.log / debug.log / system.log 快照
```

- `exception.txt` 的 `Date/Time` 是崩溃时间；`system.log` 的第一条时间是游戏进程启动时间。
- 没有崩溃包时页面仍会读实时 `logs\`，并明确提示「没有找到崩溃转储」。
- 崩溃时间优先用 `exception.txt`，而不是目录名：Paradox 的目录/`meta.yml` 年份字段并不可靠。

### 22.1.1 PC 侧取证（只读）

除游戏自身日志外，分析器还会读取本机证据来判断「是游戏 Mod 的问题，还是电脑本身的问题」：

- 崩溃码：`C0000017` 内存不足、`C0000006` 磁盘读取失败、`C000001D` 非法指令（超频/硬件不稳）。
- Windows 事件日志：通过 advapi32 的 `OpenEventLog`/`ReadEventLog` 只读崩溃前后 5 分钟内的 Application 1000（故障模块）、System 2004（低内存）、显卡 TDR、WHEA 硬件错误与磁盘错误；按提供程序/事件 ID 归类，消息截断到 400 字符。读不到（权限/服务未启动）一律当无证据，绝不让页面打不开。
- 故障模块归因：`nvlddmkm`/`amd`/`igfx`/`d3d11`/`dxgi` 归为显卡驱动故障；`gameoverlayrenderer`/`discordhook`/`rtss`/`graphics-hook`/`reshade`/`overwolf` 归为覆盖层注入。强证据会抑制「原因未知」结论。
- `meta.yml` 的 `SystemMemory`/`GPUDedicatedMemory` 与游戏数据盘/安装盘可用空间做阈值检查。两个内存字段**无单位时是 MB**（例如 `SystemMemory: 65328` 表示约 64 GB，不是 65328 字节）；写成 `"8 GB"` / `"8192 MB"` 也认。值为 `0` 表示没提供（`GPUDedicatedMemory: 0` 在 RTX 3080 上很常见），一律当未知并跳过阈值判定。页面文件与显卡驱动日期因项目不依赖 WMI，保持「未知」并由规则跳过。

### 22.2 日志格式

```
[HH:mm:ss][file.cpp:line]: message
  continuation line
  Script location: common/scripted_effects/xxx.txt:123
```

- 时间只有时分秒；分析器用崩溃日期补齐，跨午夜时自动减一天。
- 同一错误可能同时出现在 `error.log`、`game.log`、`debug.log`；计数按「时间 + 来源 + 正文」分文件取最大次数，避免复制三份算三倍。
- `database_conflicts.log` 单独解析：`Overriding entry '<key>' for database '<db>' in 'file: <path> line <n>'` 归一成「定义键 → 提供覆盖的文件」，按 `(键, 库)` 去重；同名路径在启用 Mod 目录下命中即归属该 Mod，作为「定义覆盖」结论展示。

### 22.3 Mod 归属

- 启用列表来自 `content_load.json` / `dlc_load.json`（通过 `ILoadFileWriter.ReadAsync`）；没有加载文件的 EU5/CS2 退回枚举 `ModDir`，启用状态标为未知。
- Mod 名称来自 `<mod>\.metadata\metadata.json` 的 `name`；版本与支持游戏版本取 `version` / `supported_game_version`。
- 日志里的 `common/...` 路径会在每个启用 Mod 目录下做同名文件存在性检查，命中即归到该 Mod。来源收集覆盖**所有**进入聚合的错误块（`CrashSignals.ErrorSourceCounts`），不限错误措辞——专用结论（`Script system error` 等 11 类短语）之外的一般报错也能归属，兜底结论 `ModScriptErrorAttributed`（「日志报错可定位到具体 Mod」）在专用结论没点名同一 Mod 时给出。
- 压缩包 Mod（`.zip`）按 zip 条目名匹配（含一层外壳目录的尾部匹配），同样只读。
- 同一脚本路径同时存在于多个启用 Mod 时，不早停取第一个，而是记录全部命中并列出全部候选 Mod（如「A / B」），避免把覆盖同一文件的错误判给错误的 Mod。
- `CrashModInfo.SteamWorkshopId` 取工坊目录名（`workshop\content\<appid>\<id>` 且纯数字），其次取 metadata.json 里本身是纯数字的 `id`；本地 mod 目录名不拿来编造工坊 ID。UI 的 Mod 行与结论行据此提供详情 / 浏览器 / Steam / 打开目录跳转。
- Victoria 3 另按 `GamePathRules.RequiresAsciiPaths` 检查非 ASCII 路径。

### 22.4 本次游戏报错统计

游戏运行期间，`GameSessionLogTracker` 从各日志当前末尾开始按字节偏移增量读取，只统计会话开始之后写入的错误块：
- 跨 `error.log`/`game.log`/`debug.log` 按「时间 + 来源 + 正文」去重，同一错误只算一次；`CrashLogParser.Signature` 聚类，保留首个来源路径。
- CS2 的日志来源改为 `<GameDataDir>\Player.log`、`Logs\SceneFlow.log`、`Logs\UI.log`；同时支持 Unity 的 `[yyyy-MM-dd HH:mm:ss,fff] [LEVEL]` 行格式，并把 `fatal://error` / `AssetDatabase.PopulateFromDataSource` 空引用等收敛为一条致命摘要，只提醒一次。
- 只读取不写游戏目录；日志被轮转/截断时游标归零，读取失败只标记 `Degraded`，不抛到 UI。
- 游戏进程退出（pid 轮询 + 进程名核对）后 `GameSessionMonitorService` 固化 `GameSessionSnapshot`，在「崩溃分析 → 本次游戏」显示，并通过 `ConfirmOverlay` 轻提示。

`LogFileProbe` 是独立的只读状态探测（不改 `CrashLogReader`/`LogTailReader` 的容错读取）：用共享读句柄尝试打开，按 `IOException` 的 HResult 32/33 判定「被占用/锁定」，`UnauthorizedAccessException` 判定「无权限」，`FileAttributes.ReadOnly` 仅作信息位。结果同时显示在「本次游戏」分区与「性能与日志」诊断页。

### 22.5 规则边界

页面只给「可能的原因」：时间相邻写成高度相关，不写成因果；未解析 minidump、不做栈符号化；不提供一键禁用 Mod / 删缓存 / 改 `pdx_settings.json`。
