# Compiles test\Tests.cs together with TwinTap.cs (as a test build that never clicks for real or
# goes online) and runs it. Exit code 1 if anything failed.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $PSScriptRoot 'out'
New-Item -ItemType Directory -Force $out | Out-Null
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" -nologo -target:exe -optimize+ -warn:4 -warnaserror+ `
    '-define:UPDATE_TEST;DRYRUN' -main:AutoClicker.Tests -out:"$out\TwinTap-tests.exe" `
    -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Web.Extensions.dll `
    "$root\TwinTap.cs" "$PSScriptRoot\Tests.cs"
if ($LASTEXITCODE -ne 0) { throw 'Test build failed' }
& "$out\TwinTap-tests.exe"
exit $LASTEXITCODE
