namespace PdxLauncher.App.Services;

using System.Globalization;
using System.Text.Json.Nodes;

using PdxLauncher.Core.Configuration;
using PdxLauncher.Core.Contracts;
using PdxLauncher.Core.Games;
using PdxLauncher.Core.Mcp;
using PdxLauncher.Core.Online;
using PdxLauncher.Core.Saves;

/// <summary>
/// 在非 UI 线程上执行 MCP 写命令的入口。只调用 AppServices 里的静态服务与 Core 服务，
/// 不碰任何页面控件；命令在调用线程上执行，由 <see cref="McpCommandServer"/> 负责
/// 把需要 UI 线程的副作用（置顶、语言）派发到 DispatcherQueue。
/// </summary>
public static class McpCommandExecutor
{
    public static async Task<McpCommandResponse> ExecuteAsync(McpCommandRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!AppServices.IsInitialized)
        {
            return McpCommandResponse.Error(
                request.Id, McpCommandResponse.AppNotRunning, "启动器尚未完成初始化，请稍后重试。");
        }

        var authorized = new McpAccessKeyStore(AppServices.Database).Authenticate(request.AccessKey);
        if (authorized is null
            || !AppServices.Settings.McpEnabled
            || !authorized.AllowsCapability(request.Capability)
            || !authorized.Allows(request.Command))
        {
            return McpCommandResponse.Error(
                request.Id, McpCommandResponse.Forbidden, "该 MCP 密钥没有执行此操作的权限。");
        }

        try
        {
            return request.Command switch
            {
                "set_setting" => SetSetting(request),
                "create_play_set" => await CreatePlaySetAsync(request).ConfigureAwait(false),
                "rename_play_set" => await RenamePlaySetAsync(request).ConfigureAwait(false),
                "delete_play_set" => await DeletePlaySetAsync(request).ConfigureAwait(false),
                "set_active_play_set" => await SetActivePlaySetAsync(request).ConfigureAwait(false),
                "set_mod_enabled" => await SetModEnabledAsync(request).ConfigureAwait(false),
                "set_mod_order" => await SetModOrderAsync(request).ConfigureAwait(false),
                "set_dlc_enabled" => await SetDlcEnabledAsync(request).ConfigureAwait(false),
                "subscribe_workshop_item" => await SetSubscribedAsync(request, subscribe: true).ConfigureAwait(false),
                "unsubscribe_workshop_item" => await SetSubscribedAsync(request, subscribe: false).ConfigureAwait(false),
                "create_save_backup" => await CreateBackupAsync(request).ConfigureAwait(false),
                "restore_save_backup" => await RestoreBackupAsync(request).ConfigureAwait(false),
                "delete_save_backup" => await DeleteBackupAsync(request).ConfigureAwait(false),
                _ => McpCommandResponse.Error(
                    request.Id, McpCommandResponse.UnknownCommand, "未知写命令：" + request.Command),
            };
        }
        catch (ArgumentException ex)
        {
            return McpCommandResponse.Error(request.Id, McpCommandResponse.InvalidArgument, ex.Message);
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error("MCP 写命令执行失败：" + request.Command, ex);
            return McpCommandResponse.Error(request.Id, McpCommandResponse.Failed, ex.Message);
        }
    }

    private static McpCommandResponse SetSetting(McpCommandRequest request)
    {
        var key = ReadString(request.Payload, "key");
        var raw = ReadString(request.Payload, "value");
        if (string.IsNullOrWhiteSpace(key) || raw is null)
        {
            return McpCommandResponse.Error(
                request.Id, McpCommandResponse.InvalidArgument, "set_setting 需要 key 与 value。");
        }

        if (!McpSettingValue.TryParse(key, raw, out var converted, out var error))
        {
            return McpCommandResponse.Error(request.Id, McpCommandResponse.InvalidArgument, error ?? "设置值不合法。");
        }

        var settings = AppServices.Settings;
        var property = typeof(AppSettings).GetProperty(key);
        if (property is null || !property.CanWrite)
        {
            return McpCommandResponse.Error(
                request.Id, McpCommandResponse.InvalidArgument, "未知设置项：" + key);
        }

        property.SetValue(settings, converted);
        var saved = AppServices.SaveSettings();
        if (!saved.IsSuccess)
        {
            return McpCommandResponse.Error(
                request.Id, McpCommandResponse.Failed, "设置写入失败：" + saved.ErrorMessage);
        }

        McpSettingEffects.Apply(key, converted);
        AppServices.NotifyMcpSettingsChanged(key);
        return McpCommandResponse.Success(
            request.Id,
            new JsonObject
            {
                ["key"] = key,
                ["value"] = McpPageValueText.FromSetting(settings, key),
                ["requiresUiSideEffect"] = McpSettingEffects.NeedsUiThread(key),
            });
    }

    private static async Task<McpCommandResponse> CreatePlaySetAsync(McpCommandRequest request)
    {
        var game = await ResolveGameAsync(request, requireGameId: true).ConfigureAwait(false);
        if (game.Error is not null)
        {
            return game.Error;
        }

        var name = ReadString(request.Payload, "name");
        if (string.IsNullOrWhiteSpace(name))
        {
            return Invalid(request, "create_play_set 需要非空 name。");
        }

        var result = await AppServices.PlaySets
            .CreatePlaySetAsync(game.Value!, name.Trim(), CancellationToken.None)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return Failed(request, result.ErrorMessage ?? "新建播放集失败。");
        }

        AppServices.NotifyMcpPlaySetsChanged(game.Value!.GameId);
        return McpCommandResponse.Success(request.Id, new JsonObject { ["playSetId"] = result.Value.ToString("D") });
    }

    private static async Task<McpCommandResponse> RenamePlaySetAsync(McpCommandRequest request)
    {
        var game = await ResolveGameAsync(request, requireGameId: true).ConfigureAwait(false);
        if (game.Error is not null)
        {
            return game.Error;
        }

        if (!TryReadGuid(request.Payload, "playSetId", out var playSetId)
            || !TryReadString(request.Payload, "name", out var name))
        {
            return Invalid(request, "rename_play_set 需要 playSetId 与 name。");
        }

        var result = await AppServices.PlaySets
            .RenamePlaySetAsync(game.Value!, playSetId, name.Trim(), CancellationToken.None)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return Failed(request, result.ErrorMessage ?? "重命名播放集失败。");
        }

        AppServices.NotifyMcpPlaySetsChanged(game.Value!.GameId);
        return McpCommandResponse.Success(request.Id, new JsonObject { ["playSetId"] = playSetId.ToString("D") });
    }

    private static async Task<McpCommandResponse> DeletePlaySetAsync(McpCommandRequest request)
    {
        var game = await ResolveGameAsync(request, requireGameId: true).ConfigureAwait(false);
        if (game.Error is not null)
        {
            return game.Error;
        }

        if (!TryReadGuid(request.Payload, "playSetId", out var playSetId))
        {
            return Invalid(request, "delete_play_set 需要 playSetId。");
        }

        var result = await AppServices.PlaySets
            .DeletePlaySetAsync(game.Value!, playSetId, CancellationToken.None)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return Failed(request, result.ErrorMessage ?? "删除播放集失败。");
        }

        AppServices.NotifyMcpPlaySetsChanged(game.Value!.GameId);
        return McpCommandResponse.Success(request.Id, new JsonObject { ["playSetId"] = playSetId.ToString("D") });
    }

    private static async Task<McpCommandResponse> SetActivePlaySetAsync(McpCommandRequest request)
    {
        var game = await ResolveGameAsync(request, requireGameId: true).ConfigureAwait(false);
        if (game.Error is not null)
        {
            return game.Error;
        }

        if (!TryReadGuid(request.Payload, "playSetId", out var playSetId))
        {
            return Invalid(request, "set_active_play_set 需要 playSetId。");
        }

        var result = await AppServices.PlaySets
            .SetActivePlaySetAsync(game.Value!, playSetId, CancellationToken.None)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return Failed(request, result.ErrorMessage ?? "激活播放集失败。");
        }

        var loadFile = await ActivePlaySetLoadFileWriter
            .WriteAsync(game.Value!, CancellationToken.None)
            .ConfigureAwait(false);
        if (!loadFile.IsSuccess)
        {
            return Failed(request, "播放集已激活，但写游戏加载文件失败：" + loadFile.ErrorMessage);
        }

        AppServices.NotifyMcpPlaySetsChanged(game.Value!.GameId);
        return McpCommandResponse.Success(request.Id, new JsonObject { ["playSetId"] = playSetId.ToString("D") });
    }

    private static async Task<McpCommandResponse> SetModEnabledAsync(McpCommandRequest request)
    {
        var game = await ResolveGameAsync(request, requireGameId: true).ConfigureAwait(false);
        if (game.Error is not null)
        {
            return game.Error;
        }

        if (!TryReadGuid(request.Payload, "playSetId", out var playSetId)
            || !TryReadGuid(request.Payload, "modId", out var modId)
            || !TryReadBool(request.Payload, "enabled", out var enabled))
        {
            return Invalid(request, "set_mod_enabled 需要 playSetId、modId、enabled。");
        }

        var mods = await AppServices.PlaySets
            .GetPlaySetModsAsync(game.Value!, playSetId, CancellationToken.None)
            .ConfigureAwait(false);
        var target = mods.FirstOrDefault(mod => mod.ModId == modId);
        if (target is null)
        {
            return Invalid(request, "该播放集里没有这个 mod：" + modId.ToString("D"));
        }

        var updated = mods.Select(mod => mod.ModId == modId ? mod with { Enabled = enabled } : mod).ToArray();
        var save = await AppServices.PlaySets
            .SavePlaySetModsAsync(game.Value!, playSetId, updated, CancellationToken.None)
            .ConfigureAwait(false);
        return await FinishPlaySetModWriteAsync(request, game.Value!, playSetId, save, writeLoadFile: true)
            .ConfigureAwait(false);
    }

    private static async Task<McpCommandResponse> SetModOrderAsync(McpCommandRequest request)
    {
        var game = await ResolveGameAsync(request, requireGameId: true).ConfigureAwait(false);
        if (game.Error is not null)
        {
            return game.Error;
        }

        if (!TryReadGuid(request.Payload, "playSetId", out var playSetId)
            || request.Payload["modIds"] is not JsonArray ids)
        {
            return Invalid(request, "set_mod_order 需要 playSetId 与 modIds（按目标顺序的 mod id 数组）。");
        }

        var ordered = new List<Guid>();
        foreach (var node in ids)
        {
            if (node is not JsonValue value || !value.TryGetValue<string>(out var text)
                || !Guid.TryParse(text, out var id) || ordered.Contains(id))
            {
                return Invalid(request, "modIds 必须是互不重复的 mod id 字符串数组。");
            }

            ordered.Add(id);
        }

        var mods = await AppServices.PlaySets
            .GetPlaySetModsAsync(game.Value!, playSetId, CancellationToken.None)
            .ConfigureAwait(false);
        if (ordered.Count != mods.Count || ordered.Any(id => !mods.Any(mod => mod.ModId == id)))
        {
            return Invalid(request, "modIds 必须与该播放集当前的全部 mod 一一对应。");
        }

        var byId = mods.ToDictionary(mod => mod.ModId);
        var updated = ordered
            .Select((id, index) => byId[id] with { Position = index })
            .ToArray();
        var save = await AppServices.PlaySets
            .SavePlaySetModsAsync(game.Value!, playSetId, updated, CancellationToken.None)
            .ConfigureAwait(false);
        return await FinishPlaySetModWriteAsync(request, game.Value!, playSetId, save, writeLoadFile: true)
            .ConfigureAwait(false);
    }

    private static async Task<McpCommandResponse> SetDlcEnabledAsync(McpCommandRequest request)
    {
        var game = await ResolveGameAsync(request, requireGameId: true).ConfigureAwait(false);
        if (game.Error is not null)
        {
            return game.Error;
        }

        if (!TryReadGuid(request.Payload, "playSetId", out var playSetId)
            || !TryReadString(request.Payload, "dlcId", out var dlcId)
            || !TryReadBool(request.Payload, "enabled", out var enabled))
        {
            return Invalid(request, "set_dlc_enabled 需要 playSetId、dlcId、enabled。");
        }

        var saved = await AppServices.PlaySets
            .GetPlaySetDlcsAsync(game.Value!, playSetId, CancellationToken.None)
            .ConfigureAwait(false);
        var target = saved.FirstOrDefault(dlc => string.Equals(dlc.DlcId, dlcId, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            return Invalid(request, "该播放集里没有这个 DLC：" + dlcId);
        }

        var updated = saved
            .Select(dlc => string.Equals(dlc.DlcId, dlcId, StringComparison.OrdinalIgnoreCase)
                ? dlc with { Enabled = enabled }
                : dlc)
            .ToArray();
        var result = await AppServices.PlaySets
            .SavePlaySetDlcsAsync(game.Value!, playSetId, updated, CancellationToken.None)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return Failed(request, result.ErrorMessage ?? "保存 DLC 失败。");
        }

        var loadFile = await ActivePlaySetLoadFileWriter
            .WriteAsync(game.Value!, CancellationToken.None)
            .ConfigureAwait(false);
        if (!loadFile.IsSuccess)
        {
            return Failed(request, "DLC 已保存，但写游戏加载文件失败：" + loadFile.ErrorMessage);
        }

        AppServices.NotifyMcpPlaySetsChanged(game.Value!.GameId);
        return McpCommandResponse.Success(request.Id, new JsonObject { ["dlcId"] = dlcId });
    }

    private static async Task<McpCommandResponse> SetSubscribedAsync(McpCommandRequest request, bool subscribe)
    {
        var game = await ResolveGameAsync(request, requireGameId: false).ConfigureAwait(false);
        if (game.Error is not null)
        {
            return game.Error;
        }

        if (!TryReadString(request.Payload, "itemId", out var itemIdText)
            || !ulong.TryParse(itemIdText, NumberStyles.None, CultureInfo.InvariantCulture, out var itemId))
        {
            return Invalid(request, "工坊订阅需要数字 itemId（publishedFileId）。");
        }

        var backend = SteamWorkshopBackends.CreateForSubscribe(game.Value);
        if (backend is null)
        {
            return McpCommandResponse.Error(
                request.Id,
                McpCommandResponse.Failed,
                "Steam 工坊直连订阅当前不可用：请确认已安装游戏、找到 steam_api64.dll，并在设置里打开「工坊直连订阅」。");
        }

        var result = await backend
            .SetSubscribedAsync(itemId, subscribe, CancellationToken.None)
            .ConfigureAwait(false);
        if (!result.Ok)
        {
            return Failed(request, result.ErrorText ?? "订阅操作失败。");
        }

        var appId = WorkshopSourceChooser.ResolveAppId(game.Value!.SteamAppId, game.Value.GameId);
        if (!subscribe)
        {
            var cleanup = await AppServices.SubscribedModCleanup
                .CleanupAsync(appId ?? 0, itemIdText, CancellationToken.None)
                .ConfigureAwait(false);
            if (!cleanup.IsClean)
            {
                AppServices.Logger.Warn("退订后的本机清理不完整：" + cleanup.WarningText);
            }
        }

        if (appId is { } knownAppId)
        {
            AppServices.WorkshopStates.Invalidate(knownAppId);
        }
        return McpCommandResponse.Success(
            request.Id,
            new JsonObject
            {
                ["itemId"] = itemIdText,
                ["subscribed"] = subscribe,
                ["warning"] = result.WarningText,
            });
    }

    private static async Task<McpCommandResponse> CreateBackupAsync(McpCommandRequest request)
    {
        if (!TryReadString(request.Payload, "gameId", out var gameId)
            || !TryReadString(request.Payload, "sourcePath", out var sourcePath))
        {
            return Invalid(request, "create_save_backup 需要 gameId 与 sourcePath。");
        }

        var result = await AppServices.SaveBackups
            .BackupAsync(gameId, sourcePath, meta: null, CancellationToken.None)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return Failed(request, result.Message);
        }

        AppServices.NotifyMcpSaveBackupsChanged(gameId);
        return McpCommandResponse.Success(
            request.Id,
            new JsonObject { ["backupPath"] = result.Entry?.BackupPath ?? string.Empty });
    }

    private static async Task<McpCommandResponse> RestoreBackupAsync(McpCommandRequest request)
    {
        if (!TryReadString(request.Payload, "backupPath", out var backupPath))
        {
            return Invalid(request, "restore_save_backup 需要 backupPath。");
        }

        var entries = await AppServices.SaveBackups
            .ListBackupsAsync(string.Empty, CancellationToken.None)
            .ConfigureAwait(false);
        // 按文件名精确匹配，不做前缀/模糊匹配，避免误恢复另一个游戏的备份。
        var entry = FindBackupByPath(entries, backupPath);
        if (entry is null)
        {
            return Invalid(request, "找不到该备份：" + backupPath);
        }

        TryReadBool(request.Payload, "overwrite", out var overwrite);
        var result = await AppServices.SaveBackups
            .RestoreAsync(entry, overwrite, CancellationToken.None)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return Failed(request, result.Message);
        }

        AppServices.NotifyMcpSaveBackupsChanged(entry.GameId);
        return McpCommandResponse.Success(
            request.Id,
            new JsonObject { ["restoredPath"] = result.RestoredPath ?? string.Empty });
    }

    private static async Task<McpCommandResponse> DeleteBackupAsync(McpCommandRequest request)
    {
        if (!TryReadString(request.Payload, "backupPath", out var backupPath))
        {
            return Invalid(request, "delete_save_backup 需要 backupPath。");
        }

        var entries = await AppServices.SaveBackups
            .ListBackupsAsync(string.Empty, CancellationToken.None)
            .ConfigureAwait(false);
        var entry = FindBackupByPath(entries, backupPath);
        if (entry is null)
        {
            return Invalid(request, "找不到该备份：" + backupPath);
        }

        var result = await AppServices.SaveBackups
            .DeleteBackupAsync(entry, CancellationToken.None)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return Failed(request, result.Message);
        }

        AppServices.NotifyMcpSaveBackupsChanged(entry.GameId);
        return McpCommandResponse.Success(request.Id, new JsonObject { ["deleted"] = backupPath });
    }

    private static SaveBackupEntry? FindBackupByPath(IReadOnlyList<SaveBackupEntry> entries, string path)
    {
        var full = Path.GetFullPath(path);
        return entries.FirstOrDefault(entry =>
            string.Equals(Path.GetFullPath(entry.BackupPath), full, StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetFileName(entry.BackupPath), path, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<McpCommandResponse> FinishPlaySetModWriteAsync(
        McpCommandRequest request,
        GameInstallation game,
        Guid playSetId,
        AppResult<bool> save,
        bool writeLoadFile)
    {
        if (!save.IsSuccess)
        {
            return Failed(request, save.ErrorMessage ?? "保存播放集 Mod 失败。");
        }

        if (writeLoadFile)
        {
            var loadFile = await ActivePlaySetLoadFileWriter
                .WriteAsync(game, CancellationToken.None)
                .ConfigureAwait(false);
            if (!loadFile.IsSuccess)
            {
                return Failed(request, "Mod 已保存，但写游戏加载文件失败：" + loadFile.ErrorMessage);
            }
        }

        AppServices.NotifyMcpPlaySetsChanged(game.GameId);
        return McpCommandResponse.Success(request.Id, new JsonObject { ["playSetId"] = playSetId.ToString("D") });
    }

    private static async Task<(GameInstallation? Value, McpCommandResponse? Error)> ResolveGameAsync(
        McpCommandRequest request,
        bool requireGameId)
    {
        var gameId = ReadString(request.Payload, "gameId") ?? string.Empty;
        await Task.CompletedTask.ConfigureAwait(false);
        var game = string.IsNullOrWhiteSpace(gameId)
            ? AppServices.CurrentGame
            : AppServices.Games.FirstOrDefault(candidate =>
                string.Equals(candidate.GameId, gameId, StringComparison.OrdinalIgnoreCase));

        if (game is null)
        {
            return (null, McpCommandResponse.Error(
                request.Id,
                McpCommandResponse.InvalidArgument,
                requireGameId
                    ? "找不到该游戏或未选择当前游戏：" + gameId
                    : "请先选择一款游戏。"));
        }

        return (game, null);
    }

    private static McpCommandResponse Invalid(McpCommandRequest request, string message) =>
        McpCommandResponse.Error(request.Id, McpCommandResponse.InvalidArgument, message);

    private static McpCommandResponse Failed(McpCommandRequest request, string message) =>
        McpCommandResponse.Error(request.Id, McpCommandResponse.Failed, message);

    private static string? ReadString(JsonObject payload, string name) =>
        payload[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool TryReadString(JsonObject payload, string name, out string value)
    {
        value = ReadString(payload, name) ?? string.Empty;
        return value.Length > 0;
    }

    private static bool TryReadGuid(JsonObject payload, string name, out Guid value)
    {
        value = Guid.Empty;
        return Guid.TryParse(ReadString(payload, name), out value);
    }

    private static bool TryReadBool(JsonObject payload, string name, out bool value)
    {
        value = false;
        return payload[name] is JsonValue node && node.TryGetValue<bool>(out value);
    }
}
