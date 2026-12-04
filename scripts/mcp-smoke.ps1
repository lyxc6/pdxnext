param(
    [string]$ExePath = '',
    [string]$DataRoot = '',
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$createdDataRoot = $false

if ([string]::IsNullOrWhiteSpace($ExePath)) {
    $candidates = @(
        (Join-Path $root "src\PdxLauncher.App\bin\x64\$Configuration\net11.0-windows10.0.26100.0\win-x64\PdxLauncher.Mcp.exe"),
        (Join-Path $root "src\PdxLauncher.Mcp\bin\$Configuration\net11.0\win-x64\PdxLauncher.Mcp.exe")
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) { $ExePath = $candidate; break }
    }
}
if ([string]::IsNullOrWhiteSpace($ExePath) -or -not (Test-Path -LiteralPath $ExePath)) {
    throw "MCP executable not found. Pass -ExePath or build first."
}
$ExePath = (Resolve-Path -LiteralPath $ExePath).Path

if ([string]::IsNullOrWhiteSpace($DataRoot)) {
    # 默认放在工作树的 .scratch 下：系统 %TEMP% 在受限执行环境里可能禁止子进程建库。
    $scratchRoot = Join-Path $root '.scratch\mcp-smoke'
    New-Item -ItemType Directory -Force -Path $scratchRoot | Out-Null
    $DataRoot = Join-Path $scratchRoot ([Guid]::NewGuid().ToString('N'))
    $createdDataRoot = $true
}
New-Item -ItemType Directory -Force -Path $DataRoot | Out-Null
$DataRoot = (Resolve-Path -LiteralPath $DataRoot).Path

function New-Request([int]$Id, [string]$Method, [hashtable]$Params) {
    $message = [ordered]@{ jsonrpc = '2.0'; id = $Id; method = $Method }
    if ($null -ne $Params) { $message['params'] = $Params }
    return ($message | ConvertTo-Json -Depth 8 -Compress)
}

function Invoke-Mcp([string[]]$McpArgs, [string[]]$Lines) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $ExePath
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.StandardOutputEncoding = New-Object System.Text.UTF8Encoding($false)
    $psi.StandardErrorEncoding = New-Object System.Text.UTF8Encoding($false)
    foreach ($arg in $McpArgs) { [void]$psi.ArgumentList.Add($arg) }

    $process = [System.Diagnostics.Process]::Start($psi)
    try {
        $inputText = ($Lines -join "`n") + "`n"
        $process.StandardInput.Write($inputText)
        $process.StandardInput.Flush()
        $process.StandardInput.Close()
        $stdout = $process.StandardOutput.ReadToEnd()
        $stderr = $process.StandardError.ReadToEnd()
        if (-not $process.WaitForExit(30000)) {
            $process.Kill($true)
            throw "MCP process timed out. stderr=$stderr"
        }
        if ($process.ExitCode -ne 0) { throw "MCP process exit=$($process.ExitCode). stderr=$stderr" }

        $responses = @()
        foreach ($line in ($stdout -split "`r?`n")) {
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            if (-not $line.StartsWith('{')) { throw "STDOUT_NOISE: $line" }
            try { $responses += ($line | ConvertFrom-Json) } catch { throw "STDOUT_NOISE: invalid JSON line" }
        }
        return $responses
    }
    finally {
        if (-not $process.HasExited) { $process.Kill($true) }
        $process.Dispose()
    }
}

function Set-TestKey([string]$Id, [string]$Token, [string]$Capabilities, [int]$Enabled = 1, [long]$ExpiresUtc = 0) {
    $db = Join-Path $DataRoot 'pdxnext.sqlite'
    $python = @'
import hashlib, sqlite3, sys, time
path, key_id, token, caps, enabled, expires = sys.argv[1:]
conn = sqlite3.connect(path)
conn.execute("INSERT OR REPLACE INTO mcp_access_keys (id, display_name, key_hash, key_prefix, enabled, allowed_tools, expires_utc, created_utc, last_used_utc) VALUES (?, ?, ?, ?, ?, ?, ?, ?, NULL)",
    (key_id, "smoke-" + key_id[:8], hashlib.sha256(token.encode("utf-8")).hexdigest(), "pdxmcp_" + key_id[:8], int(enabled), caps, int(expires) or None, int(time.time() * 1000)))
conn.commit()
conn.close()
'@
    & python -I -c $python $db $Id $Token $Capabilities $Enabled $ExpiresUtc
    if ($LASTEXITCODE -ne 0) { throw "Failed to create smoke access key" }
}

function Tool-Names($Response) {
    return @($Response.result.tools | ForEach-Object { $_.name })
}

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

try {
    $baseArgs = @('--data-root', $DataRoot, '--enabled', 'true')
    $init = New-Request 1 'initialize' @{ protocolVersion = '2025-06-18'; clientInfo = @{ name = 'pdxnext-smoke'; version = '1' }; capabilities = @{} }
    $list = New-Request 2 'tools/list' @{}

    # First call creates the isolated database schema.
    $null = Invoke-Mcp $baseArgs @((New-Request 1 'tools/call' @{ name = 'list_games'; arguments = @{} }))

    $readId = 'a' * 32
    $legacyPlanId = 'b' * 32
    $allId = 'c' * 32
    $emptyId = 'd' * 32
    $disabledId = 'e' * 32
    $expiredId = 'f' * 32
    $readToken = "pdxmcp_${readId}_readsecret"
    $legacyPlanToken = "pdxmcp_${legacyPlanId}_plansecret"
    $allToken = "pdxmcp_${allId}_allsecret"
    $emptyToken = "pdxmcp_${emptyId}_emptysecret"
    $disabledToken = "pdxmcp_${disabledId}_disabledsecret"
    $expiredToken = "pdxmcp_${expiredId}_expiredsecret"
    Set-TestKey $readId $readToken 'games.read,upload.read'
    # 旧版「提议变更」能力：升级后只应归一成读能力，不再暴露任何写工具。
    Set-TestKey $legacyPlanId $legacyPlanToken 'playsets.plan'
    Set-TestKey $allId $allToken '*'
    Set-TestKey $emptyId $emptyToken ''
    Set-TestKey $disabledId $disabledToken 'games.read' 0
    Set-TestKey $expiredId $expiredToken 'games.read' 1 ([DateTimeOffset]::UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds())

    $legacy = Invoke-Mcp $baseArgs @($init, $list)
    $legacyNames = Tool-Names $legacy[1]
    Assert-True ($legacyNames.Count -eq 8) "Default legacy mode must expose 8 read-only tools, got $($legacyNames.Count)"
    Assert-True (($legacyNames -contains 'mcp_describe_capabilities') -and ($legacyNames -contains 'get_play_set_detail') -and ($legacyNames -notcontains 'set_setting') -and ($legacyNames -notcontains 'create_play_set') -and ($legacyNames -notcontains 'create_save_backup')) 'Legacy tool filtering is wrong'
    $legacyWrite = Invoke-Mcp $baseArgs @((New-Request 3 'tools/call' @{ name = 'set_setting'; arguments = @{ key = 'AlwaysOnTop'; value = 'true' } }))
    Assert-True ($legacyWrite[0].error.code -eq -32003) 'Legacy write call must be forbidden'

    $read = Invoke-Mcp ($baseArgs + @('--access-key', $readToken)) @($init, $list, (New-Request 3 'tools/call' @{ name = 'list_games'; arguments = @{} }))
    $readNames = Tool-Names $read[1]
    Assert-True (($readNames.Count -eq 5) -and ($readNames -notcontains 'set_setting')) "Read key must expose 5 read-only tools, got $($readNames.Count)"
    Assert-True (-not $read[2].result.isError) 'list_games failed with read key'

    $meta = Invoke-Mcp ($baseArgs + @('--access-key', $allToken)) @((New-Request 4 'tools/call' @{ name = 'mcp_describe_capabilities'; arguments = @{} }))
    Assert-True (-not $meta[0].result.isError) 'mcp_describe_capabilities must be callable'

    # 旧版 playsets.plan 密钥升级后只应拿到读能力：工具表里没有写工具。
    $legacyPlan = Invoke-Mcp ($baseArgs + @('--access-key', $legacyPlanToken)) @($init, $list)
    $legacyPlanNames = Tool-Names $legacyPlan[1]
    Assert-True (($legacyPlanNames -contains 'get_playsets_page') -and ($legacyPlanNames -notcontains 'create_play_set')) 'Legacy plan key must degrade to read-only'
    $legacyPlanWrite = Invoke-Mcp ($baseArgs + @('--access-key', $legacyPlanToken)) @((New-Request 5 'tools/call' @{ name = 'create_play_set'; arguments = @{ gameId = 'victoria3'; name = 'smoke set' } }))
    Assert-True ($legacyPlanWrite[0].error.code -eq -32003) 'Legacy plan key must not be able to write'

    # 已停用的变更计划工具：任何密钥都不出现在工具表里，显式调用得到明确说明而不是「未知工具」。
    $allList = Invoke-Mcp ($baseArgs + @('--access-key', $allToken)) @($list)
    $allNames = Tool-Names $allList[0]
    Assert-True ($allNames -notcontains 'create_change_plan') 'create_change_plan must not be exposed'
    Assert-True ($allNames -contains 'set_setting') 'full-capability key must expose write tools'
    $tombstone = Invoke-Mcp ($baseArgs + @('--access-key', $allToken)) @((New-Request 6 'tools/call' @{ name = 'create_change_plan'; arguments = @{} }))
    $tombstoneText = $tombstone[0].result.content[0].text
    Assert-True ($tombstone[0].result.isError -and $tombstoneText.Contains('已停用')) 'create_change_plan must return a deprecation message'

    foreach ($case in @(
        @{ name = 'invalid'; token = "pdxmcp_$('9' * 32)_wrong"; code = -32001 },
        @{ name = 'disabled'; token = $disabledToken; code = -32001 },
        @{ name = 'expired'; token = $expiredToken; code = -32001 },
        @{ name = 'empty'; token = $emptyToken; code = -32001 }
    )) {
        $responses = Invoke-Mcp ($baseArgs + @('--access-key', $case.token)) @($list, (New-Request 6 'tools/call' @{ name = 'list_games'; arguments = @{} }))
        Assert-True ((Tool-Names $responses[0]).Count -eq 0) "$($case.name) key must expose no tools"
        Assert-True ($responses[1].error.code -eq $case.code) "$($case.name) key call was not rejected"
    }

    $off = Invoke-Mcp @('--data-root', $DataRoot, '--enabled', 'false') @($list, (New-Request 7 'tools/call' @{ name = 'list_games'; arguments = @{} }))
    Assert-True ((Tool-Names $off[0]).Count -eq 0 -and $off[1].error.code -eq -32001) '--enabled false must reject all tools'

    # Hot revocation: keep one process alive, disable the key, then call again.
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $ExePath
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    foreach ($arg in ($baseArgs + @('--access-key', $readToken))) { [void]$psi.ArgumentList.Add($arg) }
    $live = [System.Diagnostics.Process]::Start($psi)
    try {
        $live.StandardInput.WriteLine((New-Request 8 'tools/call' @{ name = 'list_games'; arguments = @{} }))
        $live.StandardInput.Flush()
        $first = $live.StandardOutput.ReadLine() | ConvertFrom-Json
        Assert-True (-not $first.result.isError) 'Live process initial call failed'
        Set-TestKey $readId $readToken 'games.read,upload.read' 0
        $live.StandardInput.WriteLine((New-Request 9 'tools/call' @{ name = 'list_games'; arguments = @{} }))
        $live.StandardInput.Flush()
        $second = $live.StandardOutput.ReadLine() | ConvertFrom-Json
        Assert-True ($second.error.code -eq -32001) 'Disabled key must take effect without restarting MCP'
    }
    finally {
        $live.StandardInput.Close()
        if (-not $live.WaitForExit(5000)) { $live.Kill($true) }
        $live.Dispose()
    }

    # 写工具在没有启动器运行时必须返回可区分的 APP_NOT_RUNNING，而不是静默写盘或报内部错误。
    # （这个数据根是隔离的临时目录，正常不会有 App 在监听它的命令管道。）
    $orphanWrite = Invoke-Mcp ($baseArgs + @('--access-key', $allToken)) @($init, (New-Request 11 'tools/call' @{ name = 'set_setting'; arguments = @{ key = 'AlwaysOnTop'; value = 'false' } }))
    $orphanText = $orphanWrite[1].result.content[0].text
    Assert-True ($orphanWrite[1].result.isError -and $orphanText.Contains('APP_NOT_RUNNING')) "Write without a running App must report APP_NOT_RUNNING, got: $orphanText"

    Write-Output "MCP_LEGACY_TOOLS=$($legacyNames -join ',')"
    Write-Output "MCP_READ_KEY_TOOLS=$($readNames -join ',')"
    Write-Output "MCP_ALL_KEY_TOOLS=$($allNames -join ',')"
    Write-Output 'MCP_SMOKE=PASS'
}
finally {
    if ($createdDataRoot -and (Test-Path -LiteralPath $DataRoot)) {
        Remove-Item -LiteralPath $DataRoot -Recurse -Force
    }
}
