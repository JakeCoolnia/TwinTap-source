# Runs test\sandbox\inside.ps1 in Windows Sandbox (a throwaway Windows, no network, wiped when it closes)
# so real clicks and key presses can be tested without touching your own mouse. Needs Windows Sandbox
# switched on once:  Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM -All
# Usage:  powershell -File test\sandbox\run-sandbox.ps1 [-UpdateBaselines]
param([switch]$UpdateBaselines, [int]$TimeoutMinutes = 15)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$sandboxExe = "$env:windir\System32\WindowsSandbox.exe"
if (-not (Test-Path $sandboxExe)) { Write-Host 'Windows Sandbox is not switched on (see the top of this file).'; exit 2 }

# Builds: the release, and an old-looking 0.9.0 test copy for the self-update test.
& (Join-Path $root 'build.ps1') | Out-Null
& (Join-Path $root 'build.ps1') -Define UPDATE_TEST -Out test\out\TwinTap-0.9.0.exe | Out-Null

$work = Join-Path $env:TEMP 'twintap-sandbox'
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
$share = New-Item -ItemType Directory -Force (Join-Path $work 'in')
$results = New-Item -ItemType Directory -Force (Join-Path $work 'results')
Copy-Item (Join-Path $root 'TwinTap.exe'), (Join-Path $root 'test\out\TwinTap-0.9.0.exe'), (Join-Path $root 'test\Probe.cs'), `
  (Join-Path $PSScriptRoot 'Helpers.cs'), (Join-Path $PSScriptRoot 'inside.ps1') $share
$baseline = Join-Path $root 'test\visual\baseline'
New-Item -ItemType Directory -Force (Join-Path $share 'baseline') | Out-Null
if (-not $UpdateBaselines -and (Test-Path $baseline)) { Copy-Item "$baseline\*.png" (Join-Path $share 'baseline') }

$wsb = Join-Path $work 'twintap-test.wsb'
@"
<Configuration>
  <VGpu>Disable</VGpu>
  <Networking>Disable</Networking>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <MappedFolders>
    <MappedFolder><HostFolder>$share</HostFolder><SandboxFolder>C:\twintap-test</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
    <MappedFolder><HostFolder>$results</HostFolder><SandboxFolder>C:\results</SandboxFolder><ReadOnly>false</ReadOnly></MappedFolder>
  </MappedFolders>
  <LogonCommand><Command>powershell.exe -ExecutionPolicy Bypass -NoProfile -File C:\twintap-test\inside.ps1</Command></LogonCommand>
</Configuration>
"@ | Set-Content $wsb -Encoding utf8

Write-Host 'Starting Windows Sandbox (no network, wiped afterwards)...'
Start-Process $sandboxExe -ArgumentList "`"$wsb`""
$t0 = Get-Date
while (-not (Test-Path (Join-Path $results 'log.txt')) -and ((Get-Date) - $t0).TotalMinutes -lt 3) { Start-Sleep 5 }
if (-not (Test-Path (Join-Path $results 'log.txt'))) {
  Write-Host 'Sandbox did not start; trying again...'
  Get-Process WindowsSandbox* -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
  Start-Sleep 15
  Start-Process $sandboxExe -ArgumentList "`"$wsb`""
}
$t0 = Get-Date
while (-not (Test-Path (Join-Path $results 'results.json')) -and ((Get-Date) - $t0).TotalMinutes -lt $TimeoutMinutes) { Start-Sleep 5 }
Start-Sleep 2
Get-Process WindowsSandbox*, WindowsSandboxClient*, WindowsSandboxRemoteSession* -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

# Keep the screenshots and log next to the tests (git ignores this folder).
$keep = Join-Path $PSScriptRoot 'results'
Remove-Item -Recurse -Force $keep -ErrorAction SilentlyContinue
Copy-Item $results $keep -Recurse
if ($UpdateBaselines) {
  New-Item -ItemType Directory -Force $baseline | Out-Null
  foreach ($n in 'default', 'hotkey-capture', 'keyboard-focus', 'per-second', 'scale-125', 'scale-150', 'windows10') { if (Test-Path "$keep\$n.png") { Copy-Item "$keep\$n.png" $baseline } }
  Write-Host "Baselines updated in $baseline"
}
if (-not (Test-Path (Join-Path $keep 'results.json'))) { Write-Host 'No results (timed out). Log:'; Get-Content (Join-Path $keep 'log.txt') -ErrorAction SilentlyContinue; exit 1 }
$r = Get-Content (Join-Path $keep 'results.json') -Raw | ConvertFrom-Json
$failed = 0
$props = @($r.PSObject.Properties)
foreach ($p in $props) { $s = if ($p.Value.ok) { 'PASS' } else { $failed++; 'FAIL' }; Write-Host "$s  $($p.Name)$(if ($p.Value.detail) { "  ($($p.Value.detail))" })" }
Write-Host "`n$($props.Count - $failed)/$($props.Count) passed. Screenshots and log: $keep"
exit [int]($failed -gt 0)
