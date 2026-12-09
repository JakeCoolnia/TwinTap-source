# Builds a single self-contained TwinTap.exe (needs only the .NET Framework 4 that ships with Windows 10/11)
# and TwinTap.exe.sha256 - upload BOTH to the GitHub release so the in-app updater can verify downloads.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
& "$PSScriptRoot\make-icon.ps1" -Out "$PSScriptRoot\app.ico"
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" -nologo -target:winexe -optimize `
    -win32icon:app.ico -out:TwinTap.exe `
    -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Web.Extensions.dll TwinTap.cs
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
$hash = (Get-FileHash .\TwinTap.exe -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path .\TwinTap.exe.sha256 -Value "$hash  TwinTap.exe" -NoNewline
$ver = (Get-Item .\TwinTap.exe).VersionInfo.ProductVersion
"Built $PSScriptRoot\TwinTap.exe (v$ver)"
"SHA256 $hash"
