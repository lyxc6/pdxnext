<#
.SYNOPSIS
    PdxNext 交互性能测量工具（基于 Windows App SDK winapp perf 与 winapp ui）。

.DESCRIPTION
    自动化驱动 PdxNext 执行标准交互场景（如导航切页、长列表滚动），
    采集精确的 WinUI 3 ETW 帧事件与热点分析，并输出机器与人工均可读的性能指标报告。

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

.PARAMETER OutputDir
    ETW trace 输出目录，默认为 .scratch\perf\<时间戳>-<场景>。

.PARAMETER DurationSeconds
    ETW 录制最大时长上限（默认 60 秒）。

.PARAMETER WarmupSeconds
    实例启动后的静置稳定等待时间（默认 3 秒）。

.PARAMETER NoRestart
    若已存在本目录实例，不结束并直接复用（默认重启以保证首访开销真实）。

.PARAMETER KeepRunning
    测量结束后保持应用运行，不强制结束。

.PARAMETER Json
    输出原始 JSON 结果供自动化流水线解析。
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
    [switch]$Json
)

$ErrorActionPreference = 'Stop'

# 1. 依赖校验
if (-not (Get-Command winapp -ErrorAction SilentlyContinue)) {
    Write-Error "[错误] 未在系统 PATH 中找到 winapp CLI。请确认已安装 Windows App SDK CLI (winapp.exe)。"
    exit 1
}

$repoRoot = Split-Path -Parent $PSScriptRoot

# 2. 定位 Exe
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

# 3. 准备进程
if ($TargetPid -eq 0) {
    if (-not $NoRestart) {
        Write-Host "正在结束本工作树旧实例以确保冷启动/首访测量口径一致..." -ForegroundColor Cyan
        & pwsh -NoProfile -ExecutionPolicy Bypass -File $procHelper -Action stop -Exe $ExePath | Out-Null
        Start-Sleep -Milliseconds 800
    }

    # 检查是否已有实例存活
    $statusOutput = & pwsh -NoProfile -ExecutionPolicy Bypass -File $procHelper -Action status -Exe $ExePath
    $localPids = @()
    foreach ($line in $statusOutput) {
        if ($line -match '^LOCAL_PIDS=(?<pids>.*)$' -and $Matches['pids']) {
            $localPids = @($Matches['pids'] -split ',' | ForEach-Object { [int]$_ })
        }
    }
    if ($localPids.Count -gt 0 -and $NoRestart) {
        $TargetPid = $localPids[0]
        Write-Host "复用已存活实例 PID: $TargetPid" -ForegroundColor Cyan
    } else {
        Write-Host "正在启动目标应用: $ExePath" -ForegroundColor Cyan
        # CreateProcess（UseShellExecute = $false）：未签名 exe 在 worktree / Low IL 目录里
        # 走 ShellExecute 会弹「打开文件 - 安全警告」并让测量卡住。
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $ExePath
        $psi.UseShellExecute = $false
        $psi.WorkingDirectory = Split-Path -Parent $ExePath
        [System.Diagnostics.Process]::Start($psi) | Out-Null

        $waitOutput = & pwsh -NoProfile -ExecutionPolicy Bypass -File $procHelper -Action wait -Exe $ExePath -TimeoutSeconds 15
        foreach ($line in $waitOutput) {
            if ($line -match '^PID=(?<pid>\d+)') {
                $TargetPid = [int]$Matches['pid']
                break
            }
        }
    }
}

if ($TargetPid -le 0) {
    Write-Error "[错误] 未能获取到目标应用进程 PID。"
    exit 4
}

Write-Host "目标进程就绪: PID $TargetPid，等待 ${WarmupSeconds} 秒稳定..." -ForegroundColor Green
Start-Sleep -Seconds $WarmupSeconds

# 4. 准备输出目录
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $OutputDir = Join-Path $repoRoot ".scratch\perf\$timestamp-$Scenario"
}
if (-not (Test-Path -LiteralPath $OutputDir)) {
    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
}
$OutputDir = (Resolve-Path -LiteralPath $OutputDir).Path

# 5. 启动 ETW 性能追踪
Write-Host "启动 ETW 性能录制 (时长上限: ${DurationSeconds}s, 输出: $OutputDir)..." -ForegroundColor Cyan
$startRaw = winapp perf start -a $TargetPid --output $OutputDir --duration-sec $DurationSeconds --max-size-mib 1024 --json
$startObj = $startRaw | ConvertFrom-Json
$captureId = $startObj.id
if (-not $captureId) {
    Write-Error "[错误] winapp perf start 启动失败: $startRaw"
    exit 5
}

try {
    # 6. 执行交互场景
    winapp perf mark $captureId --name "benchmark-start" | Out-Null

    if ($Scenario -eq 'Navigation' -or $Scenario -eq 'All') {
        Write-Host "[场景: 导航切页] 开始执行 4 核心页轮切..." -ForegroundColor Yellow

        winapp perf mark $captureId --name "nav-playsets-start" | Out-Null
        winapp ui invoke navPlaySets -a $TargetPid | Out-Null
        Start-Sleep -Seconds 3
        winapp perf mark $captureId --name "nav-playsets-end" | Out-Null

        winapp perf mark $captureId --name "nav-modlibrary-start" | Out-Null
        winapp ui invoke navModLibrary -a $TargetPid | Out-Null
        Start-Sleep -Seconds 3
        winapp perf mark $captureId --name "nav-modlibrary-end" | Out-Null

        winapp perf mark $captureId --name "nav-saves-start" | Out-Null
        winapp ui invoke navSaves -a $TargetPid | Out-Null
        Start-Sleep -Seconds 3
        winapp perf mark $captureId --name "nav-saves-end" | Out-Null

        winapp perf mark $captureId --name "nav-achievements-start" | Out-Null
        winapp ui invoke navAchievements -a $TargetPid | Out-Null
        Start-Sleep -Seconds 3
        winapp perf mark $captureId --name "nav-achievements-end" | Out-Null
    }

    if ($Scenario -eq 'Scroll' -or $Scenario -eq 'All') {
        Write-Host "[场景: 列表滚动] 目标页面: $Page..." -ForegroundColor Yellow

        $listId = 'listAchievements'
        if ($Page -eq 'Achievements') {
            winapp ui invoke navAchievements -a $TargetPid | Out-Null
            Start-Sleep -Seconds 3
            $listId = 'listAchievements'
        } elseif ($Page -eq 'Mods') {
            winapp ui invoke navPlaySets -a $TargetPid | Out-Null
            Start-Sleep -Seconds 3
            $listId = 'listActiveMods'
        } elseif ($Page -eq 'ModLibrary') {
            winapp ui invoke navModLibrary -a $TargetPid | Out-Null
            Start-Sleep -Seconds 3
            $listId = 'listModLibrary'
        } elseif ($Page -eq 'Saves') {
            winapp ui invoke navSaves -a $TargetPid | Out-Null
            Start-Sleep -Seconds 3
            $listId = 'listSaves'
        }

        winapp perf mark $captureId --name "scroll-start" | Out-Null
        for ($i = 0; $i -lt 5; $i++) {
            winapp ui scroll $listId -a $TargetPid --direction down 2>&1 | Out-Null
            Start-Sleep -Milliseconds 400
        }
        Start-Sleep -Milliseconds 500
        for ($i = 0; $i -lt 5; $i++) {
            winapp ui scroll $listId -a $TargetPid --direction up 2>&1 | Out-Null
            Start-Sleep -Milliseconds 400
        }
        winapp perf mark $captureId --name "scroll-end" | Out-Null
        Start-Sleep -Seconds 2
    }

    if ($Scenario -eq 'Mcp') {
        Write-Host "[场景: MCP 新手引导] 设置 → MCP → 新手页 → 返回..." -ForegroundColor Yellow
        winapp perf mark $captureId --name "mcp-settings-start" | Out-Null
        winapp ui invoke navSettings -a $TargetPid | Out-Null
        Start-Sleep -Milliseconds 800
        winapp ui invoke navSettingsMcp -a $TargetPid | Out-Null
        Start-Sleep -Seconds 2
        winapp perf mark $captureId --name "mcp-settings-end" | Out-Null

        winapp perf mark $captureId --name "mcp-guide-open-start" | Out-Null
        winapp ui invoke btnOpenMcpGuide -a $TargetPid | Out-Null
        Start-Sleep -Seconds 2
        winapp perf mark $captureId --name "mcp-guide-open-end" | Out-Null

        winapp perf mark $captureId --name "mcp-guide-scroll-start" | Out-Null
        for ($i = 0; $i -lt 5; $i++) {
            winapp ui scroll scrMcpGuide -a $TargetPid --direction down 2>&1 | Out-Null
            Start-Sleep -Milliseconds 400
        }
        for ($i = 0; $i -lt 5; $i++) {
            winapp ui scroll scrMcpGuide -a $TargetPid --direction up 2 2>&1 | Out-Null
            Start-Sleep -Milliseconds 400
        }
        winapp perf mark $captureId --name "mcp-guide-scroll-end" | Out-Null

        winapp perf mark $captureId --name "mcp-guide-close-start" | Out-Null
        winapp ui invoke btnMcpGuideBack -a $TargetPid | Out-Null
        Start-Sleep -Seconds 2
        winapp perf mark $captureId --name "mcp-guide-close-end" | Out-Null
    }

    if ($Scenario -eq 'Custom') {
        Write-Host "[场景: 自定义] 触发控件: $Selector..." -ForegroundColor Yellow
        winapp perf mark $captureId --name "custom-start" | Out-Null
        if (-not [string]::IsNullOrWhiteSpace($Selector)) {
            winapp ui invoke $Selector -a $TargetPid | Out-Null
        }
        Start-Sleep -Seconds 4
        winapp perf mark $captureId --name "custom-end" | Out-Null
    }

    winapp perf mark $captureId --name "benchmark-end" | Out-Null
}
finally {
    # 7. 停止录制
    Write-Host "停止 ETW 录制..." -ForegroundColor Cyan
    winapp perf stop $captureId --json 2>&1 | Out-Null
}

# 8. 性能分析
Write-Host "正在解析 ETW 跟踪数据 ($OutputDir)..." -ForegroundColor Cyan

$lockFile = Join-Path $OutputDir '.analysis.lock'
if (Test-Path -LiteralPath $lockFile) {
    [System.IO.File]::Delete($lockFile)
}

$summaryRaw = winapp perf analyze $OutputDir --view summary --json
$summary = $summaryRaw | ConvertFrom-Json

$hotspotsRaw = winapp perf analyze $OutputDir --view hotspots --limit 10 --json
$hotspots = $hotspotsRaw | ConvertFrom-Json

$elementsRaw = winapp perf analyze $OutputDir --view elements --limit 10 --json
$elements = $elementsRaw | ConvertFrom-Json

$gcRaw = winapp perf analyze $OutputDir --view gc --json
$gc = $gcRaw | ConvertFrom-Json

# 9. 格式化报告
$report = [System.Text.StringBuilder]::new()
[void]$report.AppendLine("")
[void]$report.AppendLine("## 交互性能测量报告 ($Scenario)")
[void]$report.AppendLine("")
[void]$report.AppendLine("- **测量时间**: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')")
[void]$report.AppendLine("- **目标程序**: $ExePath (PID: $TargetPid)")
[void]$report.AppendLine("- **Trace 归档**: $OutputDir")
[void]$report.AppendLine("")

[void]$report.AppendLine("### 1. 核心帧指标 (Frames Summary)")
[void]$report.AppendLine("")
[void]$report.AppendLine("| 指标项 | 实测数值 | 建议预算阈值 | 裁决 |")
[void]$report.AppendLine("| :--- | :--- | :--- | :--- |")

$maxFrame = 0.0
$p95Frame = 0.0
$totalFrames = 0
$longFrames = 0

$frameRow = $null
if ($summary.frames) {
    $maxFrame = [double]$summary.frames.maxMs
    $p95Frame = [double]$summary.frames.p95Ms
    $totalFrames = [int]$summary.frames.total
    $longFrames = [int]$summary.frames.longFrames
    $maxFrameText = "$([math]::Round($maxFrame, 1))"
    $p95FrameText = "$([math]::Round($p95Frame, 1))"
} else {
    # winapp 0.8 把帧指标放进了 summary.rows 的 phase:Frame 行。
    $frameRow = @($summary.rows | Where-Object { $_.name -eq 'Frame' -and $_.kind -eq 'phase' } | Select-Object -First 1)
    if ($frameRow) {
        $maxFrame = [double]$frameRow.maxMs
        $p95Frame = [double]$frameRow.p95Ms
        $totalFrames = [int]$frameRow.count
        $longFrames = @($summary.rows | Where-Object { $_.name -eq 'Frame' }).Count
        $maxFrameText = "$([math]::Round($maxFrame, 1))"
        $p95FrameText = "$([math]::Round($p95Frame, 1))"
    } else {
        $maxFrameText = 'n/a'
        $p95FrameText = 'n/a'
    }
}

$maxVerdict = if ([string]::IsNullOrEmpty($maxFrameText)) { '[N/A]' } elseif ($maxFrame -le 500) { "[PASS]" } elseif ($maxFrame -le 800) { "[WARN]" } else { "[FAIL] (>800ms)" }
$p95Verdict = if ([string]::IsNullOrEmpty($p95FrameText)) { '[N/A]' } elseif ($p95Frame -le 33.3) { "[PASS]" } elseif ($p95Frame -le 50.0) { "[WARN]" } else { "[FAIL] (>50ms)" }

[void]$report.AppendLine("| 总帧数 (Total Frames) | $totalFrames | — | [INFO] |")
[void]$report.AppendLine("| 长帧数 (>16.6ms) | $longFrames | — | [INFO] |")
[void]$report.AppendLine("| 最大单帧耗时 (Max Frame) | **$maxFrameText ms** | ≤ 500.0 ms | $maxVerdict |")
[void]$report.AppendLine("| 帧时间 p95 (P95 Frame) | **$p95FrameText ms** | ≤ 33.3 ms (30fps) | $p95Verdict |")

$gcCount = if ($gc -and $gc.intervals) { $gc.intervals.Count } else { 0 }
[void]$report.AppendLine("| 录制期间 GC 触发数 | $gcCount 次 | 低频无尖峰 | [INFO] |")
[void]$report.AppendLine("")

[void]$report.AppendLine("### 2. UI 耗时热点 (Top Hotspots)")
[void]$report.AppendLine("")
[void]$report.AppendLine("| 耗时占比 | 自耗时间 (Self Ms) | 调用次数 | 方法 / 操作 |")
[void]$report.AppendLine("| :--- | :--- | :--- | :--- |")

if ($hotspots.items) {
    foreach ($item in ($hotspots.items | Select-Object -First 6)) {
        $pct = "$([math]::Round([double]$item.percentage, 1))%"
        $selfMs = "$([math]::Round([double]$item.selfMs, 1)) ms"
        $calls = $item.calls
        $name = $item.name
        [void]$report.AppendLine("| $pct | $selfMs | $calls | $name |")
    }
} else {
    [void]$report.AppendLine("| — | — | — | 无显著聚合热点 |")
}
[void]$report.AppendLine("")

[void]$report.AppendLine("### 3. UI 元素耗时 (Top Elements)")
[void]$report.AppendLine("")
[void]$report.AppendLine("| 元素类型 (Element) | 总耗时 (Ms) | 实化/测量 (Generate / Measure) |")
[void]$report.AppendLine("| :--- | :--- | :--- |")

if ($elements.items) {
    foreach ($el in ($elements.items | Select-Object -First 6)) {
        $elName = $el.name
        $elTotal = "$([math]::Round([double]$el.totalMs, 1)) ms"
        $elDetail = if ($el.generateItemsMs) { "GenerateItems: $([math]::Round([double]$el.generateItemsMs, 1)) ms" } else { "Measure/Arrange: $([math]::Round([double]$el.layoutMs, 1)) ms" }
        [void]$report.AppendLine("| $elName | $elTotal | $elDetail |")
    }
} elseif ($elements.rows) {
    foreach ($el in ($elements.rows | Select-Object -First 6)) {
        $elName = $el.name
        $elTotal = "$([math]::Round([double]$el.inclusiveMs, 1)) ms"
        $elDetail = "count: $($el.count)，max: $([math]::Round([double]$el.maxMs, 1)) ms"
        [void]$report.AppendLine("| $elName | $elTotal | $elDetail |")
    }
} else {
    [void]$report.AppendLine("| — | — | 无元素明细 |")
}
[void]$report.AppendLine("")

$finalReport = $report.ToString()
Write-Host $finalReport

if ($Json) {
    @{
        Scenario = $Scenario
        TargetPid = $TargetPid
        TraceDir = $OutputDir
        Frames = $summary.frames
        Hotspots = $hotspots.items
        Elements = $elements.items
        GcCount = $gcCount
    } | ConvertTo-Json -Depth 5
}

# 10. 收尾清理
if (-not $KeepRunning -and $TargetPid -gt 0 -and (-not $NoRestart)) {
    Write-Host "测量结束，停止临时测试实例 (PID: $TargetPid)..." -ForegroundColor Cyan
    & pwsh -NoProfile -ExecutionPolicy Bypass -File $procHelper -Action stop -Exe $ExePath | Out-Null
}

Write-Host "交互性能测量执行完毕。" -ForegroundColor Green
