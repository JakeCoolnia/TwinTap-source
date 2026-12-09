# TwinTap

A small, dark-themed auto clicker for Windows. Made by JC Labs. Licence: GPL-3.0-or-later.

Downloads: [github.com/JakeCoolnia/TwinTap](https://github.com/JakeCoolnia/TwinTap/releases) · [jclabs.pages.dev/twintap](https://jclabs.pages.dev/twintap)

TwinTap is one C# file built into a single `TwinTap.exe` (about 40 KB). It runs on the .NET Framework 4.x that comes with Windows 10 and 11, so it needs no installer, runtime or NuGet packages, and it never writes settings files.

## Build it

```powershell
.\build.ps1
```

That draws `app.ico` (`make-icon.ps1`), compiles `TwinTap.cs` with the C# compiler that comes with Windows (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`), and writes:

- `TwinTap.exe`, the app
- `TwinTap.exe.sha256`, its checksum, which the updater uses to check downloads

The compiler is C# 5, so the code avoids newer syntax (no string interpolation, `?.` or expression-bodied members).

## Release a new version

1. Raise `AppInfo.Version` at the top of `TwinTap.cs` (e.g. `1.0.0` → `1.0.1`).
2. Run `.\build.ps1`.
3. Make a release on [JakeCoolnia/TwinTap](https://github.com/JakeCoolnia/TwinTap/releases) tagged `v` + that version (`v1.0.1`), and attach both `TwinTap.exe` and `TwinTap.exe.sha256`.

## How updates work

`AppInfo.UpdateRepo` names the repo whose releases hold the app (`JakeCoolnia/TwinTap`). Set it to `""` to build a copy that never goes online.

1. At start (and when you click the version number in the title bar), the app reads `https://api.github.com/repos/<UpdateRepo>/releases/latest`.
2. If the release's tag is a newer version than `AppInfo.Version`, an **Update to vX.Y.Z** pill appears in the title bar.
3. Clicking it downloads the release's `.exe` asset to `TwinTap.exe.new` next to the running exe. The download must start with `MZ` and match the `.exe.sha256` asset, if the release has one, or it's deleted.
4. The running exe is renamed to `TwinTap.exe.old` (Windows allows renaming a running exe), the new one takes its name, and it's started with `--wait-pid <old pid>` so it waits for the old copy to close before it registers the hotkey.
5. On start, the app deletes any leftover `.old` or `.new` file next to it.

If the exe's folder isn't writable (e.g. Program Files), the update stops with a message asking you to move it.

### Testing the updater

Building with `-define:UPDATE_TEST` makes a copy that reports version `0.9.0`, reads the release JSON from the URL in the `AC_TEST_API` environment variable instead of GitHub, and installs an update without asking. Point it at a local server that serves a release JSON, the new exe and its `.sha256` to try the whole download, check, swap and restart. Normal builds contain none of this.

## Layout

| File | What it is |
|---|---|
| `TwinTap.cs` | The whole app: theme, custom controls (cards, pill selectors, number boxes, title bar), the clicker, the pick-a-spot overlay and the updater |
| `build.ps1` | Builds `TwinTap.exe` and its checksum |
| `make-icon.ps1` | Draws `app.ico` (7 sizes, 16 to 256 px). The title bar draws the same logo in `Theme.DrawLogo` |

## How clicking works

Clicks are sent with `SendInput` from a background thread. The interval is timed against a `Stopwatch` with the Windows timer resolution raised to 1 ms (`timeBeginPeriod`), so long runs don't drift. If a click is late, the next one isn't rushed to catch up. Fixed-spot clicks move the cursor with `SetCursorPos` first. The hotkey is a system-wide `RegisterHotKey`, so it works while other programs have focus. The app is DPI-aware, so screen positions are real pixels.
