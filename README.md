# TwinTap

A small, dark-themed auto clicker for Windows. Made by JC Labs. Licence: GPL-3.0-or-later.

Downloads: [github.com/JakeCoolnia/TwinTap](https://github.com/JakeCoolnia/TwinTap/releases) · [jclabs.pages.dev/twintap](https://jclabs.pages.dev/twintap)

TwinTap is one C# file built into a single `TwinTap.exe` (about 70 KB). It runs on the .NET Framework 4.x that comes with Windows 10 and 11, so it needs no installer, runtime or NuGet packages, and it never writes settings files.

## Build it

```powershell
.\build.ps1
```

That draws `app.ico` (`make-icon.ps1`), compiles `TwinTap.cs` with the C# compiler that comes with Windows (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`), and writes:

- `TwinTap.exe`, the app
- `TwinTap.exe.sha256`, its checksum, which the updater uses to check downloads

The compiler is C# 5, so the code avoids newer syntax (no string interpolation, `?.` or expression-bodied members). Any compiler warning fails the build.

Test builds (they go in `test\out\`, which git ignores):

- `.\build.ps1 -Define DRYRUN -Out test\out\TwinTap-dryrun.exe`: never touches the real mouse.
- `.\build.ps1 -Define UPDATE_TEST -Out test\out\TwinTap-0.9.0.exe`: see [Testing the updater](#testing-the-updater).

Both test builds also read two environment variables for layout checks: AC_TEST_SCALE (for example 1.5) pretends the display is at that scale, and AC_TEST_WIN10=1 draws the window the Windows 10 way (no native rounded corners, so it clips itself to a rounded region instead).

## Release a new version

1. Raise `AppInfo.Version` at the top of `TwinTap.cs` (e.g. `1.0.0` → `1.0.1`).
2. Run the tests (see [Test it](#test-it)); all of them must pass.
3. Run `.\build.ps1`.
4. Make a release on [JakeCoolnia/TwinTap](https://github.com/JakeCoolnia/TwinTap/releases) tagged `v` + that version (`v1.0.1`), and attach both `TwinTap.exe` and `TwinTap.exe.sha256`.
5. Run `powershell -File make-screenshots.ps1` and copy the PNGs from `test\out\screenshots\` to the downloads repo's `screenshots\` folder, so they show the new version.

## How updates work

`AppInfo.UpdateRepo` names the repo whose releases hold the app (`JakeCoolnia/TwinTap`). Set it to `""` to build a copy that never goes online.

Updates are silent: nothing asks, and TwinTap never restarts on its own (it keeps no settings, so a surprise restart would throw away whatever was set up).

1. 3 seconds after it opens (so it never competes with startup), every 4 hours while it's open, and when you click the version number in the title bar, the app reads `https://api.github.com/repos/<UpdateRepo>/releases/latest`. It sends back the `ETag` from the last answer, so when nothing has changed GitHub replies `304 Not Modified` (a few bytes, and it doesn't count against GitHub's request limit) and the last answer is reused.
2. If the release's tag is a newer version than `AppInfo.Version`, it quietly downloads the release's `.exe` asset to `TwinTap.exe.new` next to the running exe. The download must start with `MZ` and match the `.exe.sha256` asset, or it's deleted. A release without a `.exe.sha256` is never used. Clicking carries on throughout.
3. Once it's checked, a **Restart to update** pill appears in the title bar.
4. When TwinTap closes, the download is checked again, the running exe is renamed to `TwinTap.exe.old` (Windows allows renaming a running exe) and the new one takes its name, so the next start is the new version. **Restart to update** does the same straight away and starts the new version with `--wait-pid <old pid>`, so it waits for the old copy to close before it registers the hotkey.
5. On start, the app deletes any leftover `.old` or `.new` file next to it.

If a background download fails (no checksum match, a read-only folder such as Program Files, a dropped connection), there's no pop-up: an **Update to vX.Y.Z** pill appears instead, and clicking it tries again and explains what went wrong.
Every request gives up after 20 seconds, so a stuck connection can't leave "checking…" up for minutes.

### Testing the updater

Building with `-define:UPDATE_TEST` makes a copy that reports version `0.9.0`, reads the release JSON from the URL in the `AC_TEST_API` environment variable instead of GitHub, and checks every `AC_TEST_CHECK_MS` milliseconds instead of every 4 hours when that's set. Point it at a local server that serves a release JSON, the new exe and its `.sha256` to try the whole download, check and swap. Normal builds contain none of this.

## Test it

The same release checks as Zero+ (minus its 8-hour soak):

| Command | What it checks |
|---|---|
| `.\test\run-unit.ps1` | 91 unit tests: version parsing, number boxes, the click engine (exact counts, speed accuracy at 1/10/100 ms, random timing, double clicks, fixed spot, instant stop, 3,000 rapid start/stops never running two loops; clicks per second with exact fractional timing, time limits, start delay and cancelling it, held clicks always being let go), the emergency stop (corners on one, two and stacked monitors, the virtual pointer in fixed-spot mode), the layout at 100/125/150/175/200% (nothing overlapping, spilling or cut off, and the window fitting a 1080p screen at 150%), and the updater against a local fake GitHub (newer/older/odd releases, timeouts, wrong checksum, not-a-program, missing checksum, 404, read-only folder, install on close, a download changed after it was checked, restart to update, put-back on failure, cleanup, `304 Not Modified` reuse) |
| `powershell -File test\budgets.ps1` | Speed and size limits in `test\budgets.json`: exe size, startup time, memory, GDI/USER objects, handles, threads, idle CPU, CPU while clicking, and clicks per second at 1 ms while minimised. Uses the dry-run build, so the mouse is never touched |
| `powershell -File test\sandbox\run-sandbox.ps1` | In Windows Sandbox (a throwaway Windows with no network): first start on a clean PC, no files written anywhere, real left/right/middle and double clicks counted by a target window, speed while minimised, a 3-second time limit, 20 clicks per second, the start-delay countdown, held clicks, the emergency stop in fixed-spot and cursor modes (and not tripping when the fixed spot itself is in a corner), the window at 125/150/200% and drawn the Windows 10 way, the F6 hotkey and changing it with the real keyboard, a second copy fighting over the hotkey, Tab/arrow/Space keyboard use, screen-reader names, leak rounds (200 start/stops, 25 pick screens, 25 hotkey changes), screenshots compared with `test\visual\baseline`, silent updates from 0.9.0 (a release appearing while it's open and clicking, downloaded without asking, installed on close; "Restart to update"; a tampered download; a read-only folder), and cleanup after an interrupted update. Add `-UpdateBaselines` after a deliberate design change |

Screenshots and the log of the last Sandbox run land in `test\sandbox\results\` (ignored by git).

## Layout

| File | What it is |
|---|---|
| `TwinTap.cs` | The whole app: theme, custom controls (cards, pill selectors, number boxes, title bar), the clicker, the pick-a-spot overlay and the updater |
| `build.ps1` | Builds `TwinTap.exe` and its checksum |
| `test\` | The tests above, plus `Probe.cs` (reads TwinTap's windows the way screen readers do) |
| `make-icon.ps1` | Draws `app.ico` (7 sizes, 16 to 256 px). The title bar draws the same logo in `Theme.DrawLogo` |
| `make-screenshots.ps1` | Makes the screenshots for the downloads repo and the website (the plain window, and the window on a 1280×800 backdrop with default settings, set up, and choosing a hotkey). Uses a dry-run build driven by window messages, so your mouse and keyboard are never used |

## How clicking works

Clicks are sent with `SendInput` from a background thread (`Clicker`), one call per click so a double click's presses can't be split. The interval is timed against a `Stopwatch` with the Windows timer resolution raised to 1 ms (`timeBeginPeriod`, only when clicks are under a second apart, to save battery), so long runs don't drift. While clicking, the app opts out of Windows 11's power throttling, which otherwise slows the timers of minimised programs. Each run has its own stop signal and number, so mashing the hotkey can never leave two click loops running. If a click is late, the next one isn't rushed to catch up. The schedule is kept in fractional milliseconds, so "3 per second" really is 333.3 ms apart. A start delay waits on the same stop signal, so stopping during the countdown is instant. Held clicks send the press and the release separately, and the release is in a `finally`, so the button is never left down. Fixed-spot clicks move the cursor with `SetCursorPos` first.

The emergency stop (`CornerGuard`) is a low-level mouse hook that runs only while clicking. TwinTap's own clicks carry a marker in `dwExtraInfo` (and `SetCursorPos` never reaches the hook), so every move it sees is the user's. It adds each move to a virtual pointer, kept on the screens like the real one, so it still works in fixed-spot mode where the real cursor keeps being put back. When that pointer reaches an outer corner of a screen (one with no other monitor beyond either edge), clicking stops with "Corner stop". The hotkey is a system-wide `RegisterHotKey`, so it works while other programs have focus. The app is DPI-aware: layout and text are both sized from one scale (`Theme.SetScale`), and screen positions are real pixels.
