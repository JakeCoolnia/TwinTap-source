# Speed and size limits: fails if TwinTap gets noticeably bigger, slower or hungrier than test\budgets.json.
# Uses the dry-run build (never touches the real mouse). Its window opens for a moment, then is minimised.
# Usage: powershell -File test\budgets.ps1 [-Measure]   (-Measure prints numbers without failing)
param([switch]$Measure)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Add-Type -Path (Join-Path $PSScriptRoot 'Probe.cs') -ReferencedAssemblies Accessibility

$limits = Get-Content (Join-Path $PSScriptRoot 'budgets.json') -Raw | ConvertFrom-Json
& (Join-Path $root 'build.ps1') | Out-Null
& (Join-Path $root 'build.ps1') -Define DRYRUN -Out test\out\TwinTap-dryrun.exe | Out-Null
$exe = Join-Path $PSScriptRoot 'out\TwinTap-dryrun.exe'
$got = [ordered]@{}
$got.exeKB = [math]::Round((Get-Item (Join-Path $root 'TwinTap.exe')).Length / 1KB, 1)

# Startup: from launch until the window is up and answering.
$sw = [Diagnostics.Stopwatch]::StartNew()
$p = Start-Process $exe -PassThru
$h = [IntPtr]::Zero
while ($sw.ElapsedMilliseconds -lt 15000) {
  $p.Refresh(); $h = $p.MainWindowHandle
  if ($h -ne [IntPtr]::Zero -and [TT]::Responsive($h) -and [TT]::Status($h)) { break }
  Start-Sleep -Milliseconds 5
}
$got.startupMs = $sw.ElapsedMilliseconds
Start-Sleep 3
[TT]::ShowWindow($h, 6) | Out-Null   # minimise, out of your way
Start-Sleep 5
$p.Refresh()
$got.memoryMB = [math]::Round($p.PrivateMemorySize64 / 1MB, 1)
$got.gdiObjects = [TT]::Gdi($p)
$got.userObjects = [TT]::User($p)
$got.handles = $p.HandleCount
$got.threads = $p.Threads.Count

# Idle CPU over 30 s (the window is just sitting there).
$c0 = $p.TotalProcessorTime.TotalSeconds; Start-Sleep 30; $p.Refresh()
$got.idleCpuPercent = [math]::Round(($p.TotalProcessorTime.TotalSeconds - $c0) / 30 / [Environment]::ProcessorCount * 100, 2)

# Clicking every 1 ms while minimised: CPU use, and whether Windows keeps the timing accurate out of sight.
$ms = [TT]::ByName($h, 'Milliseconds'); if ($ms -eq [IntPtr]::Zero) { throw 'No box named Milliseconds' }; [TT]::SetText($ms, '1')
[TT]::Hotkey($h); Start-Sleep 1
$n0 = [TT]::Count($h); $c0 = $p.TotalProcessorTime.TotalSeconds; $t0 = [Diagnostics.Stopwatch]::StartNew()
Start-Sleep 10; $p.Refresh()
$n1 = [TT]::Count($h); $secs = $t0.Elapsed.TotalSeconds
$got.clickingCpuPercent = [math]::Round(($p.TotalProcessorTime.TotalSeconds - $c0) / $secs / [Environment]::ProcessorCount * 100, 2)
$got.minimisedClicksPerSec = [math]::Round(($n1 - $n0) / $secs)
[TT]::Hotkey($h); Start-Sleep 1
$p.Refresh()
$got.memoryAfterClickingMB = [math]::Round($p.PrivateMemorySize64 / 1MB, 1)
$p.Kill()

$failed = 0
foreach ($k in $got.Keys) {
  $v = $got[$k]; $lim = $limits.$k
  # minimisedClicksPerSec is a floor, everything else a ceiling
  $bad = $null -ne $lim -and $(if ($k -eq 'minimisedClicksPerSec') { $v -lt $lim } else { $v -gt $lim })
  if ($bad) { $failed++ }
  '{0} {1,-24} {2,10}   {3}' -f $(if ($bad) { 'OVER ' } else { 'ok   ' }), $k, $v, $(if ($null -ne $lim) { "(limit $lim)" })
}
if ($failed) { "`n$failed outside the limits$(if ($Measure) { ' (measure only)' })." } else { "`nAll within limits." }
exit [int]($failed -gt 0 -and -not $Measure)
