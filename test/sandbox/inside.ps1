# Runs INSIDE Windows Sandbox: a throwaway Windows with no network that has never seen TwinTap, where
# real clicks and key presses can't hurt anything. Results go to C:\results\results.json.
$ErrorActionPreference = 'Continue'
$in = 'C:\twintap-test'
$out = 'C:\results'
$log = Join-Path $out 'log.txt'
function Say($m) { "$((Get-Date).ToString('HH:mm:ss')) $m" | Tee-Object -FilePath $log -Append | Out-Null }
$results = [ordered]@{}
function Check($name, $ok, $detail) { $results[$name] = [ordered]@{ ok = [bool]$ok; detail = "$detail" }; Say "$(if ($ok) { 'PASS' } else { 'FAIL' })  $name  $detail" }
trap { Say "ERROR: $($_.Exception.Message) at line $($_.InvocationInfo.ScriptLineNumber)"; continue }

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Path "$in\Probe.cs" -ReferencedAssemblies Accessibility
Add-Type -Path "$in\Helpers.cs" -ReferencedAssemblies System.Windows.Forms, System.Drawing

# Newer Sandbox images start with Smart App Control on, which blocks every unsigned program. Most PCs
# have it off, so turn it off in this throwaway Windows only (same as the Zero+ tests).
$ci = 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy'
$sac = (Get-ItemProperty $ci -ErrorAction SilentlyContinue).VerifiedAndReputablePolicyState
if ($sac) { Set-ItemProperty $ci -Name VerifiedAndReputablePolicyState -Value 0 -Type DWord; & CiTool.exe --refresh --json | Out-Null; Start-Sleep 3 }
$scr = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
Say "Sandbox: Windows $([Environment]::OSVersion.Version), screen $($scr.Width)x$($scr.Height), Smart App Control was $sac"

$app = "$env:USERPROFILE\Desktop\TwinTap"
New-Item -ItemType Directory -Force $app | Out-Null
Copy-Item "$in\TwinTap.exe" $app; Unblock-File "$app\TwinTap.exe"
$exe = "$app\TwinTap.exe"
$version = (Get-Item $exe).VersionInfo.ProductVersion

function Start-TT($path = $exe) {
  $p = Start-Process $path -PassThru
  $t = Get-Date
  while (((Get-Date) - $t).TotalSeconds -lt 20) { Start-Sleep -Milliseconds 200; $p.Refresh(); if ($p.MainWindowHandle -ne [IntPtr]::Zero -and [TT]::Status($p.MainWindowHandle)) { Start-Sleep 1; return $p } }
  return $p
}
function Stop-TT { Get-Process TwinTap* -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 1 }
function Field($p, $name) { [TT]::ByName($p.MainWindowHandle, $name) }
function Set-Field($p, $name, $v) { $h = Field $p $name; [TT]::SetText($h, "$v") }
function Set-Choice($p, $name, $v) { $h = Field $p $name; [TT]::AccSet($h, $v) }
function Dialogs($p) { @([TT]::TopWindows($p.Id) | Where-Object { [TT]::ClassOf($_) -eq '#32770' }) }
function Close-Dialogs($p) { foreach ($d in (Dialogs $p)) { [void][TT]::PostMessage($d, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) }; Start-Sleep -Milliseconds 300 }
function Dialog-Text($d) { (@([TT]::Children($d) | ForEach-Object { [TT]::Text($_) }) -join ' ').Trim() }
function Wait-Stopped($p, $sec = 30) { $t = Get-Date; while (((Get-Date) - $t).TotalSeconds -lt $sec) { $st = [TT]::Status($p.MainWindowHandle); if ($st -like 'Stopped*' -or $st -like 'Corner stop*') { return $true }; Start-Sleep -Milliseconds 100 }; return $false }
function Shot($p, $name) {
  $r = New-Object System.Drawing.Rectangle 0, 0, 1, 1
  $wr = [System.Windows.Forms.Control]::FromHandle($p.MainWindowHandle)
  Add-Type -TypeDefinition 'using System;using System.Runtime.InteropServices;public static class WR{[StructLayout(LayoutKind.Sequential)]public struct R{public int L,T,Rt,B;}[DllImport("user32.dll")]public static extern bool GetWindowRect(IntPtr h,out R r);[DllImport("user32.dll")]public static extern bool PrintWindow(IntPtr h,IntPtr dc,uint f);}' -ErrorAction SilentlyContinue
  $rc = New-Object WR+R; [void][WR]::GetWindowRect($p.MainWindowHandle, [ref]$rc)
  $bmp = New-Object System.Drawing.Bitmap ($rc.Rt - $rc.L), ($rc.B - $rc.T)
  $g = [System.Drawing.Graphics]::FromImage($bmp); $dc = $g.GetHdc(); [void][WR]::PrintWindow($p.MainWindowHandle, $dc, 2); $g.ReleaseHdc($dc); $g.Dispose()
  $file = Join-Path $out "$name.png"; $bmp.Save($file); $bmp.Dispose(); return $file
}
# Compares a screenshot with test\visual\baseline\<name>.png: fails if more than 0.5% of pixels differ noticeably.
function Compare-Shot($file, $name) {
  $base = "$in\baseline\$name.png"
  if (-not (Test-Path $base)) { return @($true, 'no baseline yet: this run''s picture becomes the baseline') }
  $a = New-Object System.Drawing.Bitmap $file; $b = New-Object System.Drawing.Bitmap $base
  if ($a.Width -ne $b.Width -or $a.Height -ne $b.Height) { $d = "size $($a.Width)x$($a.Height) vs $($b.Width)x$($b.Height)"; $a.Dispose(); $b.Dispose(); return @($false, $d) }
  $diff = 0
  for ($y = 0; $y -lt $a.Height; $y += 2) { for ($x = 0; $x -lt $a.Width; $x += 2) {
    $p = $a.GetPixel($x, $y); $q = $b.GetPixel($x, $y)
    if ([math]::Abs($p.R - $q.R) + [math]::Abs($p.G - $q.G) + [math]::Abs($p.B - $q.B) -gt 48) { $diff++ } } }
  $pct = [math]::Round($diff / (($a.Width / 2) * ($a.Height / 2)) * 100, 2)
  $a.Dispose(); $b.Dispose()
  return @(($pct -le 0.5), "$pct% of pixels differ")
}

# ---------------------------------------------------------------- 1. clean PC, first start, offline
$before = @(Get-ChildItem $env:APPDATA, $env:LOCALAPPDATA, "$env:USERPROFILE\Documents" -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object FullName)
$sw = [Diagnostics.Stopwatch]::StartNew(); $p = Start-TT; $startMs = $sw.ElapsedMilliseconds
Check 'Clean PC: TwinTap starts' ($p.MainWindowHandle -ne [IntPtr]::Zero) "v$version, window up in $startMs ms"
Start-Sleep 5
$d = Dialogs $p
Check 'Clean PC: no error messages with no internet (update check fails quietly)' ($d.Count -eq 0) "$(($d | ForEach-Object { Dialog-Text $_ }) -join ' | ')"
Close-Dialogs $p
$f = Shot $p 'default'; $v = Compare-Shot $f 'default'
Check 'Looks right: main window matches the reference picture' $v[0] $v[1]
Stop-TT
$after = @(Get-ChildItem $env:APPDATA, $env:LOCALAPPDATA, "$env:USERPROFILE\Documents" -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object FullName)
$new = @(Compare-Object $before $after | Where-Object { $_.SideIndicator -eq '=>' -and $_.InputObject -match 'TwinTap' } | ForEach-Object InputObject)
$appFiles = @(Get-ChildItem $app -Force | ForEach-Object Name)
Check 'Privacy: writes no files anywhere (settings, logs, caches)' ($new.Count -eq 0 -and $appFiles.Count -eq 1) "new: $($new -join ', '); app folder: $($appFiles -join ', ')"

# ---------------------------------------------------------------- 2. real clicks on a target window
$tx = 300; $ty = 300; [Target]::Open($tx, $ty, 300, 300); $cx = $tx + 150; $cy = $ty + 150
$p = Start-TT
Set-Field $p 'Milliseconds' 5
Set-Choice $p 'Repeat' 'Count'; Set-Field $p 'Number of clicks' 200
Set-Choice $p 'Click at' 'Fixed spot'; Set-Field $p 'Fixed spot X' $cx; Set-Field $p 'Fixed spot Y' $cy
[Target]::Reset(); [TT]::Hotkey($p.MainWindowHandle); $ok = Wait-Stopped $p; Start-Sleep -Milliseconds 300
$c = [Target]::Counts() -split ','
Check 'Real clicks: 200 left clicks land on the spot, then it stops' ($ok -and $c[0] -eq '200' -and $c[1] -eq '0' -and $c[2] -eq '0') "left,right,middle,doubles = $([Target]::Counts()); status '$([TT]::Status($p.MainWindowHandle))'"

Set-Choice $p 'Mouse button' 'Right'; Set-Choice $p 'Click type' 'Double'; Set-Field $p 'Number of clicks' 50; Set-Field $p 'Milliseconds' 600
[Target]::Reset(); [TT]::Hotkey($p.MainWindowHandle); $ok = Wait-Stopped $p 60; Start-Sleep -Milliseconds 300
$c = [Target]::Counts() -split ','
Check 'Real clicks: 50 right double clicks are seen as double clicks' ($ok -and $c[1] -eq '100' -and $c[3] -eq '50' -and $c[0] -eq '0') "left,right,middle,doubles = $([Target]::Counts())"

Set-Choice $p 'Mouse button' 'Middle'; Set-Choice $p 'Click type' 'Single'; Set-Field $p 'Number of clicks' 20; Set-Field $p 'Milliseconds' 10
[Target]::Reset(); [TT]::Hotkey($p.MainWindowHandle); $ok = Wait-Stopped $p; Start-Sleep -Milliseconds 300
$c = [Target]::Counts() -split ','
Check 'Real clicks: middle button' ($ok -and $c[2] -eq '20' -and $c[0] -eq '0') "left,right,middle,doubles = $([Target]::Counts())"

# Speed with the window minimised (Windows 11 slows timers of hidden programs unless they opt out)
Set-Choice $p 'Mouse button' 'Left'; Set-Choice $p 'Repeat' 'Until stopped'; Set-Field $p 'Milliseconds' 2
[TT]::ShowWindow($p.MainWindowHandle, 6) | Out-Null; Start-Sleep 1
[Target]::Reset(); [TT]::Hotkey($p.MainWindowHandle); Start-Sleep 5; [TT]::Hotkey($p.MainWindowHandle); [void](Wait-Stopped $p); Start-Sleep -Milliseconds 300
$n = [int](([Target]::Counts() -split ',')[0])
Check 'Real clicks: every 2 ms for 5 s while minimised keeps pace' ($n -ge 2250 -and $n -le 2560) "$n clicks (2,500 expected)"
[TT]::ShowWindow($p.MainWindowHandle, 9) | Out-Null

# ---------------------------------------------------------------- 2b. new in 1.1, with real clicks
Set-Choice $p 'Repeat' 'Time'; Set-Field $p 'Stop after, minutes' 0; Set-Field $p 'Stop after, seconds' 3; Set-Field $p 'Milliseconds' 100
$sw = [Diagnostics.Stopwatch]::StartNew(); [Target]::Reset(); [TT]::Hotkey($p.MainWindowHandle); $ok = Wait-Stopped $p 10; $ms = $sw.ElapsedMilliseconds; Start-Sleep -Milliseconds 300
$n = [int](([Target]::Counts() -split ',')[0])
Check 'Time limit: 3 s at 100 ms is 30 clicks, then it stops by itself' ($ok -and $n -ge 29 -and $n -le 31 -and $ms -lt 4000) "$n clicks, stopped after $ms ms"

Set-Choice $p 'Set speed by' 'Per second'; Set-Field $p 'Clicks per second' 20
[Target]::Reset(); [TT]::Hotkey($p.MainWindowHandle); $ok = Wait-Stopped $p 10; Start-Sleep -Milliseconds 300
$n = [int](([Target]::Counts() -split ',')[0])
$f = Shot $p 'per-second'; $v = Compare-Shot $f 'per-second'
Check 'Per second: 20 a second for 3 s is 60 clicks' ($ok -and $n -ge 59 -and $n -le 61) "$n clicks"
Check 'Looks right: "Per second" and "Time" modes match the reference picture' $v[0] $v[1]
Set-Choice $p 'Set speed by' 'Interval'

Set-Choice $p 'Repeat' 'Count'; Set-Field $p 'Number of clicks' 5; Set-Field $p 'Milliseconds' 10; Set-Field $p 'Start delay in seconds' 2
$sw = [Diagnostics.Stopwatch]::StartNew(); [Target]::Reset(); [TT]::Hotkey($p.MainWindowHandle); Start-Sleep -Milliseconds 900
$mid = [TT]::Status($p.MainWindowHandle); $midN = [int](([Target]::Counts() -split ',')[0])
$ok = Wait-Stopped $p 10; $ms = $sw.ElapsedMilliseconds; Start-Sleep -Milliseconds 300
$n = [int](([Target]::Counts() -split ',')[0])
Check 'Start delay: counts down, then clicks' ($mid -like 'Starting in 2*' -and $midN -eq 0 -and $ok -and $n -eq 5 -and $ms -ge 2000) "at 0.9 s '$mid' with $midN clicks; then $n clicks, done after $ms ms"
Set-Field $p 'Start delay in seconds' 0

Set-Field $p 'Number of clicks' 3; Set-Field $p 'Milliseconds' 600; Set-Field $p 'Hold each click, in milliseconds' 250
[Target]::Reset(); [TT]::Hotkey($p.MainWindowHandle); $ok = Wait-Stopped $p 10; Start-Sleep -Milliseconds 300
$holds = @([Target]::HoldTimes() -split ',' | Where-Object { $_ } | ForEach-Object { [int]$_ })
Check 'Hold: each click keeps the button down about 250 ms' ($ok -and $holds.Count -eq 3 -and @($holds | Where-Object { $_ -lt 240 -or $_ -gt 300 }).Count -eq 0) "held $($holds -join ', ') ms"
Set-Field $p 'Hold each click, in milliseconds' 0

# Emergency stop: shoving the mouse into a corner stops clicking, even in fixed-spot mode
Set-Choice $p 'Repeat' 'Until stopped'; Set-Field $p 'Milliseconds' 2
[Target]::Reset(); [TT]::Hotkey($p.MainWindowHandle); Start-Sleep 1
for ($k = 0; $k -lt 6; $k++) { [Input]::Move(-3000, -3000) }
$ok = Wait-Stopped $p 3; $st = [TT]::Status($p.MainWindowHandle)
Check 'Emergency stop: pushing the mouse into a corner stops fixed-spot clicking' ($ok -and $st -like 'Corner stop*') "'$st'"
if ([TT]::Status($p.MainWindowHandle) -like 'Running*') { [TT]::Hotkey($p.MainWindowHandle); [void](Wait-Stopped $p 3) }

Set-Choice $p 'Click at' 'Cursor'; Set-Field $p 'Milliseconds' 50
[Input]::Click($cx, $cy); [TT]::Hotkey($p.MainWindowHandle); Start-Sleep 1
for ($k = 0; $k -lt 6; $k++) { [Input]::Move(3000, 3000) }
$ok = Wait-Stopped $p 3; $st = [TT]::Status($p.MainWindowHandle)
Check 'Emergency stop: works in cursor mode too (bottom-right corner)' ($ok -and $st -like 'Corner stop*') "'$st'"
if ([TT]::Status($p.MainWindowHandle) -like 'Running*') { [TT]::Hotkey($p.MainWindowHandle); [void](Wait-Stopped $p 3) }

Set-Choice $p 'Click at' 'Fixed spot'; Set-Field $p 'Fixed spot X' 1; Set-Field $p 'Fixed spot Y' 1; Set-Field $p 'Milliseconds' 5
[Input]::Click($cx, $cy); [TT]::Hotkey($p.MainWindowHandle); Start-Sleep 2; $st = [TT]::Status($p.MainWindowHandle)
[TT]::Hotkey($p.MainWindowHandle); [void](Wait-Stopped $p 3)
Check 'Emergency stop: clicking a spot in a corner doesn''t trip it by itself' ($st -like 'Running*') "'$st' after 2 s"
Set-Field $p 'Fixed spot X' $cx; Set-Field $p 'Fixed spot Y' $cy
Stop-TT


# ---------------------------------------------------------------- 2c. other display scales and the Windows 10 look
# The 0.9.0 test build can pretend to run at another scale (AC_TEST_SCALE) or draw the Windows 10 way (AC_TEST_WIN10).
foreach ($case in @(@{ n = 'scale-125'; s = '1.25' }, @{ n = 'scale-150'; s = '1.5' }, @{ n = 'windows10'; w = '1' })) {
  $env:AC_TEST_SCALE = $case.s; $env:AC_TEST_WIN10 = $case.w
  $p = Start-TT "$in\TwinTap-0.9.0.exe"; Start-Sleep 1
  $f = Shot $p $case.n; $v = Compare-Shot $f $case.n
  $sz = [System.Drawing.Image]::FromFile($f); $wh = "$($sz.Width)x$($sz.Height)"; $sz.Dispose()
  Check "Looks right: $($case.n) matches the reference picture" $v[0] "$($v[1]); $wh"
  Stop-TT
}
$env:AC_TEST_SCALE = $null; $env:AC_TEST_WIN10 = $null
# ---------------------------------------------------------------- 3. hotkeys with the real keyboard
$p = Start-TT   # a fresh copy, so the picture never shows a leftover click count
[Input]::Front($p.MainWindowHandle)
[TT]::AccPress((Field $p 'Change start / stop hotkey')); Start-Sleep -Milliseconds 300
$f = Shot $p 'hotkey-capture'; $v = Compare-Shot $f 'hotkey-capture'
Check 'Looks right: "Press a key" state matches the reference picture' $v[0] $v[1]
[Input]::Key(0x1B); Stop-TT
$p = Start-TT
[Input]::Key(0x75)  # F6
Start-Sleep 1; $s1 = [TT]::Status($p.MainWindowHandle)
[Input]::Key(0x75); [void](Wait-Stopped $p 5); $s2 = [TT]::Status($p.MainWindowHandle)
Check 'Hotkey: F6 starts and stops it from anywhere' ($s1 -like 'Running*' -and $s2 -like 'Stopped*') "'$s1' then '$s2'"

[Input]::Front($p.MainWindowHandle)
[TT]::AccPress((Field $p 'Change start / stop hotkey')); Start-Sleep -Milliseconds 300
[Input]::Key(0x77)  # F8
Start-Sleep -Milliseconds 300
$btn = [TT]::Text((Field $p 'Change start / stop hotkey'))
[Input]::Key(0x77); Start-Sleep 1; $s1 = [TT]::Status($p.MainWindowHandle)
[Input]::Key(0x77); [void](Wait-Stopped $p 5)
[Input]::Key(0x75); Start-Sleep 1; $s3 = [TT]::Status($p.MainWindowHandle)
Check 'Hotkey: change it to F8 (and F6 stops working)' ($btn -eq 'F8' -and $s1 -like 'Running*' -and $s3 -like 'Stopped*') "button '$btn', F8 -> '$s1', F6 -> '$s3'"

# A second copy can't take a hotkey the first one holds: it says so, in a TwinTap-titled message.
# (Windows swallows a key another program has registered, so it can't be picked as the new key either.)
Stop-TT; $p = Start-TT
$p2 = Start-Process $exe -PassThru; Start-Sleep 4
$d = Dialogs $p2
$title = if ($d.Count) { [TT]::Text($d[0]) } else { '' }
Check 'Hotkey: a second copy explains that F6 is already taken' ($d.Count -eq 1 -and $title -eq 'TwinTap') "title '$title': $(if ($d.Count) { Dialog-Text $d[0] })"
Close-Dialogs $p2
Stop-TT

# ---------------------------------------------------------------- 4. keyboard only + screen reader names
$p = Start-TT
[Input]::Front($p.MainWindowHandle)
$seen = New-Object System.Collections.Generic.List[string]
for ($i = 0; $i -lt 30; $i++) { [Input]::Key(0x09); $h = [Input]::Focused(); $n = [TT]::AccName($h); if ($n -and -not $seen.Contains($n)) { $seen.Add($n) } }
$need = 'Set speed by', 'Hold each click, in milliseconds', 'Number of clicks', 'Start delay in seconds', 'Hours', 'Minutes', 'Seconds', 'Milliseconds', 'Random ± ms', 'Mouse button', 'Click type', 'Repeat', 'Click at', 'Pick a fixed spot on screen', 'Fixed spot X', 'Fixed spot Y', 'Start  (F6)', 'Change start / stop hotkey'
$missing = @($need | Where-Object { -not $seen.Contains($_) })
Check 'Keyboard: Tab reaches every control' ($missing.Count -eq 0) "missing: $($missing -join ', '); order: $($seen -join ' > ')"
# Arrow keys change a choice; Space presses a button
$mb = Field $p 'Mouse button'
while ([TT]::AccName([Input]::Focused()) -ne 'Mouse button' -and $i -lt 60) { [Input]::Key(0x09); $i++ }
[Input]::Key(0x27); Start-Sleep -Milliseconds 200   # Right arrow
$val = [TT]::AccValue($mb)
$f = Shot $p 'keyboard-focus'; $v = Compare-Shot $f 'keyboard-focus'
Check 'Keyboard: arrow keys change a choice (Mouse button -> Right)' ($val -eq 'Right') "value '$val'"
Check 'Looks right: keyboard focus ring matches the reference picture' $v[0] $v[1]
while ([TT]::AccName([Input]::Focused()) -ne 'Start  (F6)' -and $i -lt 90) { [Input]::Key(0x09); $i++ }
[Input]::Key(0x20); Start-Sleep 1; $s1 = [TT]::Status($p.MainWindowHandle)
[TT]::Hotkey($p.MainWindowHandle); [void](Wait-Stopped $p 5)
Check 'Keyboard: Space on Start starts clicking' ($s1 -like 'Running*') "'$s1'"
$unnamed = @([TT]::Children($p.MainWindowHandle) | Where-Object { [TT]::AccRole($_) -in 42, 43, 33 -and -not [TT]::AccName($_) })
Check 'Screen readers: every button, box and choice has a name' ($unnamed.Count -eq 0) "$($unnamed.Count) unnamed"
Stop-TT

# ---------------------------------------------------------------- 5. leaks: repeat everything, watch handles and memory
$p = Start-TT
$rows = @()
for ($round = 0; $round -le 8; $round++) {
  for ($k = 0; $k -lt 40; $k++) { [TT]::Hotkey($p.MainWindowHandle); Start-Sleep -Milliseconds 30; [TT]::Hotkey($p.MainWindowHandle); Start-Sleep -Milliseconds 30 }
  [void](Wait-Stopped $p 5)
  for ($k = 0; $k -lt 5; $k++) {
    [TT]::AccPress((Field $p 'Pick a fixed spot on screen')); Start-Sleep -Milliseconds 600
    $ov = @([TT]::TopWindows($p.Id) | Where-Object { $_ -ne $p.MainWindowHandle -and [TT]::ClassOf($_) -ne '#32770' })
    foreach ($o in $ov) { [void][TT]::PostMessage($o, 0x0100, [IntPtr]0x1B, [IntPtr]::Zero) }   # Esc
    Start-Sleep -Milliseconds 400
    [TT]::AccPress((Field $p 'Change start / stop hotkey')); Start-Sleep -Milliseconds 100
    [Input]::Front($p.MainWindowHandle); [Input]::Key(0x1B); Start-Sleep -Milliseconds 100
  }
  [GC]::Collect(); Start-Sleep 1; $p.Refresh()
  $rows += [pscustomobject]@{ round = $round; gdi = [TT]::Gdi($p); user = [TT]::User($p); handles = $p.HandleCount; memMB = [math]::Round($p.PrivateMemorySize64 / 1MB, 1); threads = $p.Threads.Count }
}
$rows | Format-Table | Out-String | ForEach-Object { Say $_ }
# Rounds 0-2 are warm-up (caches and first-use allocations). Memory goes up and down as .NET collects garbage when it likes,
# so compare the average of the first three measured rounds with the last three: a real leak keeps climbing.
function Avg3($r, $f) { [math]::Round((($r | ForEach-Object { $_.$f }) | Measure-Object -Average).Average, 1) }
$a = [pscustomobject]@{ gdi = $rows[3].gdi; user = $rows[3].user; handles = $rows[3].handles; threads = $rows[3].threads; memMB = (Avg3 $rows[3..5] 'memMB') }
$z = [pscustomobject]@{ gdi = $rows[-1].gdi; user = $rows[-1].user; handles = $rows[-1].handles; threads = $rows[-1].threads; memMB = (Avg3 $rows[-3..-1] 'memMB') }
Check 'Leaks: 360 start/stops, 45 pick screens, 45 hotkey changes' (($z.gdi - $a.gdi) -le 5 -and ($z.user - $a.user) -le 5 -and ($z.handles - $a.handles) -le 25 -and ($z.memMB - $a.memMB) -le 3 -and ($z.threads - $a.threads) -le 2) "GDI $($a.gdi)->$($z.gdi), USER $($a.user)->$($z.user), handles $($a.handles)->$($z.handles), memory $($a.memMB)->$($z.memMB) MB, threads $($a.threads)->$($z.threads)"
$f = Shot $p 'after-leak-test'
Check 'Leaks: still responsive afterwards, no error messages' ([TT]::Responsive($p.MainWindowHandle) -and (Dialogs $p).Count -eq 0 -and [TT]::Status($p.MainWindowHandle) -like 'Stopped*') "$([TT]::Status($p.MainWindowHandle))"
Stop-TT

# ---------------------------------------------------------------- 6. self-update from a local "GitHub"
$old = "$env:USERPROFILE\Desktop\Update"; New-Item -ItemType Directory -Force $old | Out-Null
Copy-Item "$in\TwinTap-0.9.0.exe" "$old\TwinTap.exe"; Unblock-File "$old\TwinTap.exe"
$newBytes = [IO.File]::ReadAllBytes($exe)
$sha = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
$port = [MiniServer]::Start(); $base = "http://127.0.0.1:$port"
$rel = '{"tag_name":"v' + $version + '","assets":[{"name":"TwinTap.exe","browser_download_url":"' + $base + '/dl/TwinTap.exe"},{"name":"TwinTap.exe.sha256","browser_download_url":"' + $base + '/dl/TwinTap.exe.sha256"}]}'
[MiniServer]::Files['/latest'] = [Text.Encoding]::UTF8.GetBytes($rel)
[MiniServer]::Files['/dl/TwinTap.exe'] = $newBytes
[MiniServer]::Files['/dl/TwinTap.exe.sha256'] = [Text.Encoding]::ASCII.GetBytes("$sha  TwinTap.exe")
$env:AC_TEST_API = "$base/latest"

# Updates are silent: a newer release is downloaded and checked in the background, then swapped in when
# TwinTap closes. The title bar's screen-reader name includes its pill ("TwinTap, Restart to update").
function TitleName($p) { foreach ($h in [TT]::Children($p.MainWindowHandle)) { if ([TT]::AccRole($h) -eq 1) { return [TT]::AccName($h) } }; return '' }
function TitleBar($p) { foreach ($h in [TT]::Children($p.MainWindowHandle)) { if ([TT]::AccRole($h) -eq 1) { return $h } }; return [IntPtr]::Zero }
function Wait-Title($p, $text, $sec = 20) { $t = Get-Date; while (((Get-Date) - $t).TotalSeconds -lt $sec) { if ((TitleName $p) -like "*$text*") { return $true }; Start-Sleep -Milliseconds 250 }; return $false }
function Close-TT($p) { [void][TT]::PostMessage($p.MainWindowHandle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero); [void]$p.WaitForExit(10000); Start-Sleep 1 }
function Fresh($name) { $d = "$env:USERPROFILE\Desktop\$name"; New-Item -ItemType Directory -Force $d | Out-Null; Copy-Item "$in\TwinTap-0.9.0.exe" "$d\TwinTap.exe" -Force; Unblock-File "$d\TwinTap.exe"; return $d }
function Ver($path) { (Get-Item $path).VersionInfo.ProductVersion }

# 6a. a tampered download is refused quietly; the old version stays, and the pill offers to try again
[MiniServer]::Files['/dl/TwinTap.exe.sha256'] = [Text.Encoding]::ASCII.GetBytes(('0' * 64) + '  TwinTap.exe')
$d = Fresh 'Tampered'; $p = Start-TT "$d\TwinTap.exe"
$pill = Wait-Title $p 'Update to v'
$dl = Dialogs $p
Check 'Silent update: a download that fails its checksum is refused, without a pop-up' ($pill -and $dl.Count -eq 0 -and -not (Test-Path "$d\TwinTap.exe.new")) "title '$(TitleName $p)', $($dl.Count) pop-ups"
Close-TT $p
Check 'Silent update: after a refused download, closing leaves the old version' ((Ver "$d\TwinTap.exe") -like '0.9.0*' -and @(Get-ChildItem $d).Count -eq 1) "v$(Ver "$d\TwinTap.exe"); $(@(Get-ChildItem $d | ForEach-Object Name) -join ', ')"
[MiniServer]::Files['/dl/TwinTap.exe.sha256'] = [Text.Encoding]::ASCII.GetBytes("$sha  TwinTap.exe")

# 6b. a read-only folder: quiet at first; clicking the pill explains what to do
$ro = Fresh 'ReadOnly'
$acl = Get-Acl $ro; $everyone = New-Object Security.Principal.SecurityIdentifier 'S-1-1-0'
$deny = New-Object Security.AccessControl.FileSystemAccessRule $everyone, 'Write, Delete, DeleteSubdirectoriesAndFiles', 'ContainerInherit, ObjectInherit', 'None', 'Deny'
$acl.AddAccessRule($deny); Set-Acl $ro $acl
$p = Start-TT "$ro\TwinTap.exe"
$pill = Wait-Title $p 'Update to v'; $quiet = (Dialogs $p).Count -eq 0
[TT]::AccPress((TitleBar $p)); Start-Sleep 4
$msg = ((Dialogs $p) | ForEach-Object { Dialog-Text $_ }) -join ' '
Check 'Silent update: a read-only folder stays quiet, and explains when you click the pill' ($pill -and $quiet -and $msg -match 'read-only') "pill $pill, quiet ${quiet}: $msg"
Close-Dialogs $p; Stop-TT
$acl = Get-Acl $ro; [void]$acl.RemoveAccessRule($deny); Set-Acl $ro $acl

# 6c. the main path: a release appears while TwinTap is open -> downloaded quietly -> installed on close
$env:AC_TEST_CHECK_MS = '3000'
[MiniServer]::Files['/latest'] = [Text.Encoding]::UTF8.GetBytes('{"tag_name":"v0.9.0","assets":[]}')
$d = Fresh 'Silent'; $p = Start-TT "$d\TwinTap.exe"
Start-Sleep 2; $before = TitleName $p
[TT]::Hotkey($p.MainWindowHandle); Start-Sleep -Milliseconds 300     # clicking while the update arrives
[MiniServer]::Files['/latest'] = [Text.Encoding]::UTF8.GetBytes($rel)
$ready = Wait-Title $p 'Restart to update' 30
$still = [TT]::Status($p.MainWindowHandle)
[TT]::Hotkey($p.MainWindowHandle); [void](Wait-Stopped $p 5)
Check 'Silent update: a new release is found while open and downloaded without asking' ($before -eq 'TwinTap' -and $ready -and (Dialogs $p).Count -eq 0 -and -not $p.HasExited) "before '$before', after '$(TitleName $p)'"
Check 'Silent update: clicking carries on while it downloads' ($still -like 'Running*') "'$still'"
Close-TT $p
$others = @(Get-Process TwinTap -ErrorAction SilentlyContinue)
Check 'Silent update: closing TwinTap installs it, without reopening' ((Ver "$d\TwinTap.exe") -like "$version*" -and $others.Count -eq 0) "now v$(Ver "$d\TwinTap.exe"), $($others.Count) copies running"
$p = Start-TT "$d\TwinTap.exe"; Start-Sleep 2
$left = @(Get-ChildItem $d -Force | ForEach-Object Name)
Check 'Silent update: next start is the new version, with no leftover files' ($p.MainWindowHandle -ne [IntPtr]::Zero -and (TitleName $p) -eq 'TwinTap' -and $left.Count -eq 1) "title '$(TitleName $p)'; $($left -join ', ')"
Stop-TT
Remove-Item Env:\AC_TEST_CHECK_MS

# 6d. "Restart to update" installs straight away
$d = Fresh 'RestartNow'; $p = Start-TT "$d\TwinTap.exe"
$ready = Wait-Title $p 'Restart to update'
[TT]::AccPress((TitleBar $p))
$t = Get-Date; $newP = $null
while (((Get-Date) - $t).TotalSeconds -lt 20) { Start-Sleep 1; $newP = Get-Process TwinTap -ErrorAction SilentlyContinue | Where-Object { $_.Id -ne $p.Id -and $_.MainWindowHandle -ne [IntPtr]::Zero } | Select-Object -First 1; if ($newP) { break } }
Start-Sleep 3
$left = @(Get-ChildItem $d -Force | ForEach-Object Name)
Check 'Silent update: "Restart to update" restarts as the new version' ($ready -and $null -ne $newP -and $p.HasExited -and (Ver "$d\TwinTap.exe") -like "$version*") "ready $ready; now v$(Ver "$d\TwinTap.exe"); restarted $($null -ne $newP)"
Check 'Silent update: no leftover files after restarting' ($left.Count -eq 1) "$($left -join ', ')"
if ($newP) { $f = Shot $newP 'after-update' }
Stop-TT
Remove-Item Env:\AC_TEST_API
# ---------------------------------------------------------------- 7. recovery from an interrupted update
Set-Content "$app\TwinTap.exe.new" 'half a download'; Copy-Item $exe "$app\TwinTap.exe.old"
$p = Start-TT; Start-Sleep 2
Check 'Recovery: leftovers from an interrupted update are cleaned up' ((-not (Test-Path "$app\TwinTap.exe.new")) -and (-not (Test-Path "$app\TwinTap.exe.old")) -and $p.MainWindowHandle -ne [IntPtr]::Zero) ''
Stop-TT

$results | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $out 'results.json') -Encoding utf8
Say 'DONE'
