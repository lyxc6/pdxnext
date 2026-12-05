<#
.SYNOPSIS
    WPA XAML Frame Analysis 交叉校验：用微软官方 WPA 表复核 perf-report.ps1 的自算指标。

.DESCRIPTION
    项目主口径是 winapp perf + analysis/*.ndjson 自算（见 scripts/perf-report.ps1）。
    本脚本用 Windows Performance Toolkit 的 wpaexporter.exe 导出官方「XAML Frame Analysis」
    表，与自算的 Max/p95 对比，用于发现「自算公式或事件配对出错」。

    前提（缺一即 SKIP，不改系统、不提权）：
      1. 安装了 Windows ADK 10.1.26100.1+（WPA 版本 >= 该 ADK）；
      2. WPA 目录下 perfcore.ini 已列入 perf_xaml.dll；
      3. capture 里有成对 marker（否则无法按场景裁窗口）。

    启用 perf_xaml.dll 的步骤会打印给用户，本脚本绝不自动修改系统文件。

.PARAMETER CaptureDir
    winapp perf capture 目录（含 trace.etl、capture.json、analysis/）。

.PARAMETER ReportScript
    perf-report.ps1 路径，用于取自算命径（默认同目录）。

.PARAMETER WptRoot
    Windows Performance Toolkit 目录；默认自动探测（D:\Windows Kits\... 或 Program Files）。

.EXAMPLE
    pwsh -File scripts/perf-wpa-crosscheck.ps1 -CaptureDir .scratch/perf/20261205-203833-Scroll
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$CaptureDir,
    [string]$ReportScript = '',
    [string]$WptRoot = ''
)

$ErrorActionPreference = 'Stop'

function Write-Skip {
    param([string]$Reason)
    Write-Host "WPA_CROSSCHECK=SKIP 原因: $Reason"
    exit 0
}

# ---------------------------------------------------------------- 定位 WPT
if ([string]::IsNullOrWhiteSpace($WptRoot)) {
    $candidates = @(
        'D:\Windows Kits\10\Windows Performance Toolkit',
        'C:\Program Files (x86)\Windows Kits\10\Windows Performance Toolkit',
        'C:\Program Files\Windows Kits\10\Windows Performance Toolkit'
    )
    foreach ($c in $candidates) {
        if (Test-Path -LiteralPath (Join-Path $c 'wpaexporter.exe')) { $WptRoot = $c; break }
    }
}
if ([string]::IsNullOrWhiteSpace($WptRoot) -or -not (Test-Path -LiteralPath (Join-Path $WptRoot 'wpaexporter.exe'))) {
    Write-Skip '未找到 Windows Performance Toolkit（wpaexporter.exe）'
}

$wpaExporter = Join-Path $WptRoot 'wpaexporter.exe'
$perfXamlDll = Join-Path $WptRoot 'perf_xaml.dll'
$perfCoreIni = Join-Path $WptRoot 'perfcore.ini'

if (-not (Test-Path -LiteralPath $perfXamlDll)) {
    Write-Skip "缺少 perf_xaml.dll（需要 Windows ADK 10.1.26100.1+）：$perfXamlDll"
}
if (-not (Test-Path -LiteralPath $perfCoreIni)) {
    Write-Skip "缺少 perfcore.ini：$perfCoreIni"
}

$iniText = Get-Content -LiteralPath $perfCoreIni -Raw
if ($iniText -notmatch 'perf_xaml\.dll') {
    Write-Host 'WPA_CROSSCHECK=SKIP 原因: perfcore.ini 未启用 perf_xaml.dll'
    Write-Host ''
    Write-Host '手动启用「XAML Frame Analysis」表的步骤（本脚本不会自动修改系统文件）：'
    Write-Host "  1. 关闭所有 WPA 窗口；"
    Write-Host "  2. 用文本编辑器打开 $perfCoreIni；"
    Write-Host "  3. 在 DLL 列表中加一行：perf_xaml.dll；"
    Write-Host "  4. 保存并重启 WPA，System Activity 底部会出现 Xaml Frame Analysis。"
    Write-Host '  官方文档: https://learn.microsoft.com/windows/apps/develop/performance/winui-perf'
    exit 0
}

# ---------------------------------------------------------------- 定位 capture 与自算值
if (-not (Test-Path -LiteralPath $CaptureDir -PathType Container)) {
    Write-Skip "capture 目录不存在: $CaptureDir"
}
$CaptureDir = (Resolve-Path -LiteralPath $CaptureDir).Path
$etlPath = Join-Path $CaptureDir 'trace.etl'
$capturePath = Join-Path $CaptureDir 'capture.json'
if (-not (Test-Path -LiteralPath $etlPath)) { Write-Skip "缺少 trace.etl：$etlPath" }
if (-not (Test-Path -LiteralPath $capturePath)) { Write-Skip "缺少 capture.json：$capturePath" }

if ([string]::IsNullOrWhiteSpace($ReportScript)) { $ReportScript = Join-Path $PSScriptRoot 'perf-report.ps1' }
if (-not (Test-Path -LiteralPath $ReportScript)) { Write-Skip "找不到 perf-report.ps1：$ReportScript" }

$perfJsonPath = Join-Path $CaptureDir '.perf.json'
if (-not (Test-Path -LiteralPath $perfJsonPath)) {
    # 先生成一次自算指标
    & pwsh -NoProfile -ExecutionPolicy Bypass -File $ReportScript -CaptureDir $CaptureDir -NoCrossCheck | Out-Null
}
if (-not (Test-Path -LiteralPath $perfJsonPath)) { Write-Skip '无法生成 .perf.json（自算指标缺失）' }
$selfReport = Get-Content -LiteralPath $perfJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json

# ---------------------------------------------------------------- 取第一个成对 marker
$capture = Get-Content -LiteralPath $capturePath -Raw -Encoding UTF8 | ConvertFrom-Json
$byName = @{}
foreach ($m in @($capture.markers)) { if ($m.name) { $byName[$m.name] = $m } }
$pairs = @(
    @{ Start = 'scroll-start'; End = 'scroll-end'; Scenario = 'scroll' },
    @{ Start = 'nav-playsets-start'; End = 'nav-playsets-end'; Scenario = 'nav-playsets' },
    @{ Start = 'nav-achievements-start'; End = 'nav-achievements-end'; Scenario = 'nav-achievements' }
)
$chosen = $null
foreach ($p in $pairs) {
    if ($byName.ContainsKey($p.Start) -and $byName.ContainsKey($p.End)) { $chosen = $p; break }
}
if ($null -eq $chosen) {
    Write-Skip 'capture 里没有可用于交叉校验的成对 marker'
}

# ---------------------------------------------------------------- 导出官方表
$profilePath = Join-Path $PSScriptRoot 'perf\xaml-frame-analysis.wpaProfile'
if (-not (Test-Path -LiteralPath $profilePath)) {
    Write-Host 'WPA_CROSSCHECK=SKIP 原因: 缺少导出 profile（需在启用 perf_xaml.dll 后从 WPA 存一次）'
    Write-Host ''
    Write-Host "生成 $profilePath 的步骤："
    Write-Host '  1. 先按上面的步骤启用 perf_xaml.dll 并重启 WPA；'
    Write-Host '  2. 用 WPA 打开任意一 capture 的 trace.etl；'
    Write-Host '  3. 在 System Activity 底部点开「Xaml Frame Analysis」表，切到「All Xaml Info」视图；'
    Write-Host '  4. File → Save Profile As…，保存为 scripts\perf\xaml-frame-analysis.wpaProfile。'
    Write-Host '  本脚本不会凭空生成 profile：未启用插件时任何手写表名都无法验证是否有效。'
    exit 0
}

$outDir = Join-Path $CaptureDir 'wpa-crosscheck'
if (Test-Path -LiteralPath $outDir) { Remove-Item -LiteralPath $outDir -Recurse -Force }
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

# 时间窗口用 -range（秒），由自算窗口毫秒换算；避免依赖 marker 名称在 WPA 里的可见性差异。
$win = $selfReport.Scenarios.$($chosen.Scenario)
if ($null -eq $win) { Write-Skip "自算结果里没有场景 $($chosen.Scenario)" }
$startSec = [double]$win.StartMs / 1000.0
$endSec = [double]$win.EndMs / 1000.0

$csvArgs = @(
    '-i', $etlPath,
    '-profile', $profilePath,
    '-range', ("{0:F6}s" -f $startSec), ("{0:F6}s" -f $endSec),
    '-outputfolder', $outDir,
    '-outputformat', 'CSV'
)
$exportLog = & $wpaExporter @csvArgs 2>&1
$exportText = ($exportLog | ForEach-Object { $_.ToString() }) -join "`n"

$csvFiles = @(Get-ChildItem -LiteralPath $outDir -Filter '*.csv' -ErrorAction SilentlyContinue)
if ($csvFiles.Count -eq 0) {
    Write-Host 'WPA_CROSSCHECK=SKIP 原因: wpaexporter 未产出 CSV（表名或 profile 可能与本机 WPA 版本不匹配）'
    Write-Host '--- wpaexporter 输出（节选）---'
    Write-Host ($exportText -split "`n" | Select-Object -First 20 | Out-String)
    exit 0
}

# ---------------------------------------------------------------- 解析官方 Duration (ms)
$durations = [System.Collections.Generic.List[double]]::new()
foreach ($csv in $csvFiles) {
    $rows = @(Import-Csv -LiteralPath $csv.FullName -ErrorAction SilentlyContinue)
    if ($rows.Count -eq 0) { continue }
    $col = ($rows[0].PSObject.Properties.Name | Where-Object { $_ -match '^Duration' } | Select-Object -First 1)
    if ($null -eq $col) { continue }
    foreach ($r in $rows) {
        $raw = $r.$col
        if ([string]::IsNullOrWhiteSpace($raw)) { continue }
        $v = 0.0
        if ([double]::TryParse($raw, [ref]$v)) { $durations.Add($v) }
    }
}
if ($durations.Count -eq 0) {
    Write-Host 'WPA_CROSSCHECK=SKIP 原因: 导出的 CSV 里没有可解析的 Duration 列'
    exit 0
}
$durations.Sort()
$wpaMax = $durations[-1]
$wpaP95 = $durations[[int][math]::Ceiling($durations.Count * 0.95) - 1]

$selfMax = [double]$win.Frames.Max
$selfP95 = [double]$win.Frames.P95
$maxDiffPct = if ($selfMax -gt 0) { (($wpaMax - $selfMax) / $selfMax) * 100.0 } else { $null }
$p95DiffPct = if ($selfP95 -gt 0) { (($wpaP95 - $selfP95) / $selfP95) * 100.0 } else { $null }

Write-Host ("- 场景: {0}（窗口 {1:F0}–{2:F0} ms）" -f $chosen.Scenario, $win.StartMs, $win.EndMs)
Write-Host ("- 自算: Max {0:N1} ms / p95 {1:N1} ms（{2} 帧）" -f $selfMax, $selfP95, $win.Frames.Count)
Write-Host ("- WPA : Max {0:N1} ms / p95 {1:N1} ms（{2} 行）" -f $wpaMax, $wpaP95, $durations.Count)
if ($null -ne $maxDiffPct) { Write-Host ("- Max 偏差: {0:N1}%" -f $maxDiffPct) }
if ($null -ne $p95DiffPct) { Write-Host ("- p95 偏差: {0:N1}%" -f $p95DiffPct) }
Write-Host ("- 导出目录: {0}" -f $outDir)
Write-Host 'WPA_CROSSCHECK=OK'
exit 0
