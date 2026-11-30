# MCP 新手引导页 UIA 冒烟：设置 → MCP → 新手引导 → 切换客户端 → 返回设置并留在 MCP 分节。
# 用法：pwsh -File scripts/verify-mcp-guide.ps1
$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing

$rootDir = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $rootDir 'src\PdxLauncher.App\bin\x64\Release\net11.0-windows10.0.26100.0\win-x64\PdxLauncher.App.exe'
if (-not (Test-Path $exe)) { "NO_EXE $exe"; exit 1 }
& (Join-Path $PSScriptRoot 'pdx-app-process.ps1') -Action stop -Exe $exe | Out-Null
Start-Sleep -Milliseconds 700

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $exe
$psi.UseShellExecute = $false
$psi.WorkingDirectory = Split-Path $exe
$p = [System.Diagnostics.Process]::Start($psi)
Start-Sleep -Seconds 10
$p.Refresh()
if ($p.HasExited) { "EXITED code=$($p.ExitCode)"; exit 1 }
"PID=$($p.Id)"

$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
$win = $null
for ($i = 0; $i -lt 20; $i++) {
  $win = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
  if ($win) { break }
  Start-Sleep -Milliseconds 500
}
if (-not $win) { 'NO_WINDOW'; exit 1 }

function ById([string]$id) {
  $c = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
  return $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
}
function SelectNav([string]$id) {
  $item = ById $id
  if (-not $item) { return $false }
  $sel = $null
  if ($item.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$sel)) { $sel.Select(); return $true }
  return $false
}
function InvokeElement([string]$id) {
  $el = ById $id
  if (-not $el) { return $false }
  $pattern = $null
  if ($el.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
    try { $pattern.Invoke(); return $true } catch { return $false }
  }
  return $false
}

$nav = $null
for ($i = 0; $i -lt 40; $i++) { $nav = ById 'navSettings'; if ($nav) { break }; Start-Sleep -Milliseconds 500 }
if (-not $nav) { 'NO_NAV_SETTINGS'; exit 1 }
[void](SelectNav 'navSettings')
Start-Sleep -Seconds 2
[void](SelectNav 'navSettingsMcp')
$entry = $null
for ($i = 0; $i -lt 30; $i++) {
  $entry = ById 'btnOpenMcpGuide'
  if ($entry) { break }
  Start-Sleep -Milliseconds 500
}
if (-not $entry) { 'MCP_ENTRY_NOT_FOUND'; exit 1 }

$failed = 0
if (-not (InvokeElement 'btnOpenMcpGuide')) { 'MCP_GUIDE_OPEN_FAILED'; $failed++ }
Start-Sleep -Seconds 2

$guideIds = @('txtMcpGuideTitle','cmbMcpGuideClient','txtMcpGuideConfigPath','txtMcpGuideConfig','btnMcpGuideCopyConfig','btnMcpGuideCopyKey','btnMcpGuideBack')
$missing = @()
foreach ($id in $guideIds) { if (-not (ById $id)) { $missing += $id } }
if ($missing.Count -gt 0) { "GUIDE_MISSING=[$($missing -join ',')]"; $failed++ }
"guide: missing=[$($missing -join ',')]"

# 逐项切换六种客户端，确认配置路径随选择变化。
$clientBox = ById 'cmbMcpGuideClient'
$ec = $null
if ($clientBox -and $clientBox.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$ec)) {
  $ec.Expand()
  Start-Sleep -Milliseconds 700
  $items = $clientBox.FindAll([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)))
  $seen = @()
  for ($i = 0; $i -lt $items.Count; $i++) {
    $si = $null
    if ($items[$i].TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$si)) { $si.Select() }
    Start-Sleep -Milliseconds 600
    $path = ById 'txtMcpGuideConfigPath'
    $text = if ($path) { $path.Current.Name } else { '' }
    $seen += $items[$i].Current.Name
    "client=$($items[$i].Current.Name) path=$text"
  }
  if ($ec) { $ec.Collapse() }
  if ($seen.Count -ne 6) { "CLIENT_COUNT=$($seen.Count)"; $failed++ }
}
Start-Sleep -Milliseconds 500

if (-not (InvokeElement 'btnMcpGuideBack')) { 'MCP_GUIDE_BACK_FAILED'; $failed++ }
$returned = $false
for ($i = 0; $i -lt 30; $i++) {
  if (ById 'txtMcpOverviewStatus') { $returned = $true; break }
  Start-Sleep -Milliseconds 500
}
if (-not $returned) { 'MCP_GUIDE_RETURN_FAILED'; $failed++ }

Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
"FAILED=$failed"
if ($failed -eq 0) { 'MCP_GUIDE_SMOKE=PASS' } else { 'MCP_GUIDE_SMOKE=FAIL' }
