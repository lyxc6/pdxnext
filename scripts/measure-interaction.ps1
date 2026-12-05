<#
.SYNOPSIS
    PdxNext 交互性能测量工具（基于 Windows App SDK winapp perf 与 winapp ui）。

.DESCRIPTION
    自动化驱动 PdxNext 执行标准交互场景（如导航切页、长列表滚动），用 winapp perf 采集 ETW，
    再交给 scripts/perf-report.ps1 按 marker 窗口自算 Max Frame / p95 / GenerateItems / GC。
    阈值与基线统一来自 scripts/perf-budgets.json；脚本本身不再写死任何判定阈值。

.PARAMETER Scenario
    测量场景：Navigation（导航切页）、Scroll（长列表滚动）、All（全量综合）、Custom（自定义）、Mcp（MCP 新手引导）。

.PARAMETER Page
    滚动场景的目标页面：Achievements（默认）、Mods、ModLibrary、Saves。

.PARAMETER Selector
    自定义场景的目标 UIA 控件 AutomationId。

.PARAMETER ExePath
    PdxLauncher.App.exe 的路径；若未指定则自动定位当前工作树的 Release 产物。

.PARAMETER TargetPid
    指定已有进程 PID 进行 attach 录制；若为 0 则由脚本启动干净实例。
    注意：attach 到已有实例时测量结束不会结束它（只有脚本自己启动的实例才会清理）。

.PARAMETER OutputDir
    ETW trace 输出目录，默认为 .scratch\perf\<时间戳>-<场景>。

.PARAMETER DurationSeconds
    ETW 录制最大时长上限（默认 60 秒）。

.PARAMETER WarmupSeconds
    实例启动后的静置稳定等待时间（默认 3 秒）。

.PARAMETER NoRestart
    若已存在本目录实例，不结束并直接复用（默认重启以保证首访开销真实）。

.PARAMETER KeepRunning
    测量结束后保持应用运行（脚本自己启动的实例默认会结束；加此开关则保留）。

.PARAMETER Prune
    测量前清理 .scratch\perf 下超过 -PruneKeep 份的历史 capture 目录（opt-in，默认绝不删除）。

.PARAMETER PruneKeep
    与 -Prune 配合，保留最近 N 份 capture（默认 20）。

.PARAMETER Json
    输出原始 JSON 结果供自动化流水线解析。

.EXITCODES
    0 通过（含 PERF_RESULT=PASS/UNKNOWN 的非硬门禁情况，UNKNOWN 为 7）
    1 依赖缺失（无 winapp）
    2 参数错误
    3 没有可执行文件
    4 未能获取目标进程 PID
    5 winapp perf start 失败
    6 性能硬门禁未过（PERF_RESULT=FAIL）
    7 指标不足无法判定（PERF_RESULT=UNKNOWN）
#>

[CmdletBinding()]
param(
    [ValidateSet('Navigation', 'Scroll', 'All', 'Custom', 'Mcp')]
    [string]$Scenario = 'Navigation',

    [ValidateSet('Achievements', 'Mods', 'ModLibrary', 'Saves')]
    [string]$Page = 'Achievements',

    [string]$Selector = '',
    [string]$ExePath = '',
    [int]$TargetPid = 0,
    [string]$OutputDir = '',
    [int]$DurationSeconds = 60,
    [int]$WarmupSeconds = 3,
    [switch]$NoRestart,
    [switch]$KeepRunning,
    [switch]$Prune,
    [int]$PruneKeep = 20,
    [switch]$Json
)

$ErrorActionPreference = 'Stop'

# ---------------------------------------------------------------- 依赖校验
if (-not (Get-Command winapp -ErrorAction SilentlyContinue)) {
    Write-Error "[错误] 未在系统 PATH 中找到 winapp CLI。请确认已安装 Windows App SDK CLI (winapp.exe)。"
    exit 1
}
$reportScript = Join-Path $PSScriptRoot 'perf-report.ps1'
if (-not (Test-Path -LiteralPath $reportScript)) {
    Write-Error "[错误] 找不到指标计算器: $reportScript"
    exit 2
}
$budgetsPath = Join-Path $PSScriptRoot 'perf-budgets.json'
if (-not (Test-Path -LiteralPath $budgetsPath)) {
    Write-Error "[错误] 找不到阈值文件: $budgetsPath"
    exit 2
}

$repoRoot = Split-Path -Parent $PSScriptRoot

# ---------------------------------------------------------------- 定位 Exe
if ([string]::IsNullOrWhiteSpace($ExePath)) {
    $candidatePaths = @(
        (Join-Path $repoRoot 'src\PdxLauncher.App\bin\x64\Release\net11.0-windows10.0.26100.0\win-x64\PdxLauncher.App.exe'),
        (Join-Path $repoRoot 'src\PdxLauncher.App\bin\x64\Release\net10.0-windows10.0.26100.0\win-x64\PdxLauncher.App.exe')
    )
    foreach ($cand in $candidatePaths) {
        if (Test-Path -LiteralPath $cand) {
            $ExePath = $cand
            break
        }
    }
}
if (-not (Test-Path -LiteralPath $ExePath)) {
    Write-Error "[错误] 找不到已构建的可执行文件: $ExePath`n请先在仓库根目录执行: cmd /c dev.cmd build"
    exit 3
}
$ExePath = (Resolve-Path -LiteralPath $ExePath).Path
$procHelper = Join-Path $PSScriptRoot 'pdx-app-process.ps1'

# ---------------------------------------------------------------- 可选清理（opt-in）
if ($Prune) {
    $perfRoot = Join-Path $repoRoot '.scratch\perf'
    if (Test-Path -LiteralPath $perfRoot) {
        $dirs = @(Get-ChildItem -LiteralPath $perfRoot -Directory | Sort-Object LastWriteTime -Descending)
        if ($dirs.Count -gt $PruneKeep) {
            $removeCount = $dirs.Count - $PruneKeep
            Write-Host "[Prune] 删除 $removeCount 份旧 capture（保留最近 $PruneKeep 份）..." -ForegroundColor Yellow
            foreach ($old in ($dirs | Select-Object -Skip $PruneKeep)) {
                Remove-Item -LiteralPath $old.FullName -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }
}

# ---------------------------------------------------------------- 准备进程
$startedByScript = $false
if ($TargetPid -eq 0) {
    if (-not $NoRestart) {
        Write-Host "正在结束本工作树旧实例以确保冷启动/首访测量口径一致..." -ForegroundColor Cyan
        & pwsh -NoProfile -ExecutionPolicy Bypass -File $procHelper -Action stop -Exe $ExePath | Out-Null
        Start-Sleep -Milliseconds 800
    }

    $statusOutput = & pwsh -NoProfile -ExecutionPolicy Bypass -File $procHelper -Action status -Exe $ExePath
    $localPids = @()
    foreach ($line in $statusOutput) {
        if ($line -match '^LOCAL_PIDS=(?<pids>.*)$' -and $Matches['pids']) {
            $localPids = @($Matches['pids'] -split ',' | ForEach-Object { [int]$_ })
        }
    }
    if ($localPids.Count -gt 0 -and $NoRestart) {
        $TargetPid = $localPids[0]
        Write-Host "复用已存活实例 PID: $TargetPid（测量结束不会结束它）" -ForegroundColor Cyan
    } else {
        Write-Host "正在启动目标应用: $ExePath" -ForegroundColor Cyan
        # CreateProcess（UseShellExecute = $false）：未签名 exe 在 worktree / Low IL 目录里
        # 走 ShellExecute 会弹「打开文件 - 安全警告」并让测量卡住。
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $ExePath
        $psi.UseShellExecute = $false
        $psi.WorkingDirectory = Split-Path -Parent $ExePath
        [System.Diagnostics.Process]::Start($psi) | Out-Null
        $startedByScript = $true

        $waitOutput = & pwsh -NoProfile -ExecutionPolicy Bypass -File $procHelper -Action wait -Exe $ExePath -TimeoutSeconds 15
        foreach ($line in $waitOutput) {
            if ($line -match '^PID=(?<pid>\d+)') {
                $TargetPid = [int]$Matches['pid']
                break
            }
        }
    }
} else {
    Write-Host "使用指定进程 PID: $TargetPid（attach 模式，测量结束不会结束它）" -ForegroundColor Cyan
}

if ($TargetPid -le 0) {
    Write-Error "[错误] 未能获取到目标应用进程 PID。"
    exit 4
}

Write-Host "目标进程就绪: PID $TargetPid，等待 ${WarmupSeconds} 秒稳定..." -ForegroundColor Green
Start-Sleep -Seconds $WarmupSeconds

# ---------------------------------------------------------------- 输出目录
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $OutputDir = Join-Path $repoRoot ".scratch\perf\$timestamp-$Scenario"
}
if (-not (Test-Path -LiteralPath $OutputDir)) {
    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
}
$OutputDir = (Resolve-Path -LiteralPath $OutputDir).Path

# ---------------------------------------------------------------- 环境记录
$envInfo = [ordered]@{}
try {
    $envInfo.DpiScale = (Get-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name LogPixels -ErrorAction SilentlyContinue).LogPixels
} catch { $envInfo.DpiScale = $null }
try {
    Add-Type -AssemblyName System.Windows.Forms -ErrorAction SilentlyContinue
    $envInfo.Resolution = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Width.ToString() + 'x' + [System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Height.ToString()
} catch { $envInfo.Resolution = $null }
$envInfo.WindowsBuild = [System.Environment]::OSVersion.Version.Build
try { $envInfo.WinappVersion = (& winapp --version 2>&1 | Select-Object -First 1) } catch { $envInfo.WinappVersion = $null }
$envInfo.ExeTimestamp = (Get-Item -LiteralPath $ExePath).LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss')
$b = Get-Content -LiteralPath $budgetsPath -Raw -Encoding UTF8 | ConvertFrom-Json
$envDiff = @()
if ($envInfo.Resolution -and $envInfo.Resolution -ne $b.environment.baselineResolution) {
    $envDiff += "分辨率 $($envInfo.Resolution) != 基线 $($b.environment.baselineResolution)"
}
if ($envInfo.WindowsBuild -and [int]$envInfo.WindowsBuild -lt [int]$b.environment.minWindowsBuild) {
    $envDiff += "Windows build $($envInfo.WindowsBuild) < 基线 $($b.environment.minWindowsBuild)"
}
if ($envDiff.Count -gt 0) {
    Write-Host "[ENV-DIFF] $($envDiff -join '; ')" -ForegroundColor Yellow
    Write-Host "[ENV-DIFF] 只做同机同会话改前改后对照，不跨机比绝对值。" -ForegroundColor Yellow
}

# ---------------------------------------------------------------- 启动 ETW 录制
# 默认 512 MiB：旧版 1024 导致单轮目录 200 MB、.scratch/perf 累计 8 GB。
Write-Host "启动 ETW 性能录制 (时长上限: ${DurationSeconds}s, 输出: $OutputDir)..." -ForegroundColor Cyan
$startRaw = winapp perf start -a $TargetPid --output $OutputDir --duration-sec $DurationSeconds --max-size-mib 512 --json
$startObj = $startRaw | ConvertFrom-Json
$captureId = $startObj.id
if (-not $captureId) {
    Write-Error "[错误] winapp perf start 启动失败: $startRaw"
    exit 5
}

$scrollWarnings = [System.Collections.Generic.List[string]]::new()

function Invoke-Scroll {
    param([string]$ListId, [string]$Direction, [int]$Times)
    for ($i = 0; $i -lt $Times; $i++) {
        $out = & winapp ui scroll $ListId -a $TargetPid --direction $Direction 2>&1
        $text = ($out | ForEach-Object { $_.ToString() }) -join ' '
        if ($text -match 'not found|error|failed|No element|Unable') {
            [void]$scrollWarnings.Add("scroll-failed $ListId $Direction #$i : $text")
        }
        Start-Sleep -Milliseconds 400
    }
}

# 导航到某页后，等目标列表真正出现在 UIA 树里再滚动。
# 固定 sleep 3 秒对 ModLibrary（要加载 mod 列表）不够，会让整个滚动窗口变成空场景。
function Wait-ForElement {
    param([string]$AutomationId, [int]$TimeoutSeconds = 15)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $inspect = & winapp ui inspect -a $TargetPid 2>&1
        $text = ($inspect | ForEach-Object { $_.ToString() }) -join "`n"
        if ($text -match [regex]::Escape($AutomationId)) {
            return $true
        }
        Start-Sleep -Milliseconds 500
    }
    return $false
}

try {
    winapp perf mark $captureId --name "benchmark-start" | Out-Null

    if ($Scenario -eq 'Navigation' -or $Scenario -eq 'All') {
        Write-Host "[场景: 导航切页] 开始执行 4 核心页轮切..." -ForegroundColor Yellow
        $navSteps = @(
            @{ Id = 'nav-playsets'; Control = 'navPlaySets' },
            @{ Id = 'nav-modlibrary'; Control = 'navModLibrary' },
            @{ Id = 'nav-saves'; Control = 'navSaves' },
            @{ Id = 'nav-achievements'; Control = 'navAchievements' }
        )
        foreach ($step in $navSteps) {
            winapp perf mark $captureId --name "$($step.Id)-start" | Out-Null
            $out = & winapp ui invoke $step.Control -a $TargetPid 2>&1
            if ($LASTEXITCODE -ne 0) { Write-Host "WARN invoke-failed $($step.Control): $($out -join ' ')" -ForegroundColor Yellow }
            Start-Sleep -Seconds 3
            winapp perf mark $captureId --name "$($step.Id)-end" | Out-Null
        }
    }

    if ($Scenario -eq 'Scroll' -or $Scenario -eq 'All') {
        Write-Host "[场景: 列表滚动] 目标页面: $Page..." -ForegroundColor Yellow
        $listId = 'listAchievements'
        switch ($Page) {
            'Achievements' {
                & winapp ui invoke navAchievements -a $TargetPid 2>&1 | Out-Null
                Start-Sleep -Seconds 2
                $listId = 'listAchievements'
            }
            'Mods' {
                & winapp ui invoke navPlaySets -a $TargetPid 2>&1 | Out-Null
                Start-Sleep -Seconds 2
                $listId = 'lstMods'
            }
            'ModLibrary' {
                & winapp ui invoke navModLibrary -a $TargetPid 2>&1 | Out-Null
                Start-Sleep -Seconds 2
                $listId = 'lstModLibrary'
            }
            'Saves' {
                & winapp ui invoke navSaves -a $TargetPid 2>&1 | Out-Null
                Start-Sleep -Seconds 2
                $listId = 'listSaves'
            }
        }

        # 等列表真正出现（Mod 库要加载 mod 列表，可能超过 2 秒），否则整段滚动会落空。
        if (-not (Wait-ForElement -AutomationId $listId -TimeoutSeconds 20)) {
            [void]$scrollWarnings.Add("element-timeout $listId：导航后 20 秒仍未见该列表，滚动窗口可能为空")
        }

        winapp perf mark $captureId --name "scroll-start" | Out-Null
        Invoke-Scroll -ListId $listId -Direction down -Times 5
        Start-Sleep -Milliseconds 500
        Invoke-Scroll -ListId $listId -Direction up -Times 5
        winapp perf mark $captureId --name "scroll-end" | Out-Null
        Start-Sleep -Seconds 2
    }

    if ($Scenario -eq 'Mcp') {
        Write-Host "[场景: MCP 新手引导] 设置 → MCP → 新手页 → 返回..." -ForegroundColor Yellow
        winapp perf mark $captureId --name "mcp-settings-start" | Out-Null
        & winapp ui invoke navSettings -a $TargetPid 2>&1 | Out-Null
        Start-Sleep -Milliseconds 800
        & winapp ui invoke navSettingsMcp -a $TargetPid 2>&1 | Out-Null
        Start-Sleep -Seconds 2
        winapp perf mark $captureId --name "mcp-settings-end" | Out-Null

        winapp perf mark $captureId --name "mcp-guide-open-start" | Out-Null
        & winapp ui invoke btnOpenMcpGuide -a $TargetPid 2>&1 | Out-Null
        Start-Sleep -Seconds 2
        winapp perf mark $captureId --name "mcp-guide-open-end" | Out-Null

        winapp perf mark $captureId --name "mcp-guide-scroll-start" | Out-Null
        Invoke-Scroll -ListId 'scrMcpGuide' -Direction down -Times 5
        Invoke-Scroll -ListId 'scrMcpGuide' -Direction up -Times 5
        winapp perf mark $captureId --name "mcp-guide-scroll-end" | Out-Null

        winapp perf mark $captureId --name "mcp-guide-close-start" | Out-Null
        & winapp ui invoke btnMcpGuideBack -a $TargetPid 2>&1 | Out-Null
        Start-Sleep -Seconds 2
        winapp perf mark $captureId --name "mcp-guide-close-end" | Out-Null
    }

    if ($Scenario -eq 'Custom') {
        Write-Host "[场景: 自定义] 触发控件: $Selector..." -ForegroundColor Yellow
        winapp perf mark $captureId --name "custom-start" | Out-Null
        if (-not [string]::IsNullOrWhiteSpace($Selector)) {
            & winapp ui invoke $Selector -a $TargetPid 2>&1 | Out-Null
        }
        Start-Sleep -Seconds 4
        winapp perf mark $captureId --name "custom-end" | Out-Null
    }

    winapp perf mark $captureId --name "benchmark-end" | Out-Null
}
finally {
    Write-Host "停止 ETW 录制..." -ForegroundColor Cyan
    winapp perf stop $captureId --json 2>&1 | Out-Null
}

# ---------------------------------------------------------------- 指标分析（交给 perf-report.ps1）
# winapp 的 analysis/*.ndjson 是按需生成的：必须先跑一次 analyze 才会解码出缓存。
# 这里跑一次轻量的 summary（结果丢弃），只为把 calls/elements/events/gc 落盘。
Write-Host "正在解码 ETW 跟踪数据 ($OutputDir)..." -ForegroundColor Cyan
& winapp perf analyze $OutputDir --view summary --json 2>&1 | Out-Null
if (-not (Test-Path -LiteralPath (Join-Path $OutputDir 'analysis\calls.ndjson'))) {
    Write-Warning "winapp 未生成 analysis/calls.ndjson；perf-report 将无法自算指标（可能是 0 事件 trace 或解码失败）"
}

Write-Host "正在计算指标..." -ForegroundColor Cyan
$reportArgs = @('-File', $reportScript, '-CaptureDir', $OutputDir, '-ExpectedScenarios', $Scenario, '-NoCrossCheck')
$reportRaw = & pwsh -NoProfile -ExecutionPolicy Bypass @reportArgs 2>&1
$reportExit = $LASTEXITCODE
$reportText = ($reportRaw | ForEach-Object { $_.ToString() }) -join "`n"
Write-Host $reportText

if ($scrollWarnings.Count -gt 0) {
    Write-Host '' -ForegroundColor Yellow
    Write-Host '### 交互驱动警告' -ForegroundColor Yellow
    foreach ($w in $scrollWarnings) { Write-Host "WARN $w" -ForegroundColor Yellow }
}

# ---------------------------------------------------------------- 环境行与 JSON
Write-Host ''
Write-Host "ENV resolution=$($envInfo.Resolution) dpi=$($envInfo.DpiScale) winBuild=$($envInfo.WindowsBuild)"
Write-Host "ENV winapp=$($envInfo.WinappVersion) exeTimestamp=$($envInfo.ExeTimestamp)"
Write-Host "TRACE_DIR=$OutputDir"

if ($Json) {
    $perfJsonPath = Join-Path $OutputDir '.perf.json'
    if (Test-Path -LiteralPath $perfJsonPath) {
        Write-Host '--- PERF_JSON_BEGIN ---'
        Get-Content -LiteralPath $perfJsonPath -Raw -Encoding UTF8
        Write-Host '--- PERF_JSON_END ---'
    }
}

# ---------------------------------------------------------------- 收尾清理
# 只有脚本自己启动的实例才结束；attach 到已有 PID 一律保留。
if ($startedByScript -and -not $KeepRunning) {
    Write-Host "测量结束，停止本脚本启动的测试实例 (PID: $TargetPid)..." -ForegroundColor Cyan
    & pwsh -NoProfile -ExecutionPolicy Bypass -File $procHelper -Action stop -Exe $ExePath | Out-Null
} elseif ($TargetPid -gt 0) {
    Write-Host "测量结束，保留进程 PID $TargetPid（非本脚本启动或 -KeepRunning）。" -ForegroundColor Green
}

Write-Host "交互性能测量执行完毕。" -ForegroundColor Green

# perf-report 退出码：0=PASS, 6=FAIL, 7=UNKNOWN；直通给 dev.cmd perf
exit $reportExit
