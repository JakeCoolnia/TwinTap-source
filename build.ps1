# Builds a single self-contained TwinTap.exe (needs only the .NET Framework 4 that ships with Windows 10/11)
# and TwinTap.exe.sha256 - upload BOTH to the GitHub release so the in-app updater can verify downloads.
# Any compiler warning fails the build.
#
# Test builds:  .\build.ps1 -Define DRYRUN -Out test\out\TwinTap-dryrun.exe   (never touches the real mouse)
#               .\build.ps1 -Define UPDATE_TEST -Out test\out\TwinTap-0.9.0.exe (pretends to be 0.9.0, reads AC_TEST_API)
param([string]$Define, [string]$Out = 'TwinTap.exe')
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
& "$PSScriptRoot\make-icon.ps1" -Out "$PSScriptRoot\app.ico" | Out-Null
$outDir = Split-Path -Parent (Join-Path $PSScriptRoot $Out)
New-Item -ItemType Directory -Force $outDir | Out-Null
$args = @('-nologo', '-target:winexe', '-optimize+', '-warn:4', '-warnaserror+', '-win32icon:app.ico', "-out:$Out",
    '-r:System.Windows.Forms.dll', '-r:System.Drawing.dll', '-r:System.Web.Extensions.dll')
if ($Define) { $args += "-define:$Define" }
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @args TwinTap.cs
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
$name = Split-Path -Leaf $Out
$hash = (Get-FileHash $Out -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path "$Out.sha256" -Value "$hash  $name" -NoNewline
$ver = (Get-Item $Out).VersionInfo.ProductVersion
"Built $(Resolve-Path $Out) (v$ver$(if ($Define) { ", $Define" }))"
"SHA256 $hash"
