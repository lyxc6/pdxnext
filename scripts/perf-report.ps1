<#
.SYNOPSIS
    PdxNext 交互性能指标计算器：从 winapp perf capture 目录自算帧/实化/GC/资源指标。

.DESCRIPTION
    不用 winapp 0.8 有 bug 的 `analyze --view summary`（会报「总帧数=1」）。
    指标直接来自 capture 产物：
      - capture.json: markers[]（qpc）+ processResources.samples[]
      - events.ndjson: 只读前两行推导 qpc -> ms 频率（文件可达 74 MB，不整读）
      - analysis/calls.ndjson: Frame / GenerateItems 的耗时记录
      - analysis/gc.ndjson: GC 集合与挂起区间
    按 <scenario>-start / <scenario>-end marker 裁窗口，输出逐场景表、门禁结果与 PERF_RESULT=。

.PARAMETER CaptureDir
    winapp perf start --output 指定的 capture 目录（含 capture.json / trace.etl / analysis/）。

.PARAMETER BudgetsPath
    阈值 JSON，默认与本脚本同目录的 perf-budgets.json。

.PARAMETER Json
    额外输出结构化 JSON（含逐场景指标、门禁、环境）。

.PARAMETER NoCrossCheck
    不自动调用 perf-wpa-crosscheck.ps1（默认会尝试；未启用 perf_xaml.dll 时该脚本 SKIP）。

.PARAMETER ExpectedScenarios
    本次测量期望出现的场景名（如 Navigation,Scroll）；用于区分「没跑该场景」与「跑了但取不到指标」。
    未指定时按 capture 里的 marker 自动判定：有 scroll marker 才要求 scrollP95 必须有值。

.EXAMPLE
    pwsh -File scripts/perf-report.ps1 .scratch/perf/20261205-203833-Scroll
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$CaptureDir,
    [string]$BudgetsPath = '',
    [switch]$Json,
    [switch]$NoCrossCheck,
    [string[]]$ExpectedScenarios = @()
)

$ErrorActionPreference = 'Stop'

# ---------------------------------------------------------------- 工具函数
function Get-P95NearestRank {
    param([double[]]$Values)
    if ($null -eq $Values -or $Values.Count -eq 0) { return 0.0 }
    $sorted = @($Values | Sort-Object)
    $index = [int][math]::Ceiling($sorted.Count * 0.95) - 1
    if ($index -lt 0) { $index = 0 }
    if ($index -ge $sorted.Count) { $index = $sorted.Count - 1 }
    return [double]$sorted[$index]
}

function Format-Ms {
    param([double]$Value)
    return ('{0:N1}' -f $Value)
}

function New-Metrics {
    return @{
        Frames = [System.Collections.Generic.List[double]]::new()
        GenerateItems = [System.Collections.Generic.List[double]]::new()
    }
}

function Add-ScenarioMetrics {
    param(
        [hashtable]$Metrics,
        [double]$StartMs,
        [double]$EndMs,
        [double[]]$FrameStarts,
        [double[]]$FrameDur,
        [double[]]$GenStarts,
        [double[]]$GenDur
    )
    # 处理嵌套/无序数据：FrameStarts 与 FrameDur 一一对应
    if ($FrameStarts.Count -gt 0) {
        for ($i = 0; $i -lt $FrameStarts.Count; $i++) {
            $s = $FrameStarts[$i]
            if ($s -ge $StartMs -and $s -lt $EndMs) { [void]$Metrics.Frames.Add($FrameDur[$i]) }
        }
    }
    if ($GenStarts.Count -gt 0) {
        for ($i = 0; $i -lt $GenStarts.Count; $i++) {
            $s = $GenStarts[$i]
            if ($s -ge $StartMs -and $s -lt $EndMs) { [void]$Metrics.GenerateItems.Add($GenDur[$i]) }
        }
    }
}

function Summarize-List {
    param([System.Collections.Generic.List[double]]$List)
    if ($List.Count -eq 0) {
        return @{ Count = 0; Max = 0.0; P95 = 0.0; Long = 0; Severe = 0; Valid = $false }
    }
    $arr = $List.ToArray()
    return @{
        Count  = $List.Count
        Max    = ($arr | Measure-Object -Maximum).Maximum
        P95    = Get-P95NearestRank -Values $arr
        Long   = @($arr | Where-Object { $_ -gt 16.67 }).Count
        Severe = @($arr | Where-Object { $_ -gt 100 }).Count
        Valid  = $true
    }
}

# ---------------------------------------------------------------- 参数校验
if (-not (Test-Path -LiteralPath $CaptureDir -PathType Container)) {
    Write-Error "[错误] capture 目录不存在: $CaptureDir"
    exit 2
}
$CaptureDir = (Resolve-Path -LiteralPath $CaptureDir).Path

if ([string]::IsNullOrWhiteSpace($BudgetsPath)) {
    $BudgetsPath = Join-Path $PSScriptRoot 'perf-budgets.json'
}
if (-not (Test-Path -LiteralPath $BudgetsPath)) {
    Write-Error "[错误] 找不到阈值文件: $BudgetsPath"
    exit 2
}
$budgets = Get-Content -LiteralPath $BudgetsPath -Raw -Encoding UTF8 | ConvertFrom-Json

$capturePath = Join-Path $CaptureDir 'capture.json'
$analysisDir = Join-Path $CaptureDir 'analysis'
$callsPath = Join-Path $analysisDir 'calls.ndjson'
$eventsPath = Join-Path $CaptureDir 'events.ndjson'
$eventsInAnalysis = Join-Path $analysisDir 'events.ndjson'
$gcPath = Join-Path $analysisDir 'gc.ndjson'

foreach ($required in @($capturePath, $callsPath)) {
    if (-not (Test-Path -LiteralPath $required)) {
        Write-Error "[错误] capture 产物缺失: $required"
        exit 2
    }
}
# events.ndjson 可能位于根目录或 analysis/ 子目录（winapp 版本差异）
if (-not (Test-Path -LiteralPath $eventsPath)) { $eventsPath = $eventsInAnalysis }
if (-not (Test-Path -LiteralPath $eventsPath)) {
    Write-Error "[错误] 找不到 events.ndjson（无法建立 qpc->ms 映射）"
    exit 2
}

# ---------------------------------------------------------------- qpc -> ms 映射
# events.ndjson 首行带 qpc + timeMs，第二行给出第二个点，可解出频率。
# 不整读文件：用 StreamReader 只读前几行。
$qpcOrigin = 0.0
$msOrigin = 0.0
$qpcPerMs = 0.0
$reader = New-Object System.IO.StreamReader($eventsPath, [System.Text.Encoding]::UTF8)
try {
    $first = $reader.ReadLine()
    $second = $reader.ReadLine()
} finally {
    $reader.Dispose()
}
$firstObj = $null
if ($first) { $firstObj = $first | ConvertFrom-Json }
if ($null -eq $firstObj -or -not $firstObj.qpc -or $null -eq $firstObj.timeMs) {
    Write-Error "[错误] events.ndjson 首行缺少 qpc/timeMs，无法建立时间映射"
    exit 2
}
$qpcOrigin = [double]$firstObj.qpc
$msOrigin = [double]$firstObj.timeMs
if ($second) {
    $secondObj = $second | ConvertFrom-Json
    $dq = [double]$secondObj.qpc - $qpcOrigin
    $dm = [double]$secondObj.timeMs - $msOrigin
    if ($dq -gt 0 -and $dm -gt 0) { $qpcPerMs = $dq / $dm }
}
if ($qpcPerMs -le 0) {
    # 退路：Windows QPC 通常 10 MHz（10000 ticks/ms），但不同硬件可能不同。
    # 这里只作兜底，正常路径必须来自 events.ndjson 的两个实测点。
    $qpcPerMs = 10000.0
    Write-Warning "无法从 events.ndjson 推导 qpc 频率，回退到 10000 ticks/ms（可能造成窗口偏移）"
}
function Convert-QpcToMs {
    param([double]$Qpc)
    if ($Qpc -le 0) { return $null }
    return (($Qpc - $qpcOrigin) / $qpcPerMs) + $msOrigin
}

# ---------------------------------------------------------------- 读取 markers
$capture = Get-Content -LiteralPath $capturePath -Raw -Encoding UTF8 | ConvertFrom-Json
$markers = @{}
foreach ($m in @($capture.markers)) {
    if (-not $m.name) { continue }
    $ms = Convert-QpcToMs -Qpc ([double]$m.qpc)
    if ($null -ne $ms) { $markers[$m.name] = $ms }
}

# 窗口定义：scenario -> start/end marker 名。优先级：成对专用 marker > benchmark 整体。
$windows = [ordered]@{}
$navPages = @(
    @{ Name = 'nav-playsets'; Start = 'nav-playsets-start'; End = 'nav-playsets-end' },
    @{ Name = 'nav-modlibrary'; Start = 'nav-modlibrary-start'; End = 'nav-modlibrary-end' },
    @{ Name = 'nav-saves'; Start = 'nav-saves-start'; End = 'nav-saves-end' },
    @{ Name = 'nav-achievements'; Start = 'nav-achievements-start'; End = 'nav-achievements-end' },
    @{ Name = 'scroll'; Start = 'scroll-start'; End = 'scroll-end' },
    @{ Name = 'mcp-settings'; Start = 'mcp-settings-start'; End = 'mcp-settings-end' },
    @{ Name = 'mcp-guide-open'; Start = 'mcp-guide-open-start'; End = 'mcp-guide-open-end' },
    @{ Name = 'mcp-guide-scroll'; Start = 'mcp-guide-scroll-start'; End = 'mcp-guide-scroll-end' },
    @{ Name = 'mcp-guide-close'; Start = 'mcp-guide-close-start'; End = 'mcp-guide-close-end' },
    @{ Name = 'custom'; Start = 'custom-start'; End = 'custom-end' }
)
foreach ($w in $navPages) {
    if ($markers.ContainsKey($w.Start) -and $markers.ContainsKey($w.End)) {
        $windows[$w.Name] = @{ Start = $markers[$w.Start]; End = $markers[$w.End] }
    }
}
if ($windows.Count -eq 0 -and $markers.ContainsKey('benchmark-start') -and $markers.ContainsKey('benchmark-end')) {
    $windows['benchmark'] = @{ Start = $markers['benchmark-start']; End = $markers['benchmark-end'] }
}
if ($windows.Count -eq 0) {
    Write-Warning "capture 里没有成对 marker，只能分析整段录制；结果不做窗口裁剪"
}

# ---------------------------------------------------------------- 读取 calls.ndjson
$frameStarts = [System.Collections.Generic.List[double]]::new()
$frameDur = [System.Collections.Generic.List[double]]::new()
$genStarts = [System.Collections.Generic.List[double]]::new()
$genDur = [System.Collections.Generic.List[double]]::new()

$lineNo = 0
foreach ($line in [System.IO.File]::ReadLines($callsPath)) {
    $lineNo++
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    try { $o = $line | ConvertFrom-Json } catch { continue }
    if ($o.status -ne 'complete') { continue }
    $dur = $o.durationMs
    if ($null -eq $dur) { continue }
    $start = $o.startMs
    if ($null -eq $start) { continue }
    if ($o.family -eq 'frames' -and $o.name -eq 'Frame') {
        $frameStarts.Add([double]$start)
        $frameDur.Add([double]$dur)
    } elseif ($o.name -eq 'GenerateItems') {
        $genStarts.Add([double]$start)
        $genDur.Add([double]$dur)
    }
}

# ---------------------------------------------------------------- 分窗口计算
$results = [ordered]@{}
foreach ($key in $windows.Keys) {
    $w = $windows[$key]
    $m = New-Metrics
    Add-ScenarioMetrics -Metrics $m -StartMs $w.Start -EndMs $w.End `
        -FrameStarts $frameStarts.ToArray() -FrameDur $frameDur.ToArray() `
        -GenStarts $genStarts.ToArray() -GenDur $genDur.ToArray()
    $results[$key] = @{
        Frames = Summarize-List -List $m.Frames
        GenerateItems = Summarize-List -List $m.GenerateItems
        StartMs = $w.Start
        EndMs = $w.End
    }
}

# 无窗口：整段
if ($windows.Count -eq 0) {
    $m = New-Metrics
    for ($i = 0; $i -lt $frameStarts.Count; $i++) { [void]$m.Frames.Add($frameDur[$i]) }
    for ($i = 0; $i -lt $genStarts.Count; $i++) { [void]$m.GenerateItems.Add($genDur[$i]) }
    $results['all'] = @{
        Frames = Summarize-List -List $m.Frames
        GenerateItems = Summarize-List -List $m.GenerateItems
        StartMs = 0.0
        EndMs = 0.0
    }
}

# ---------------------------------------------------------------- GC
$gcSuspensionMax = 0.0
$gcCollectionMax = 0.0
if (Test-Path -LiteralPath $gcPath) {
    foreach ($line in [System.IO.File]::ReadLines($gcPath)) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        try { $g = $line | ConvertFrom-Json } catch { continue }
        $d = 0.0
        if ($null -ne $g.durationMs) { $d = [double]$g.durationMs }
        elseif ($null -ne $g.fullySuspendedMs) { $d = [double]$g.fullySuspendedMs }
        if ($g.kind -eq 'suspension') {
            if ($d -gt $gcSuspensionMax) { $gcSuspensionMax = $d }
        } elseif ($g.kind -eq 'collection') {
            if ($d -gt $gcCollectionMax) { $gcCollectionMax = $d }
        }
    }
}

# ---------------------------------------------------------------- 资源增量
$resourceDelta = @{ WorkingSetMiB = $null; PrivateMiB = $null; CpuMs = $null }
$samples = @($capture.processResources.samples)
if ($samples.Count -ge 2) {
    $firstSample = $samples[0]
    $lastSample = $samples[-1]
    $ws0 = 0.0; $ws1 = 0.0; $pb0 = 0.0; $pb1 = 0.0
    if ($firstSample.values.workingSetBytes) { $ws0 = [double]$firstSample.values.workingSetBytes }
    if ($lastSample.values.workingSetBytes) { $ws1 = [double]$lastSample.values.workingSetBytes }
    if ($firstSample.values.privateBytes) { $pb0 = [double]$firstSample.values.privateBytes }
    if ($lastSample.values.privateBytes) { $pb1 = [double]$lastSample.values.privateBytes }
    $resourceDelta.WorkingSetMiB = ($ws1 - $ws0) / 1MB
    $resourceDelta.PrivateMiB = ($pb1 - $pb0) / 1MB
    $cpu0 = 0.0; $cpu1 = 0.0
    if ($firstSample.userCpuMs) { $cpu0 += [double]$firstSample.userCpuMs }
    if ($firstSample.kernelCpuMs) { $cpu0 += [double]$firstSample.kernelCpuMs }
    if ($lastSample.userCpuMs) { $cpu1 += [double]$lastSample.userCpuMs }
    if ($lastSample.kernelCpuMs) { $cpu1 += [double]$lastSample.kernelCpuMs }
    $resourceDelta.CpuMs = $cpu1 - $cpu0
}

# ---------------------------------------------------------------- 门禁
$gateRows = [System.Collections.Generic.List[string]]::new()
$navMax = 0.0
$scrollP95 = 0.0
$navMaxValid = $false
$scrollP95Valid = $false
$navWindowNames = @('nav-playsets', 'nav-modlibrary', 'nav-saves', 'nav-achievements')
foreach ($key in $results.Keys) {
    $r = $results[$key]
    if ($key -in $navWindowNames) {
        if ($r.Frames.Valid -and $r.Frames.Max -gt $navMax) {
            $navMax = $r.Frames.Max
            $navMaxValid = $true
        }
    }
    if ($key -eq 'scroll' -and $r.Frames.Valid) {
        $scrollP95 = $r.Frames.P95
        $scrollP95Valid = $true
    }
}
# 无窗口时：整段 max 作为 navMax（无法区分场景，只作参考）
if ($results.Count -eq 1 -and $results.Contains('all')) {
    if ($results['all'].Frames.Valid) {
        $navMax = $results['all'].Frames.Max
        $navMaxValid = $true
    }
}

$navGate = $budgets.gates.navMaxFrameMs
$scrollGate = $budgets.gates.scrollP95FrameMs
$genGate = $budgets.gates.generateItemsMaxMs
$gcGate = $budgets.gates.gcSuspensionMaxMs

$overall = 'PASS'
function Add-GateRow {
    param([string]$Name, [double]$Value, [double]$Limit, [string]$Mode, [bool]$Valid)
    $op = if ($Value -le $Limit) { '<=' } else { '>' }
    $verdict = if (-not $Valid) { 'UNKNOWN' } elseif ($Value -le $Limit) { 'PASS' } else { 'FAIL' }
    if ($Mode -eq 'hard' -and $verdict -ne 'PASS') { $script:overall = 'FAIL' }
    $label = if ($Mode -eq 'hard') { 'HARD' } else { 'REPORT' }
    $shown = if ($Mode -eq 'report' -and $verdict -ne 'UNKNOWN') { if ($verdict -eq 'PASS') { '[未越线]' } else { '[超线]' } } else { $verdict }
    [void]$gateRows.Add(("| {0} | {1} | {2} {3} {4} | {5} | {6} |" -f `
        $Name, (Format-Ms $Value), (Format-Ms $Value), $op, (Format-Ms $Limit), $label, $shown))
}

if ($navMaxValid) {
    Add-GateRow -Name 'navMaxFrameMs' -Value $navMax -Limit ([double]$navGate.value) -Mode $navGate.mode -Valid $true
} else {
    [void]$gateRows.Add("| navMaxFrameMs | n/a | <= $(Format-Ms ([double]$navGate.value)) | HARD | UNKNOWN |")
}
if ($scrollP95Valid) {
    Add-GateRow -Name 'scrollP95FrameMs' -Value $scrollP95 -Limit ([double]$scrollGate.value) -Mode $scrollGate.mode -Valid $true
} else {
    [void]$gateRows.Add("| scrollP95FrameMs | n/a | <= $(Format-Ms ([double]$scrollGate.value)) | HARD | UNKNOWN |")
}

$genMax = 0.0
$genValid = $false
foreach ($key in $results.Keys) {
    $r = $results[$key]
    if ($r.GenerateItems.Valid -and $r.GenerateItems.Max -gt $genMax) {
        $genMax = $r.GenerateItems.Max
        $genValid = $true
    }
}
if ($genValid) {
    Add-GateRow -Name 'generateItemsMaxMs' -Value $genMax -Limit ([double]$genGate.value) -Mode $genGate.mode -Valid $true
} else {
    [void]$gateRows.Add("| generateItemsMaxMs | n/a | <= $(Format-Ms ([double]$genGate.value)) | REPORT | UNKNOWN |")
}
if ($gcSuspensionMax -gt 0) {
    Add-GateRow -Name 'gcSuspensionMaxMs' -Value $gcSuspensionMax -Limit ([double]$gcGate.value) -Mode $gcGate.mode -Valid $true
} else {
    [void]$gateRows.Add("| gcSuspensionMaxMs | n/a | <= $(Format-Ms ([double]$gcGate.value)) | REPORT | UNKNOWN |")
}
$expectNav = $false
$expectScroll = $false
if ($ExpectedScenarios.Count -gt 0) {
    foreach ($e in $ExpectedScenarios) {
        if ($e -eq 'Navigation' -or $e -eq 'All') { $expectNav = $true }
        if ($e -eq 'Scroll' -or $e -eq 'All') { $expectScroll = $true }
    }
} else {
    # 自动模式：capture 里有哪类 marker 就要求哪类指标
    $expectNav = @($results.Keys | Where-Object { $_ -in $navWindowNames }).Count -gt 0
    $expectScroll = $results.Contains('scroll')
}

# navMax 缺失时：只有期望跑导航才判 UNKNOWN
if (-not $navMaxValid -and $expectNav) { $overall = 'UNKNOWN' }
# scrollP95 缺失时：只有期望跑滚动才判 UNKNOWN；没跑该场景就不制造假失败
if (-not $scrollP95Valid -and $expectScroll -and $overall -eq 'PASS') { $overall = 'UNKNOWN' }

# ---------------------------------------------------------------- 输出报告
Write-Host ''
Write-Host '## PdxNext 交互性能测量报告（ndjson 自算）'
Write-Host ''
Write-Host "- capture: $CaptureDir"
Write-Host "- 工具链: $($budgets.method)"
Write-Host "- p95 口径: $($budgets.p95.formula)"
Write-Host "- 窗口: $(if ($windows.Count -gt 0) { ($windows.Keys -join ', ') } else { '整段（无成对 marker）' })"
Write-Host ''

Write-Host '### 逐场景帧指标'
Write-Host ''
Write-Host '| 场景 | 完整帧数 | Max Frame (ms) | p95 (ms) | >16.67ms | >100ms | GenerateItems Max (ms) |'
Write-Host '| :--- | ---: | ---: | ---: | ---: | ---: | ---: |'
foreach ($key in $results.Keys) {
    $r = $results[$key]
    $f = $r.Frames
    $g = $r.GenerateItems
    $fText = if ($f.Valid) { '**' + (Format-Ms $f.Max) + '**' } else { 'n/a' }
    $pText = if ($f.Valid) { '**' + (Format-Ms $f.P95) + '**' } else { 'n/a' }
    $gText = if ($g.Valid) { Format-Ms $g.Max } else { 'n/a' }
    Write-Host ("| {0} | {1} | {2} | {3} | {4} | {5} | {6} |" -f `
        $key, $f.Count, $fText, $pText, $f.Long, $f.Severe, $gText)
}
Write-Host ''

Write-Host '### 门禁判定'
Write-Host ''
Write-Host '| 指标 | 实测 | 阈值 | 类型 | 裁决 |'
Write-Host '| :--- | :--- | :--- | :--- | :--- |'
foreach ($row in $gateRows) { Write-Host $row }
Write-Host ''

Write-Host '### 资源与 GC（报告项）'
Write-Host ''
if ($null -ne $resourceDelta.WorkingSetMiB) {
    Write-Host ("- 工作集增量: {0:N1} MiB；私有字节增量: {1:N1} MiB；CPU 增量: {2:N0} ms" -f `
        $resourceDelta.WorkingSetMiB, $resourceDelta.PrivateMiB, $resourceDelta.CpuMs)
} else {
    Write-Host '- 资源采样不足（<2 个样本）'
}
Write-Host ("- GC: 最长挂起 {0} ms，最长集合 {1} ms" -f (Format-Ms $gcSuspensionMax), (Format-Ms $gcCollectionMax))
Write-Host ''
Write-Host "PERF_RESULT=$overall"
Write-Host ("GATE navMaxFrameMs={0}/{1}" -f (Format-Ms $navMax), (Format-Ms ([double]$navGate.value)))
Write-Host ("GATE scrollP95FrameMs={0}/{1}" -f (Format-Ms $scrollP95), (Format-Ms ([double]$scrollGate.value)))
Write-Host ("GATE generateItemsMaxMs={0}/{1}" -f (Format-Ms $genMax), (Format-Ms ([double]$genGate.value)))
Write-Host ("GATE gcSuspensionMaxMs={0}/{1}" -f (Format-Ms $gcSuspensionMax), (Format-Ms ([double]$gcGate.value)))

# WPA 交叉校验（可选）
if (-not $NoCrossCheck) {
    $crossScript = Join-Path $PSScriptRoot 'perf-wpa-crosscheck.ps1'
    if (Test-Path -LiteralPath $crossScript) {
        Write-Host ''
        Write-Host '### WPA 交叉校验'
        Write-Host ''
        try {
            & pwsh -NoProfile -ExecutionPolicy Bypass -File $crossScript -CaptureDir $CaptureDir -ReportScript $PSCommandPath
        } catch {
            Write-Host "WPA_CROSSCHECK=SKIP 原因: $($_.Exception.Message)"
        }
    }
}

if ($Json) {
    $jsonObj = [ordered]@{
        CaptureDir = $CaptureDir
        Result = $overall
        Windows = $windows
        Scenarios = $results
        GcSuspensionMaxMs = $gcSuspensionMax
        GcCollectionMaxMs = $gcCollectionMax
        Resources = $resourceDelta
    }
    $jsonObj | ConvertTo-Json -Depth 8
}

# 同步输出 .perf.json 旁文件（机器可读、可入库/可比对）
$perfJsonPath = Join-Path $CaptureDir '.perf.json'
$perfObj = [ordered]@{
    Result = $overall
    CaptureDir = $CaptureDir
    Method = $budgets.method
    P95 = $budgets.p95.algorithm
    Scenarios = $results
    Gc = @{ SuspensionMaxMs = $gcSuspensionMax; CollectionMaxMs = $gcCollectionMax }
    Resources = $resourceDelta
    GeneratedAt = (Get-Date).ToString('o')
}
$perfObj | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $perfJsonPath -Encoding UTF8

if ($overall -eq 'FAIL') {
    exit 6
}
if ($overall -eq 'UNKNOWN') {
    exit 7
}
exit 0
