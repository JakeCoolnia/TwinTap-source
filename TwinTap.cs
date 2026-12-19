// TwinTap - dark, rounded, Discord-style UI. WinForms on .NET Framework 4 (C# 5 compatible)
// Build: run build.ps1
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle(AutoClicker.AppInfo.Name)]
[assembly: AssemblyProduct(AutoClicker.AppInfo.Name)]
[assembly: AssemblyCompany(AutoClicker.AppInfo.Publisher)]
[assembly: AssemblyCopyright("© 2026 " + AutoClicker.AppInfo.Publisher)]
[assembly: AssemblyDescription("Auto clicker with adjustable speed, button and position")]
[assembly: AssemblyVersion(AutoClicker.AppInfo.Version + ".0")]
[assembly: AssemblyFileVersion(AutoClicker.AppInfo.Version + ".0")]

namespace AutoClicker
{
    // ===================================================================== app settings (edit before publishing)
    static class AppInfo
    {
        public const string Name = "TwinTap";   // window title + exe metadata
#if UPDATE_TEST
        public const string Version = "0.9.0";       // test builds pretend to be old so they find an "update"
#else
        public const string Version = "1.1.0";       // bump this for every release; tag the GitHub release "v1.0.0" etc.
#endif
        public const string Publisher = "JC Labs";
        // GitHub repo that hosts releases, as "owner/repo". Leave empty to turn update checks off.
        public const string UpdateRepo = "JakeCoolnia/TwinTap";
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // After a self-update the new exe is started with --wait-pid so the old one can fully close first.
            for (int i = 0; i < args.Length - 1; i++)
            {
                int pid;
                if (args[i] == "--wait-pid" && int.TryParse(args[i + 1], out pid))
                {
                    try { Process.GetProcessById(pid).WaitForExit(10000); } catch { }
                }
            }
            Updater.CleanupOldFiles();

            // Never leave a crash dialog up while clicks keep firing: stop first, then explain.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                Clicker.StopAll();
                MessageBox.Show("Something went wrong, so clicking was stopped.\n\n" + e.Exception.Message, AppInfo.Name,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };

            try { Native.SetProcessDPIAware(); } catch { }
            float scale;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
#if DRYRUN || UPDATE_TEST
            // Test builds can pretend to run at another display scale (125%, 150%, ...) to check the layout.
            float ts;
            if (float.TryParse(Environment.GetEnvironmentVariable("AC_TEST_SCALE"), NumberStyles.Float, CultureInfo.InvariantCulture, out ts) && ts >= 1 && ts <= 3) scale = ts;
#endif
            Theme.SetScale(scale);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    // ===================================================================== updater
    // Checks the latest GitHub release of AppInfo.UpdateRepo at start and every few hours. If its tag
    // (e.g. "v1.2.0") is newer than AppInfo.Version, it quietly downloads the release's .exe next to the
    // running one and checks it against the release's "<name>.exe.sha256". The new version is swapped in
    // when TwinTap closes (or straight away from the "Restart to update" pill). No files are kept outside
    // the exe's folder.
    class UpdateInfo
    {
        public Version Version;
        public string Tag, ExeUrl, ShaUrl;
        public string Sha;   // the verified SHA-256 of the downloaded file, filled in by Download
    }

    static class Updater
    {
#if UPDATE_TEST
        public static bool Enabled { get { return true; } }
        static string ReleaseApi { get { return Environment.GetEnvironmentVariable("AC_TEST_API"); } }
#else
        public static bool Enabled { get { return !string.IsNullOrEmpty(AppInfo.UpdateRepo); } }
        static string ReleaseApi { get { return "https://api.github.com/repos/" + AppInfo.UpdateRepo + "/releases/latest"; } }
#endif
        public static Version Current { get { return ParseVersion(AppInfo.Version); } }

        // Tests point these at a temp folder and a fake process starter.
        internal static string ExePathOverride = null;
        internal static Action<string, string> StartProcess = (file, args) => Process.Start(file, args);
        internal static int TimeoutMs = 20000;
        internal static int FirstCheckMs = 3000;   // after opening
#if UPDATE_TEST
        // Test builds can check every few seconds instead of every 4 hours.
        internal static int CheckEveryMs { get { int ms; return int.TryParse(Environment.GetEnvironmentVariable("AC_TEST_CHECK_MS"), out ms) && ms > 0 ? ms : 4 * 3600 * 1000; } }
#else
        internal static int CheckEveryMs { get { return 4 * 3600 * 1000; } }
#endif

        // GitHub answers "304 Not Modified" (a few bytes, and free of its request limit) when the release
        // hasn't changed since the last check, so later checks reuse the last answer.
        static string lastEtag;
        static UpdateInfo lastResult;
        internal static void ForgetLastCheck() { lastEtag = null; lastResult = null; }

        static string ExePath { get { return ExePathOverride ?? Application.ExecutablePath; } }
        static string NewPath { get { return ExePath + ".new"; } }
        static string OldPath { get { return ExePath + ".old"; } }

        // WebClient has no timeout of its own (it waits 100 s, then forever while reading), so a stuck
        // connection would leave "checking…" up for minutes.
        sealed class TimedWebClient : WebClient
        {
            protected override WebRequest GetWebRequest(Uri address)
            {
                WebRequest r = base.GetWebRequest(address);
                r.Timeout = TimeoutMs;
                HttpWebRequest h = r as HttpWebRequest;
                if (h != null) h.ReadWriteTimeout = TimeoutMs;
                return r;
            }
        }

        static WebClient Client()
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; // TLS 1.2
            WebClient wc = new TimedWebClient();
            wc.Headers[HttpRequestHeader.UserAgent] = "TwinTap-Updater";
            return wc;
        }

        public static Version ParseVersion(string s)
        {
            if (s == null) return null;
            s = s.Trim().TrimStart('v', 'V');
            int dash = s.IndexOfAny(new[] { '-', '+' });
            if (dash >= 0) s = s.Substring(0, dash);
            Version v;
            if (!Version.TryParse(s, out v)) return null;
            // Normalise so 1.2 == 1.2.0
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        // Returns info about a newer release, or null if up to date. Throws on network/parse errors.
        public static UpdateInfo Check()
        {
            if (!Enabled) return null;
            string json, etag;
            using (WebClient wc = Client())
            {
                wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                if (lastEtag != null) wc.Headers[HttpRequestHeader.IfNoneMatch] = lastEtag;
                try { json = wc.DownloadString(ReleaseApi); }
                catch (WebException ex)
                {
                    HttpWebResponse hr = ex.Response as HttpWebResponse;
                    if (hr != null && hr.StatusCode == HttpStatusCode.NotModified) return lastResult;
                    throw;
                }
                etag = wc.ResponseHeaders != null ? wc.ResponseHeaders[HttpResponseHeader.ETag] : null;
            }
            UpdateInfo result = Parse(json);
            lastEtag = etag; lastResult = result;
            return result;
        }

        static UpdateInfo Parse(string json)
        {
            Dictionary<string, object> rel = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            string tag = rel.ContainsKey("tag_name") ? rel["tag_name"] as string : null;
            Version v = ParseVersion(tag);
            if (v == null || v <= Current) return null;

            UpdateInfo info = new UpdateInfo { Version = v, Tag = tag };
            IEnumerable assets = rel.ContainsKey("assets") ? rel["assets"] as IEnumerable : null;
            if (assets != null)
            {
                foreach (object o in assets)
                {
                    Dictionary<string, object> a = o as Dictionary<string, object>;
                    if (a == null) continue;
                    string name = (a.ContainsKey("name") ? a["name"] as string : null) ?? "";
                    string url = a.ContainsKey("browser_download_url") ? a["browser_download_url"] as string : null;
                    if (url == null) continue;
                    if (info.ExeUrl == null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) info.ExeUrl = url;
                    else if (name.EndsWith(".exe.sha256", StringComparison.OrdinalIgnoreCase)) info.ShaUrl = url;
                }
            }
            // No checksum, no update: every release publishes "<name>.exe.sha256" next to the exe.
            return info.ExeUrl == null || info.ShaUrl == null ? null : info;
        }

        // Downloads on a background thread. progress(0-100) and done(error or null) are raised on the UI thread.
        public static void Download(UpdateInfo info, ISynchronizeInvoke ui, Action<int> progress, Action<string> done)
        {
            Thread t = new Thread(delegate ()
            {
                string error = null;
                try
                {
                    if (File.Exists(NewPath)) File.Delete(NewPath);
                    using (WebClient wc = Client())
                    {
                        if (info.ShaUrl == null) throw new Exception("This release has no checksum, so it can't be checked.");
                        string sha = wc.DownloadString(info.ShaUrl).Trim();
                        string[] parts = sha.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                        string expected = parts.Length > 0 ? parts[0].ToLowerInvariant() : "";
                        if (expected.Length != 64) throw new Exception("The release's checksum file isn't valid.");
                        wc.Headers[HttpRequestHeader.UserAgent] = "TwinTap-Updater";
                        int last = -1;
                        wc.DownloadProgressChanged += (s, e) =>
                        {
                            if (e.ProgressPercentage != last) { last = e.ProgressPercentage; int p = last; try { ui.BeginInvoke(progress, new object[] { p }); } catch { } }
                        };
                        // DownloadFileAsync + wait gives progress events; DownloadFile alone doesn't.
                        ManualResetEvent fin = new ManualResetEvent(false);
                        Exception dlErr = null;
                        wc.DownloadFileCompleted += (s, e) => { dlErr = e.Error; fin.Set(); };
                        wc.DownloadFileAsync(new Uri(info.ExeUrl), NewPath);
                        fin.WaitOne();
                        if (dlErr != null)
                        {
                            // A folder the app can't write to shows up wrapped inside a WebException.
                            for (Exception x = dlErr; x != null; x = x.InnerException)
                                if (x is UnauthorizedAccessException) throw x;
                            throw dlErr;
                        }

                        byte[] head = new byte[2];
                        using (FileStream fs = File.OpenRead(NewPath)) fs.Read(head, 0, 2);
                        if (head[0] != 'M' || head[1] != 'Z') throw new Exception("The downloaded file isn't a valid program.");
                        string actual;
                        using (SHA256 h = SHA256.Create()) using (FileStream fs = File.OpenRead(NewPath))
                            actual = BitConverter.ToString(h.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                        if (actual != expected) throw new Exception("The download didn't match its checksum, so it was discarded.");
                        info.Sha = actual;
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    error = "This folder is read-only for the app. Move the exe somewhere you can write to (like your Desktop or Documents) and try again.";
                }
                catch (Exception ex) { error = ex.Message; }
                if (error != null) { try { File.Delete(NewPath); } catch { } }
                try { ui.BeginInvoke(done, new object[] { error }); } catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        static string Hash(string path)
        {
            using (SHA256 h = SHA256.Create()) using (FileStream fs = File.OpenRead(path))
                return BitConverter.ToString(h.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        // Puts the downloaded exe in place of the running one (Windows allows renaming a running exe; the
        // old file is deleted the next time TwinTap starts). The download is checked again first, in case it
        // was changed while it waited. Returns an error message, or null on success.
        static void Swap(string sha)
        {
            if (!File.Exists(NewPath)) throw new FileNotFoundException("The update hasn't been downloaded.", NewPath);
            if (sha != null && Hash(NewPath) != sha) { try { File.Delete(NewPath); } catch { } throw new Exception("The downloaded update changed since it was checked, so it was discarded."); }
            if (File.Exists(OldPath)) File.Delete(OldPath);
            File.Move(ExePath, OldPath);
            try { File.Move(NewPath, ExePath); }
            catch { File.Move(OldPath, ExePath); throw; }
        }

        // Used when TwinTap closes: the next start is the new version.
        public static string Install(string sha)
        {
            try { Swap(sha); return null; }
            catch (Exception ex) { return ex.Message; }
        }

        // Used by "Restart to update": swaps, then starts the new version, which waits for this one to close.
        public static string InstallAndRestart(string sha = null)
        {
            try
            {
                Swap(sha);
                try { StartProcess(ExePath, "--wait-pid " + Process.GetCurrentProcess().Id); }
                catch { File.Move(ExePath, NewPath); File.Move(OldPath, ExePath); throw; } // couldn't start it: put the old one back
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        public static void CleanupOldFiles()
        {
            foreach (string p in new[] { OldPath, NewPath })
            {
                for (int i = 0; i < 10 && File.Exists(p); i++)
                {
                    try { File.Delete(p); } catch { Thread.Sleep(200); }
                }
            }
        }
    }

    // ===================================================================== native
    static class Native
    {
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mod, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint p);
        [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint p);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT { public uint type; public MOUSEINPUT mi; }

        public const uint LEFTDOWN = 0x02, LEFTUP = 0x04, RIGHTDOWN = 0x08, RIGHTUP = 0x10, MIDDLEDOWN = 0x20, MIDDLEUP = 0x40;

        // TwinTap's own clicks carry this tag, so the emergency stop can tell them from the user's mouse.
        public static readonly IntPtr Marker = (IntPtr)0x54775450;

        // One SendInput call per click (or per double click), so nothing can slip in between the presses.
        public static void Click(uint down, uint up, bool dbl)
        {
#if DRYRUN
            return; // test builds never touch the real mouse
#else
            INPUT[] inp = new INPUT[dbl ? 4 : 2];
            for (int i = 0; i < inp.Length; i++) { inp[i].type = 0; inp[i].mi.dwFlags = i % 2 == 0 ? down : up; inp[i].mi.dwExtraInfo = Marker; }
            SendInput((uint)inp.Length, inp, Marshal.SizeOf(typeof(INPUT)));
#endif
        }

        // A single press or release, for clicks that hold the button down for a while.
        public static void Press(uint flag)
        {
#if !DRYRUN
            INPUT[] inp = new INPUT[1];
            inp[0].mi.dwFlags = flag; inp[0].mi.dwExtraInfo = Marker;
            SendInput(1, inp, Marshal.SizeOf(typeof(INPUT)));
#endif
        }

        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }
        public delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool GetPhysicalCursorPos(out POINT p);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);

        public static void MoveTo(int x, int y)
        {
#if !DRYRUN
            SetCursorPos(x, y);
#endif
        }

        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr h, int infoClass, ref POWER_THROTTLING s, int size);
        [StructLayout(LayoutKind.Sequential)] struct POWER_THROTTLING { public uint Version, ControlMask, StateMask; }

        // Windows 11 slows timers (and may move work to efficiency cores) for programs whose window is
        // minimised or hidden, which made fast clicking drift while TwinTap was out of sight. While
        // clicking, opt out of both; afterwards hand the decision back to Windows.
        public static void KeepTimersAccurate(bool on)
        {
            try
            {
                POWER_THROTTLING st = new POWER_THROTTLING { Version = 1, ControlMask = on ? 0x5u : 0u, StateMask = 0 };
                SetProcessInformation(GetCurrentProcess(), 4 /*ProcessPowerThrottling*/, ref st, Marshal.SizeOf(typeof(POWER_THROTTLING)));
            }
            catch { } // older Windows: nothing to opt out of
        }
    }

    // ===================================================================== click engine
    class ClickSettings
    {
        public double Interval = 100;   // ms between clicks (fractional for "clicks per second", e.g. 3/s = 333.3 ms)
        public int Random;              // ± ms of random variation
        public uint Down = Native.LEFTDOWN, Up = Native.LEFTUP;
        public bool Double;
        public int HoldMs;              // 0: press and release at once; otherwise keep the button down this long
        public long MaxClicks = -1;     // -1: no click limit
        public long MaxMs = -1;         // -1: no time limit; otherwise stop this long after the first click
        public int StartDelayMs;        // wait this long before the first click
        public bool FixedPos;
        public int X, Y;
    }

    // Runs clicks on one background thread. Each run has its own number and only starts once the last has
    // fully finished, so pressing the hotkey twice quickly can never leave two loops running or let an old
    // run's ending stop a new one.
    class Clicker
    {
        class Run { public long Id, Count; }
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly AutoResetEvent work = new AutoResetEvent(false);
        Thread worker;
        ClickSettings pending;

        static readonly List<Clicker> all = new List<Clicker>();
        readonly object gate = new object();
        Run current;
        long nextId;

        public Action<int, int> MoveTo = Native.MoveTo;
        public Action<uint, uint, bool> Click = Native.Click;
        public Action<uint> Press = Native.Press;
        public Action<bool> Throttle = Native.KeepTimersAccurate;
        public event Action<long> Progress;            // count, about every 50 ms (worker thread)
        public event Action<long, long> Stopped;       // run id, final count, once per run (worker thread)

        public Clicker() { lock (all) all.Add(this); }

        public bool Running { get { lock (gate) return current != null; } }
        public long CurrentRunId { get { lock (gate) return current != null ? current.Id : -1; } }
        public long Count { get { Run r; lock (gate) r = current; return r == null ? 0 : Interlocked.Read(ref r.Count); } }

        // Returns the new run's id, or -1 if a run is still going (or still finishing).
        public long Start(ClickSettings s)
        {
            lock (gate)
            {
                if (current != null) return -1;
                Run r = new Run { Id = ++nextId };
                current = r; pending = s;
                stop.Reset();   // safe: with no current run the worker isn't waiting on it
                if (worker == null)
                {
                    worker = new Thread(WorkerLoop);
                    worker.IsBackground = true;
                    worker.Priority = ThreadPriority.AboveNormal;
                    worker.Start();
                }
                work.Set();
                return r.Id;
            }
        }

        public void Stop() { lock (gate) { if (current != null) stop.Set(); } }

        // One long-lived thread runs every click run. Making a thread per run left a few handles behind
        // each time until the garbage collector got round to them.
        void WorkerLoop()
        {
            while (true)
            {
                work.WaitOne();
                Run r; ClickSettings s;
                lock (gate) { r = current; s = pending; }
                if (r != null) Loop(r, s);
            }
        }

        public static void StopAll() { lock (all) foreach (Clicker c in all) c.Stop(); }

        void Loop(Run r, ClickSettings s)
        {
            double minDelay = Math.Max(1, s.Interval - s.Random);
            // The 1 ms timer costs battery, so only ask for it when clicks (or holds) are less than a second apart.
            bool fine = minDelay < 1000 || (s.HoldMs > 0 && s.HoldMs < 1000);
            if (fine) Native.timeBeginPeriod(1);
            Throttle(true);
            Random rng = new Random();
            Stopwatch sw = Stopwatch.StartNew();
            long lastReport = 0;
            double next = s.StartDelayMs;                                    // when the next click is due
            double end = s.MaxMs > 0 ? s.StartDelayMs + s.MaxMs : double.MaxValue;
            try
            {
                if (s.StartDelayMs > 0 && stop.WaitOne(s.StartDelayMs)) return;   // stopped during the countdown
                while (true)
                {
                    if (sw.Elapsed.TotalMilliseconds >= end - 1) break;       // time's up (waits can end up to 1 ms early, see below)
                    if (s.FixedPos) MoveTo(s.X, s.Y);
                    bool stopped = false;
                    if (s.HoldMs <= 0) Click(s.Down, s.Up, s.Double);
                    else
                    {
                        for (int k = 0; k < (s.Double ? 2 : 1) && !stopped; k++)
                        {
                            Press(s.Down);
                            try { stopped = stop.WaitOne(s.HoldMs); }
                            finally { Press(s.Up); }                         // never leave the button held down
                        }
                    }
                    long c = Interlocked.Increment(ref r.Count);

                    if (sw.ElapsedMilliseconds - lastReport >= 50) { lastReport = sw.ElapsedMilliseconds; if (Progress != null) Progress(c); }
                    if (stopped) break;
                    if (s.MaxClicks > 0 && c >= s.MaxClicks) break;

                    double delay = s.Interval;
                    if (s.Random > 0) delay = Math.Max(1, s.Interval + rng.Next(-s.Random, s.Random + 1));
                    next += delay;
                    if (next < sw.Elapsed.TotalMilliseconds) next = sw.Elapsed.TotalMilliseconds; // fell behind: carry on, don't burst to catch up
                    // Wait for the next click (or the end of a timed run). Windows' 1 ms timer can wake a fraction
                    // of a millisecond early; treating that as on time (rather than sleeping a whole extra tick)
                    // is what keeps 1 ms clicking at a full 1,000 a second. A long wait that wakes early waits again.
                    while (true)
                    {
                        double left = Math.Min(next, end) - sw.Elapsed.TotalMilliseconds;
                        if (left < 1) break;
                        if (stop.WaitOne((int)Math.Min(left, int.MaxValue))) { stopped = true; break; }
                    }
                    if (stopped) break;
                }
            }
            finally
            {
                if (fine) Native.timeEndPeriod(1);
                Throttle(false);
                lock (gate) { if (current == r) current = null; }
                if (Stopped != null) Stopped(r.Id, Interlocked.Read(ref r.Count));
            }
        }
    }

    // ===================================================================== emergency stop
    // Pushing the mouse into a corner of the screen stops clicking. In "Fixed spot" mode TwinTap keeps
    // putting the cursor back, so this follows where the user's mouse *would* be: every real mouse move
    // (TwinTap's own input is tagged and ignored) moves a virtual pointer, held inside the screens like the
    // real one. Only outer corners count, not the places where two monitors meet.
    class CornerGuard : IDisposable
    {
        public const int Zone = 3;   // pixels from each edge
        readonly Native.HookProc proc;
        readonly Rectangle[] screens;
        IntPtr hook;
        Point vp;
        bool fired;
        public event Action Hit;     // once, on the thread that created the guard

        public CornerGuard()
        {
            screens = Array.ConvertAll(Screen.AllScreens, x => x.Bounds);
            Native.POINT c;
            vp = Native.GetPhysicalCursorPos(out c) ? new Point(c.X, c.Y) : Cursor.Position;
            proc = OnHook;
            hook = Native.SetWindowsHookEx(14 /*WH_MOUSE_LL*/, proc, Native.GetModuleHandle(null), 0);
        }

        IntPtr OnHook(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0 && w.ToInt32() == 0x0200 /*WM_MOUSEMOVE*/ && !fired)
            {
                Native.MSLLHOOKSTRUCT m = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(l, typeof(Native.MSLLHOOKSTRUCT));
                if (m.dwExtraInfo != Native.Marker)
                {
                    Native.POINT c;
                    Point cur = Native.GetPhysicalCursorPos(out c) ? new Point(c.X, c.Y) : vp;
                    vp = Track(vp, cur, new Point(m.pt.X, m.pt.Y), screens);
                    if (InCorner(vp, screens)) { fired = true; if (Hit != null) Hit(); }
                }
            }
            return Native.CallNextHookEx(hook, code, w, l);
        }

        // The virtual pointer moves by however far this mouse move takes the real cursor, and stays on a screen.
        public static Point Track(Point vp, Point cursor, Point target, Rectangle[] screens)
        {
            Point n = new Point(vp.X + target.X - cursor.X, vp.Y + target.Y - cursor.Y);
            foreach (Rectangle r in screens) if (r.Contains(n)) return n;
            Point best = n; long bestD = long.MaxValue;
            foreach (Rectangle r in screens)
            {
                Point q = new Point(Math.Max(r.Left, Math.Min(r.Right - 1, n.X)), Math.Max(r.Top, Math.Min(r.Bottom - 1, n.Y)));
                long d = (long)(q.X - n.X) * (q.X - n.X) + (long)(q.Y - n.Y) * (q.Y - n.Y);
                if (d < bestD) { bestD = d; best = q; }
            }
            return best;
        }

        // True when p sits in a corner of a screen with no other screen beyond either of its two edges.
        public static bool InCorner(Point p, Rectangle[] screens)
        {
            foreach (Rectangle r in screens)
            {
                if (!r.Contains(p)) continue;
                bool left = p.X - r.Left < Zone, right = r.Right - 1 - p.X < Zone;
                bool top = p.Y - r.Top < Zone, bottom = r.Bottom - 1 - p.Y < Zone;
                if (!(left || right) || !(top || bottom)) continue;
                int cx = left ? r.Left : r.Right - 1, cy = top ? r.Top : r.Bottom - 1;
                int dx = left ? -1 : 1, dy = top ? -1 : 1;
                bool blocked = false;
                foreach (Rectangle o in screens)
                    if (o.Contains(cx + dx, p.Y) || o.Contains(p.X, cy + dy)) blocked = true;
                if (!blocked) return true;
            }
            return false;
        }

        public void Dispose()
        {
            if (hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        }
    }

    // ===================================================================== theme
    static class Theme
    {
        public static readonly Color Bg = C(0x313338), Card = C(0x2B2D31), Input = C(0x1E1F22), Title = C(0x1E1F22),
            Accent = C(0x5865F2), AccentHover = C(0x4752C4), AccentDown = C(0x3C45A5),
            Red = C(0xDA373C), RedHover = C(0xA12D2F), RedDown = C(0x8F2629),
            Grey = C(0x4E5058), GreyHover = C(0x6D6F78), GreyDown = C(0x80848E),
            Green = C(0x23A55A), Text = C(0xDBDEE1), Muted = C(0x949BA4), Header = C(0xB5BAC1),
            Hover = C(0x35373C);

        public static float Scale = 1f;
        public static int S(float v) { return (int)Math.Round(v * Scale); }

        public static Font Body, Small, HeaderFont, TitleFont, ButtonFont, BigButtonFont;
        static Theme() { MakeFonts(); }

        // Text is sized in pixels from Scale, like the layout, so the whole window follows the display scale
        // together (and test builds can try other scales). At the real scale this matches point sizes exactly.
        public static void SetScale(float scale) { Scale = scale; MakeFonts(); }
        static Font F(string name, float pt, FontStyle style) { return new Font(name, pt * 96f / 72f * Scale, style, GraphicsUnit.Pixel); }
        static void MakeFonts()
        {
            Body = F("Segoe UI", 9.5f, FontStyle.Regular);
            Small = F("Segoe UI", 8.5f, FontStyle.Regular);
            HeaderFont = F("Segoe UI", 8f, FontStyle.Bold);
            TitleFont = F("Segoe UI Semibold", 9.5f, FontStyle.Regular);
            ButtonFont = F("Segoe UI Semibold", 9.5f, FontStyle.Regular);
            BigButtonFont = F("Segoe UI Semibold", 11f, FontStyle.Regular);
        }

        static Color C(int rgb) { return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }

        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb(255, (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2;
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, RectangleF r, float rad, Color c)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Round(r, rad)) using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
        }

        // TwinTap logo on a 64-unit grid: blurple tile, light pointer behind, white pointer in front.
        static readonly float[] PointerShape = { 0, 0, 0, 32, 8, 24, 14, 36, 19.5f, 33.8f, 13.6f, 22.4f, 25, 21.6f };
        public static void DrawLogo(Graphics g, float x, float y, float size)
        {
            float u = size / 64f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            FillRound(g, new RectangleF(x, y, size, size), 15 * u, Accent);
            DrawPointer(g, x + 14 * u, y + 9 * u, 0.95f * u, Color.FromArgb(255, 0xAE, 0xB5, 0xFA));
            DrawPointer(g, x + 26 * u, y + 19 * u, 0.95f * u, Color.White);
        }
        static void DrawPointer(Graphics g, float x, float y, float s, Color c)
        {
            PointF[] pts = new PointF[PointerShape.Length / 2];
            for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(x + PointerShape[i * 2] * s, y + PointerShape[i * 2 + 1] * s);
            // Dark indigo outline: drawn first and twice as thick, so the fill covers its inner half.
            using (Pen o = new Pen(Color.FromArgb(255, 0x1E, 0x21, 0x60), 3.8f * s))
            {
                o.LineJoin = LineJoin.Round;
                g.DrawPolygon(o, pts);
            }
            using (SolidBrush b = new SolidBrush(c)) g.FillPolygon(b, pts);
        }

        // Colour of whatever a control sits on (cards paint their own fill).
        public static Color SurfaceOf(Control c)
        {
            if (c.Parent is Card) return Card;
            return c.Parent != null ? c.Parent.BackColor : Bg;
        }

        // Keyboard focus ring (only after keyboard use, like Windows' own controls).
        public static void DrawFocus(Graphics g, RectangleF r, float rad)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Round(r, rad)) using (Pen pen = new Pen(Color.White, Math.Max(2f, 2f * Scale))) g.DrawPath(pen, p);
        }

        public static void DrawCentered(Graphics g, string text, Font f, Rectangle r, Color c)
        {
            TextRenderer.DrawText(g, text, f, r, c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }

    // ===================================================================== custom controls
    class Smooth : Control
    {
        public Smooth()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            Font = Theme.Body;
        }
    }

    class Card : Smooth
    {
        public string Header;
        List<KeyValuePair<string, Point>> captions = new List<KeyValuePair<string, Point>>();
        public Card(string header)
        {
            Header = header; BackColor = Theme.Bg;
            SetStyle(ControlStyles.Selectable, false); TabStop = false;
            AccessibleRole = AccessibleRole.Grouping; AccessibleName = header;
        }
        List<KeyValuePair<string, Rectangle>> notes = new List<KeyValuePair<string, Rectangle>>();
        public int AddCaption(string text, int x, int y) { captions.Add(new KeyValuePair<string, Point>(text, new Point(Theme.S(x), Theme.S(y)))); return captions.Count - 1; }
        public void SetCaption(int i, string text) { if (captions[i].Key == text) return; captions[i] = new KeyValuePair<string, Point>(text, captions[i].Value); Invalidate(); }
        // A small wrapped note, e.g. a tip.
        public void AddNote(string text, int x, int y, int w, int h) { notes.Add(new KeyValuePair<string, Rectangle>(text, new Rectangle(Theme.S(x), Theme.S(y), Theme.S(w), Theme.S(h)))); }
        internal IEnumerable<KeyValuePair<string, Point>> Captions { get { return captions; } }
        internal IEnumerable<KeyValuePair<string, Rectangle>> Notes { get { return notes; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.SurfaceOf(this));
            Theme.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), Theme.S(10), Theme.Card);
            if (!string.IsNullOrEmpty(Header))
                TextRenderer.DrawText(g, Header.ToUpperInvariant(), Theme.HeaderFont, new Point(Theme.S(16), Theme.S(12)), Theme.Header);
            foreach (KeyValuePair<string, Point> c in captions)
                TextRenderer.DrawText(g, c.Key, Theme.Small, c.Value, Theme.Muted);
            foreach (KeyValuePair<string, Rectangle> n in notes)
                TextRenderer.DrawText(g, n.Key, Theme.Small, n.Value, Theme.Muted, TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    class RoundButton : Smooth
    {
        public Color Fill, HoverFill, DownFill;
        public Font TextFont = Theme.ButtonFont;
        public float Radius = 6;
        bool hover, down;

        public RoundButton(string text, Color fill, Color hoverFill, Color downFill)
        {
            Text = text; Fill = fill; HoverFill = hoverFill; DownFill = downFill;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.PushButton;
        }
        public void PerformClick() { if (Enabled && Visible) OnClick(EventArgs.Empty); }
        protected override AccessibleObject CreateAccessibilityInstance() { return new Acc(this); }
        class Acc : ControlAccessibleObject
        {
            RoundButton b;
            public Acc(RoundButton b) : base(b) { this.b = b; }
            public override string Name { get { return b.AccessibleName ?? b.Text; } set { } }
            public override AccessibleRole Role { get { return AccessibleRole.PushButton; } }
            public override string DefaultAction { get { return "Press"; } }
            public override void DoDefaultAction() { b.PerformClick(); }
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { PerformClick(); e.Handled = e.SuppressKeyPress = true; return; }
            base.OnKeyDown(e);
        }
        protected override bool IsInputKey(Keys k) { return k == Keys.Enter || base.IsInputKey(k); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Color surface = Theme.SurfaceOf(this);
            g.Clear(surface);
            Color c = !Enabled ? Theme.Mix(Fill, surface, 0.6f) : down ? DownFill : hover ? HoverFill : Fill;
            Theme.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), Theme.S(Radius), c);
            Color tc = Enabled ? Color.White : Theme.Mix(Color.White, surface, 0.55f);
            Theme.DrawCentered(g, Text, TextFont, ClientRectangle, tc);
            if (Focused && ShowFocusCues) Theme.DrawFocus(g, new RectangleF(1, 1, Width - 3, Height - 3), Theme.S(Radius));
        }
    }

    class Segmented : Smooth
    {
        string[] items;
        int sel, hover = -1;
        public event EventHandler SelectedChanged;

        public Segmented(params string[] items) { this.items = items; Cursor = Cursors.Hand; AccessibleRole = AccessibleRole.List; }
        public string SelectedText { get { return items[sel]; } }
        internal string[] Items { get { return items; } }
        internal Rectangle ItemRect(int i) { return SegRect(i); }
        protected override AccessibleObject CreateAccessibilityInstance() { return new Acc(this); }
        class Acc : ControlAccessibleObject
        {
            Segmented s;
            public Acc(Segmented s) : base(s) { this.s = s; }
            public override AccessibleRole Role { get { return AccessibleRole.List; } }
            public override string Value { get { return s.SelectedText; } set { int i = Array.IndexOf(s.items, value); if (i >= 0 && s.Enabled) s.SelectedIndex = i; } }
            public override string Description { get { return "Options: " + string.Join(", ", s.items) + ". Use the arrow keys to choose."; } }
        }
        protected override bool IsInputKey(Keys k)
        {
            Keys key = k & Keys.KeyCode;
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || base.IsInputKey(k);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            int n = -1;
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Up) n = Math.Max(0, sel - 1);
            else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Down) n = Math.Min(items.Length - 1, sel + 1);
            else if (e.KeyCode == Keys.Home) n = 0;
            else if (e.KeyCode == Keys.End) n = items.Length - 1;
            if (n >= 0) { if (Enabled) SelectedIndex = n; e.Handled = true; return; }
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        public int SelectedIndex
        {
            get { return sel; }
            set
            {
                if (sel == value) return;
                sel = value; Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
                if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty);
            }
        }

        Rectangle SegRect(int i)
        {
            int pad = Theme.S(3);
            float w = (Width - pad * 2) / (float)items.Length;
            return new Rectangle(pad + (int)(w * i), pad, (int)w, Height - pad * 2);
        }
        int HitTest(Point p)
        {
            for (int i = 0; i < items.Length; i++) if (SegRect(i).Contains(p)) return i;
            return -1;
        }
        protected override void OnMouseMove(MouseEventArgs e) { int h = HitTest(e.Location); if (h != hover) { hover = h; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { int h = HitTest(e.Location); if (e.Button == MouseButtons.Left && h >= 0) SelectedIndex = h; base.OnMouseDown(e); }
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.SurfaceOf(this));
            Theme.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), Theme.S(8), Theme.Input);
            for (int i = 0; i < items.Length; i++)
            {
                Rectangle r = SegRect(i);
                Color tc;
                if (i == sel)
                {
                    Theme.FillRound(g, new RectangleF(r.X, r.Y, r.Width - 1, r.Height - 1), Theme.S(6),
                        Enabled ? Theme.Accent : Theme.Mix(Theme.Accent, Theme.Input, 0.6f));
                    tc = Enabled ? Color.White : Theme.Mix(Color.White, Theme.Input, 0.5f);
                }
                else
                {
                    if (Enabled && i == hover)
                        Theme.FillRound(g, new RectangleF(r.X, r.Y, r.Width - 1, r.Height - 1), Theme.S(6), Theme.Hover);
                    tc = !Enabled ? Theme.Mix(Theme.Muted, Theme.Input, 0.5f) : i == hover ? Theme.Text : Theme.Muted;
                }
                Theme.DrawCentered(g, items[i], Theme.ButtonFont, r, tc);
            }
            if (Focused && ShowFocusCues) Theme.DrawFocus(g, new RectangleF(1, 1, Width - 3, Height - 3), Theme.S(8));
        }
    }

    class NumInput : Smooth
    {
        TextBox tb;
        long min, max, val;
        bool locked, focused;
        public string Prefix;

        public NumInput(long min, long max, long value, string prefix)
        {
            this.min = min; this.max = max; val = value; Prefix = prefix;
            Cursor = Cursors.IBeam;
            tb = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Body, Text = value.ToString() };
            SetStyle(ControlStyles.Selectable, false); // Tab goes straight to the text box inside
            tb.KeyPress += (s, e) =>
            {
                if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar) && !(e.KeyChar == '-' && this.min < 0)) e.Handled = true;
            };
            tb.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Up) { Step(1); e.Handled = e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Down) { Step(-1); e.Handled = e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Enter) { Commit(); e.Handled = e.SuppressKeyPress = true; }
            };
            tb.MouseWheel += (s, e) => Step(e.Delta > 0 ? 1 : -1);
            tb.GotFocus += (s, e) => { focused = true; Invalidate(); };
            tb.LostFocus += (s, e) => { focused = false; Commit(); Invalidate(); };
            Controls.Add(tb);
        }

        // Screen readers read the inner text box, so it carries the caption ("Milliseconds", "X", ...).
        public void SetName(string name) { AccessibleName = name; tb.AccessibleName = name; }
        internal TextBox Box { get { return tb; } }

        public bool Locked
        {
            get { return locked; }
            set { locked = value; tb.ReadOnly = value; tb.ForeColor = value ? Theme.Mix(Theme.Text, Theme.Input, 0.55f) : Theme.Text; Invalidate(); }
        }

        public long Value
        {
            get { Commit(); return val; }
            set { val = Math.Max(min, Math.Min(max, value)); tb.Text = val.ToString(); }
        }

        void Commit()
        {
            long v;
            if (long.TryParse(tb.Text, out v)) val = Math.Max(min, Math.Min(max, v));
            if (tb.Text != val.ToString()) tb.Text = val.ToString();
        }

        void Step(int d)
        {
            if (locked) return;
            Commit();
            Value = val + d;
            tb.SelectionStart = tb.Text.Length;
        }

        int PrefixWidth()
        {
            if (string.IsNullOrEmpty(Prefix)) return 0;
            return TextRenderer.MeasureText(Prefix, Theme.ButtonFont).Width + Theme.S(2);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (tb == null) return;
            int x = Theme.S(10) + PrefixWidth();
            tb.SetBounds(x, (Height - tb.Height) / 2, Math.Max(10, Width - x - Theme.S(8)), tb.Height);
        }
        protected override void OnMouseDown(MouseEventArgs e) { tb.Focus(); tb.SelectAll(); base.OnMouseDown(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.SurfaceOf(this));
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
            Theme.FillRound(g, r, Theme.S(6), Theme.Input);
            if (focused && !locked)
                using (GraphicsPath p = Theme.Round(r, Theme.S(6))) using (Pen pen = new Pen(Theme.Accent, Math.Max(1f, Theme.Scale)))
                    g.DrawPath(pen, p);
            if (!string.IsNullOrEmpty(Prefix))
                TextRenderer.DrawText(g, Prefix, Theme.ButtonFont, new Rectangle(Theme.S(10), 0, PrefixWidth(), Height), Theme.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    class StatusPill : Smooth
    {
        public Color Dot = Theme.Muted;
        public StatusPill() { SetStyle(ControlStyles.Selectable, false); TabStop = false; AccessibleRole = AccessibleRole.StatusBar; }
        public void Set(string text, Color dot) { Text = text; Dot = dot; Invalidate(); AccessibilityNotifyClients(AccessibleEvents.NameChange, -1); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.SurfaceOf(this));
            Theme.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), Height / 2f - 1, Theme.Input);
            int d = Theme.S(9);
            using (SolidBrush b = new SolidBrush(Dot)) g.FillEllipse(b, Theme.S(12), (Height - d) / 2f, d, d);
            int x = Theme.S(12) + d + Theme.S(8);
            TextRenderer.DrawText(g, Text, Theme.ButtonFont, new Rectangle(x, 0, Width - x - Theme.S(10), Height), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }

    class TitleBar : Smooth
    {
        Form form;
        int hover; // 0 none, 1 minimise, 2 close, 3 update badge, 4 version
        string badge;
        public string VersionText = "v" + AppInfo.Version;
        public event EventHandler BadgeClick, VersionClick;
        int focusPart = 4; // which part the keyboard is on: 4 version, 3 update badge, 1 minimise, 2 close
        public TitleBar(Form f)
        {
            form = f; BackColor = Theme.Title; Text = f.Text;
            AccessibleRole = AccessibleRole.TitleBar;
        }
        int[] Parts { get { return string.IsNullOrEmpty(badge) ? new[] { 4, 1, 2 } : new[] { 4, 3, 1, 2 }; } }
        string PartName(int p)
        {
            switch (p) { case 4: return VersionText + ", check for updates"; case 3: return badge; case 1: return "Minimise"; default: return "Close"; }
        }
        protected override AccessibleObject CreateAccessibilityInstance() { return new Acc(this); }
        class Acc : ControlAccessibleObject
        {
            TitleBar t;
            public Acc(TitleBar t) : base(t) { this.t = t; }
            public override string Name { get { return t.Focused ? t.PartName(t.focusPart) : t.Text + (string.IsNullOrEmpty(t.badge) ? "" : ", " + t.badge); } set { } }
            public override AccessibleRole Role { get { return t.Focused ? AccessibleRole.PushButton : AccessibleRole.TitleBar; } }
            public override string Description { get { return "Left and right arrows: version, update, minimise, close. Enter to press."; } }
            public override void DoDefaultAction() { t.Activate(t.focusPart); }
        }
        protected override bool IsInputKey(Keys k) { Keys key = k & Keys.KeyCode; return key == Keys.Left || key == Keys.Right || key == Keys.Enter || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            int[] parts = Parts; int i = Math.Max(0, Array.IndexOf(parts, focusPart));
            if (e.KeyCode == Keys.Right) { focusPart = parts[(i + 1) % parts.Length]; Changed(); e.Handled = true; return; }
            if (e.KeyCode == Keys.Left) { focusPart = parts[(i + parts.Length - 1) % parts.Length]; Changed(); e.Handled = true; return; }
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { Activate(focusPart); e.Handled = e.SuppressKeyPress = true; return; }
            base.OnKeyDown(e);
        }
        void Changed() { Invalidate(); AccessibilityNotifyClients(AccessibleEvents.NameChange, -1); }
        protected override void OnGotFocus(EventArgs e) { if (Array.IndexOf(Parts, focusPart) < 0) focusPart = 4; Changed(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        void Activate(int part)
        {
            if (part == 2) form.Close();
            else if (part == 1) { hover = 0; form.WindowState = FormWindowState.Minimized; }
            else if (part == 3 && BadgeClick != null) BadgeClick(this, EventArgs.Empty);
            else if (part == 4 && VersionClick != null) VersionClick(this, EventArgs.Empty);
        }
        Rectangle PartRect(int p) { return p == 4 ? VersionRect : p == 3 ? BadgeRect : p == 1 ? MinRect : CloseRect; }

        // Text shown in the blurple pill (e.g. "Update to v1.1.0"); null hides it.
        public string Badge
        {
            get { return badge; }
            set
            {
                if (badge == value) return;
                badge = value; if (focusPart == 3 && string.IsNullOrEmpty(value)) focusPart = 4;
                Invalidate(); AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
            }
        }

        Rectangle MinRect { get { return new Rectangle(Width - Theme.S(92), 0, Theme.S(46), Height); } }
        Rectangle CloseRect { get { return new Rectangle(Width - Theme.S(46), 0, Theme.S(46), Height); } }
        int LogoRight { get { return Theme.S(12) + Theme.S(18) + Theme.S(8); } }
        Rectangle VersionRect
        {
            get
            {
                int x = LogoRight + TextRenderer.MeasureText(Text, Theme.TitleFont).Width + Theme.S(4);
                int w = TextRenderer.MeasureText(VersionText, Theme.Small).Width + Theme.S(8);
                return new Rectangle(x, 0, w, Height);
            }
        }
        Rectangle BadgeRect
        {
            get
            {
                if (string.IsNullOrEmpty(badge)) return Rectangle.Empty;
                int w = TextRenderer.MeasureText(badge, Theme.HeaderFont).Width + Theme.S(20), h = Theme.S(22);
                return new Rectangle(MinRect.X - Theme.S(8) - w, (Height - h) / 2, w, h);
            }
        }
        int HitTest(Point p)
        {
            if (CloseRect.Contains(p)) return 2;
            if (MinRect.Contains(p)) return 1;
            if (BadgeRect.Contains(p)) return 3;
            if (VersionRect.Contains(p)) return 4;
            return 0;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = HitTest(e.Location);
            if (h != hover) { hover = h; Cursor = h >= 3 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { hover = 0; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && HitTest(e.Location) == 0)
            {
                // (dragging the window)
                Native.ReleaseCapture();
                Native.SendMessage(form.Handle, 0xA1 /*WM_NCLBUTTONDOWN*/, (IntPtr)2 /*HTCAPTION*/, IntPtr.Zero);
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int h = HitTest(e.Location);
                if (h != 0) Activate(h);
            }
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Title);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // Logo: blurple rounded square with two pointers (same drawing as app.ico)
            int ls = Theme.S(18), lx = Theme.S(12), ly = (Height - ls) / 2;
            Theme.DrawLogo(g, lx, ly, ls);

            TextRenderer.DrawText(g, Text, Theme.TitleFont, new Rectangle(lx + ls + Theme.S(8), 0, Theme.S(200), Height), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            Rectangle vr = VersionRect;
            TextRenderer.DrawText(g, VersionText, Theme.Small, vr, hover == 4 ? Theme.Text : Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            if (!string.IsNullOrEmpty(badge))
            {
                Rectangle br = BadgeRect;
                Theme.FillRound(g, new RectangleF(br.X, br.Y, br.Width - 1, br.Height - 1), br.Height / 2f - 1, hover == 3 ? Theme.AccentHover : Theme.Accent);
                Theme.DrawCentered(g, badge, Theme.HeaderFont, br, Color.White);
            }

            // Window buttons
            if (hover == 1) using (SolidBrush b = new SolidBrush(Theme.Hover)) g.FillRectangle(b, MinRect);
            if (hover == 2) using (SolidBrush b = new SolidBrush(Theme.Red)) g.FillRectangle(b, CloseRect);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = Theme.S(5);
            using (Pen p = new Pen(hover == 1 ? Color.White : Theme.Muted, Math.Max(1f, Theme.Scale)))
            {
                Rectangle m = MinRect; float cx = m.X + m.Width / 2f, cy = m.Height / 2f;
                g.DrawLine(p, cx - s, cy, cx + s, cy);
            }
            using (Pen p = new Pen(hover == 2 ? Color.White : Theme.Muted, Math.Max(1f, Theme.Scale)))
            {
                Rectangle c = CloseRect; float cx = c.X + c.Width / 2f, cy = c.Height / 2f;
                g.DrawLine(p, cx - s, cy - s, cx + s, cy + s);
                g.DrawLine(p, cx - s, cy + s, cx + s, cy - s);
            }
            if (Focused && ShowFocusCues)
            {
                Rectangle fr = PartRect(focusPart); fr.Inflate(-Theme.S(2), -Theme.S(4));
                Theme.DrawFocus(g, fr, Theme.S(4));
            }
        }
    }

    // ===================================================================== pick overlay
    class PickOverlay : Form
    {
        Point picked;
        public Point Picked { get { return picked; } }
        public PickOverlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = SystemInformation.VirtualScreen;
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = Color.Black;
            Opacity = 0.45;
            Cursor = Cursors.Cross;
            KeyPreview = true;
            DoubleBuffered = true;
            MouseDown += delegate { picked = Control.MousePosition; DialogResult = DialogResult.OK; };
            KeyDown += delegate (object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel; };
            MouseMove += delegate (object s, MouseEventArgs e) { InvalidateAround(last); last = e.Location; InvalidateAround(last); };
            AccessibleName = "Click to set position. Escape cancels.";
        }

        // The overlay covers every screen, so repainting all of it on each mouse move was costly on big
        // or several monitors. Only the crosshair lines and the label box near the pointer change.
        Point last = new Point(-10000, -10000);
        void InvalidateAround(Point c)
        {
            if (c.X < -1000) return;
            int w = Theme.S(2) + 1;
            Invalidate(new Rectangle(0, c.Y - w, ClientSize.Width, w * 2 + 1));
            Invalidate(new Rectangle(c.X - w, 0, w * 2 + 1, ClientSize.Height));
            Rectangle lr = LabelRect(c, PointToScreen(c)); lr.Inflate(2, 2);
            Invalidate(lr);
        }
        static string Line2(Point p) { return "X " + p.X + "   Y " + p.Y + "   ·   Esc to cancel"; }
        Rectangle LabelRect(Point c, Point screen)
        {
            Size s1 = TextRenderer.MeasureText("Click to set position", Theme.BigButtonFont);
            // Measured with wide digits so the box never ends up narrower than the text drawn later.
            Size s2 = TextRenderer.MeasureText(Line2(new Point(-88888, -88888)), Theme.Body);
            int pad = Theme.S(14), w = Math.Max(s1.Width, s2.Width) + pad * 2, h = s1.Height + s2.Height + pad * 2;
            int x = c.X + Theme.S(18), y = c.Y + Theme.S(18);
            if (x + w > ClientSize.Width) x = c.X - w - Theme.S(18);
            if (y + h > ClientSize.Height) y = c.Y - h - Theme.S(18);
            return new Rectangle(x, y, w, h);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Point p = Control.MousePosition;
            Point c = PointToClient(p);
            using (Pen pen = new Pen(Theme.Accent, Math.Max(1f, Theme.Scale)))
            {
                g.DrawLine(pen, 0, c.Y, ClientSize.Width, c.Y);
                g.DrawLine(pen, c.X, 0, c.X, ClientSize.Height);
            }
            string line1 = "Click to set position", line2 = Line2(p);
            Size s1 = TextRenderer.MeasureText(line1, Theme.BigButtonFont);
            Rectangle lr = LabelRect(c, p);
            int pad = Theme.S(14), x = lr.X, y = lr.Y;
            Theme.FillRound(g, lr, Theme.S(10), Theme.Card);
            TextRenderer.DrawText(g, line1, Theme.BigButtonFont, new Point(x + pad, y + pad), Color.White);
            TextRenderer.DrawText(g, line2, Theme.Body, new Point(x + pad, y + pad + s1.Height), Theme.Muted);
        }
    }

    // ===================================================================== main window
    class MainForm : Form
    {
        const int HOTKEY_ID = 1;
        const int WM_HOTKEY = 0x0312;

        NumInput inH, inM, inS, inMs, inRand, inCps, inHold, inTimes, inMin, inSec, inX, inY, inDelay;
        Segmented segSpeed, segButton, segType, segRepeat, segPos;
        Card cInterval, cRep;
        int[] capInterval = new int[4];
        int capCps, capTimes, capMin, capSec;
        static readonly string[] IntervalCaps = { "Hours", "Minutes", "Seconds", "Milliseconds" };
        CornerGuard guard;
        bool cornerStop;
        System.Windows.Forms.Timer countdown;
        Stopwatch runClock;
        int runDelayMs;
        RoundButton btnStart, btnStop, btnPick, btnHotkey;
        StatusPill status;
        bool useRegion;

        readonly Clicker clicker = new Clicker();
        long runId = -1;   // the run the window is showing; endings of older runs are ignored
        bool running { get { return runId >= 0; } }
        Keys currentHotkey = Keys.F6;
        bool capturingHotkey;
        TitleBar title;
        UpdateInfo pendingUpdate;   // a newer release that hasn't been downloaded yet (or failed to)
        UpdateInfo readyUpdate;     // downloaded and checked: installs when TwinTap closes
        bool updateBusy, restarting;
        System.Windows.Forms.Timer updateTimer;

        static int S(float v) { return Theme.S(v); }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW
                cp.Style |= 0x20000;        // WS_MINIMIZEBOX (taskbar minimise/restore)
                return cp;
            }
        }

        public MainForm()
        {
            Text = AppInfo.Name;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg;
            Font = Theme.Body;
            KeyPreview = true;
            DoubleBuffered = true;
            ClientSize = new Size(S(480), S(672));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            title = new TitleBar(this);
            Place(this, title, 0, 0, 480, 36);
            title.BadgeClick += delegate { OnBadgeClick(); };
            title.TabIndex = 100; // after the main controls
            clicker.Progress += c => { long id = clicker.CurrentRunId; try { BeginInvoke((MethodInvoker)delegate { if (id == runId) status.Set("Running  ·  " + c.ToString("N0") + " clicks", Theme.Green); }); } catch { } };
            clicker.Stopped += (id, c) => { try { BeginInvoke((MethodInvoker)delegate { OnStopped(id, c); }); } catch { } };
            title.VersionClick += delegate { CheckForUpdates(true); };

            // ---- Speed: an interval, or clicks per second
            cInterval = new Card("Click speed");
            Place(this, cInterval, 12, 48, 456, 100);
            segSpeed = new Segmented("Interval", "Per second") { AccessibleName = "Set speed by" };
            Place(cInterval, segSpeed, 270, 6, 170, 24);
            segSpeed.SelectedChanged += delegate { UpdateModes(); };
            string[] caps = { "Hours", "Minutes", "Seconds", "Milliseconds", "Random ± ms" };
            NumInput[] ins = new NumInput[5];
            long[] maxes = { 99, 59, 59, 999, 100000 };
            long[] defs = { 0, 0, 0, 100, 0 };
            for (int i = 0; i < 5; i++)
            {
                int x = 16 + i * 87;
                int ci = cInterval.AddCaption(caps[i], x, 34);
                if (i < 4) capInterval[i] = ci;
                ins[i] = new NumInput(0, maxes[i], defs[i], null);
                ins[i].SetName(caps[i]);
                Place(cInterval, ins[i], x, 54, 76, 32);
            }
            inH = ins[0]; inM = ins[1]; inS = ins[2]; inMs = ins[3]; inRand = ins[4];
            capCps = cInterval.AddCaption("", 16, 34);
            inCps = new NumInput(1, 1000, 10, null);
            inCps.SetName("Clicks per second");
            Place(cInterval, inCps, 16, 54, 163, 32);

            // ---- Options
            Card cOpt = new Card("Click options");
            Place(this, cOpt, 12, 160, 456, 100);
            cOpt.AddCaption("Mouse button", 16, 34);
            cOpt.AddCaption("Click type", 218, 34);
            cOpt.AddCaption("Hold (ms)", 350, 34);
            segButton = new Segmented("Left", "Right", "Middle") { AccessibleName = "Mouse button" };
            segType = new Segmented("Single", "Double") { AccessibleName = "Click type" };
            inHold = new NumInput(0, 5000, 0, null);
            inHold.SetName("Hold each click, in milliseconds");
            Place(cOpt, segButton, 16, 54, 190, 34);
            Place(cOpt, segType, 218, 54, 120, 34);
            Place(cOpt, inHold, 350, 54, 90, 34);

            // ---- Repeat
            cRep = new Card("Repeat");
            Place(this, cRep, 12, 272, 456, 100);
            cRep.AddCaption("Mode", 16, 34);
            capTimes = cRep.AddCaption("Number of clicks", 322, 34);
            capMin = cRep.AddCaption("", 322, 34);
            capSec = cRep.AddCaption("", 384, 34);
            segRepeat = new Segmented("Until stopped", "Count", "Time") { AccessibleName = "Repeat" };
            inTimes = new NumInput(1, 100000000, 100, null);
            inTimes.SetName("Number of clicks");
            inMin = new NumInput(0, 999, 1, null);
            inMin.SetName("Stop after, minutes");
            inSec = new NumInput(0, 59, 0, null);
            inSec.SetName("Stop after, seconds");
            Place(cRep, segRepeat, 16, 54, 296, 34);
            Place(cRep, inTimes, 322, 54, 118, 34);
            Place(cRep, inMin, 322, 54, 56, 34);
            Place(cRep, inSec, 384, 54, 56, 34);
            segRepeat.SelectedChanged += delegate { UpdateModes(); };

            // ---- Position
            Card cPos = new Card("Cursor position");
            Place(this, cPos, 12, 384, 456, 100);
            cPos.AddCaption("Click at", 16, 34);
            cPos.AddCaption("Fixed spot", 196, 34);
            segPos = new Segmented("Cursor", "Fixed spot") { AccessibleName = "Click at" };
            btnPick = new RoundButton("Pick", Theme.Grey, Theme.GreyHover, Theme.GreyDown) { AccessibleName = "Pick a fixed spot on screen" };
            inX = new NumInput(-100000, 100000, 0, "X");
            inY = new NumInput(-100000, 100000, 0, "Y");
            inX.SetName("Fixed spot X"); inY.SetName("Fixed spot Y");
            Place(cPos, segPos, 16, 54, 170, 34);
            Place(cPos, btnPick, 196, 54, 100, 34);
            Place(cPos, inX, 306, 54, 64, 34);
            Place(cPos, inY, 376, 54, 64, 34);
            btnPick.Click += delegate { PickLocation(); };

            // ---- Start delay and the emergency stop tip
            Card cStart = new Card(null) { AccessibleName = "Start delay" };
            Place(this, cStart, 12, 496, 456, 48);
            cStart.AddCaption("Start delay (sec)", 16, 15);
            inDelay = new NumInput(0, 60, 0, null);
            inDelay.SetName("Start delay in seconds");
            Place(cStart, inDelay, 120, 8, 60, 32);
            cStart.AddNote("Emergency stop: push the mouse into any corner of the screen.", 196, 6, 244, 36);

            // ---- Start / Stop
            btnStart = new RoundButton("", Theme.Accent, Theme.AccentHover, Theme.AccentDown) { TextFont = Theme.BigButtonFont, Radius = 8 };
            btnStop = new RoundButton("", Theme.Red, Theme.RedHover, Theme.RedDown) { TextFont = Theme.BigButtonFont, Radius = 8, Enabled = false };
            Place(this, btnStart, 12, 556, 222, 44);
            Place(this, btnStop, 246, 556, 222, 44);
            btnStart.Click += delegate { StartClicking(); };
            btnStop.Click += delegate { StopClicking(); };

            // ---- Footer
            Card cFoot = new Card(null) { AccessibleName = "Hotkey and status" };
            Place(this, cFoot, 12, 612, 456, 48);
            cFoot.AddCaption("Start / stop hotkey", 16, 15);
            btnHotkey = new RoundButton("F6", Theme.Grey, Theme.GreyHover, Theme.GreyDown) { AccessibleName = "Change start / stop hotkey" };
            status = new StatusPill();
            Place(cFoot, btnHotkey, 136, 8, 90, 32);
            Place(cFoot, status, 236, 8, 204, 32);
            btnHotkey.Click += delegate { BeginHotkeyCapture(); };
            status.Set("Stopped", Theme.Muted);

            UpdateModes();
            UpdateButtonText();
        }

        // Centre on the screen with the mouse, but never with the title bar off the top (tall at 175%+ on small screens).
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(wa.X + Math.Max(0, (wa.Width - Width) / 2), wa.Y + Math.Max(0, (wa.Height - Height) / 2));
        }

        void Place(Control parent, Control c, int x, int y, int w, int h)
        {
            c.SetBounds(S(x), S(y), S(w), S(h));
            parent.Controls.Add(c);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ActiveControl = null;
            // The first check waits a moment, so it never competes with TwinTap opening.
            System.Windows.Forms.Timer first = new System.Windows.Forms.Timer { Interval = Updater.FirstCheckMs };
            first.Tick += delegate { first.Stop(); first.Dispose(); CheckForUpdates(false); };
            first.Start();
            // Long-running copies look again every few hours.
            updateTimer = new System.Windows.Forms.Timer { Interval = Updater.CheckEveryMs };
            updateTimer.Tick += delegate { if (readyUpdate == null) CheckForUpdates(false); };
            updateTimer.Start();
        }

        // ---------------------------------------------------------- updates
        // Updates install themselves: a newer release is downloaded and checked in the background without
        // asking, then swapped in when TwinTap closes. Restarting on its own would throw away whatever was
        // set up (TwinTap keeps no settings), so it never does; the "Restart to update" pill is there for
        // anyone who wants the new version straight away.
        void CheckForUpdates(bool manual)
        {
            if (updateBusy) return;
            if (!Updater.Enabled)
            {
                if (manual) MessageBox.Show(this, "You're on v" + AppInfo.Version + ".\n\nUpdate checks aren't set up in this build yet.", AppInfo.Name);
                return;
            }
            if (manual && readyUpdate != null) { RestartToUpdate(); return; }
            updateBusy = true;
            if (manual) title.VersionText = "checking…";
            title.Invalidate();
            Thread t = new Thread(delegate ()
            {
                UpdateInfo info = null; string err = null;
                try { info = Updater.Check(); } catch (Exception ex) { err = ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        updateBusy = false;
                        title.VersionText = "v" + AppInfo.Version;
                        title.Invalidate();
                        if (info != null) DownloadUpdate(info, manual);
                        else if (manual)
                            MessageBox.Show(this, err != null ? "Couldn't check for updates:\n" + err : "You're on the latest version (v" + AppInfo.Version + ").", AppInfo.Name);
                    });
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        // Quiet unless asked for: a failed background download leaves an "Update to vX" pill, and clicking
        // that tries again and explains what went wrong.
        void DownloadUpdate(UpdateInfo info, bool manual)
        {
            if (updateBusy || readyUpdate != null) return;
            pendingUpdate = info;
            updateBusy = true;
            if (manual) title.Badge = "Downloading…";
            Updater.Download(info, this,
                p => { if (manual) title.Badge = "Downloading " + p + "%"; },
                err =>
                {
                    updateBusy = false;
                    if (err == null)
                    {
                        readyUpdate = info; pendingUpdate = null;
                        title.Badge = "Restart to update";
                        return;
                    }
                    title.Badge = "Update to v" + info.Version;
                    if (manual) MessageBox.Show(this, "The update failed:\n" + err, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                });
        }

        void OnBadgeClick()
        {
            if (readyUpdate != null) RestartToUpdate();
            else if (pendingUpdate != null) DownloadUpdate(pendingUpdate, true);
        }

        void RestartToUpdate()
        {
            if (readyUpdate == null) return;
            StopClicking();
            string err = Updater.InstallAndRestart(readyUpdate.Sha);
            if (err == null) { restarting = true; Close(); return; }
            readyUpdate = null; pendingUpdate = null;
            title.Badge = null;
            MessageBox.Show(this, "The update failed:\n" + err, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Windows 11: native rounded corners + dark border. Fallback (Win10): clip to a rounded region.
            int pref = 2; // DWMWCP_ROUND
#if DRYRUN || UPDATE_TEST
            // Test builds can draw the Windows 10 way (no native rounded corners) to check that path.
            if (Environment.GetEnvironmentVariable("AC_TEST_WIN10") == "1") { useRegion = true; ApplyRegion(); RegisterCurrentHotkey(true); return; }
#endif
            useRegion = Native.DwmSetWindowAttribute(Handle, 33, ref pref, 4) != 0;
            int border = 0x00221F1E; // COLORREF (BGR) of #1E1F22
            Native.DwmSetWindowAttribute(Handle, 34, ref border, 4);
            int dark = 1;
            Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
            ApplyRegion();
            RegisterCurrentHotkey(true);
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); ApplyRegion(); }
        void ApplyRegion()
        {
            if (!useRegion || Width == 0) return;
            Region old = Region;
            using (GraphicsPath p = Theme.Round(new RectangleF(0, 0, Width, Height), S(10))) Region = new Region(p);
            if (old != null) old.Dispose();
        }

        // ---------------------------------------------------------- hotkey
        internal static string KeyName(Keys k)
        {
            string s = k.ToString();
            if (s.Length == 2 && s[0] == 'D' && char.IsDigit(s[1])) return s.Substring(1);
            if (s.StartsWith("NumPad")) return "Num " + s.Substring(6);
            return s;
        }
        void UpdateButtonText()
        {
            btnStart.Text = "Start  (" + KeyName(currentHotkey) + ")";
            btnStop.Text = "Stop  (" + KeyName(currentHotkey) + ")";
            if (!capturingHotkey) btnHotkey.Text = KeyName(currentHotkey);
        }
        bool RegisterCurrentHotkey(bool warn)
        {
            bool ok = Native.RegisterHotKey(Handle, HOTKEY_ID, 0x4000 /*MOD_NOREPEAT*/, (uint)currentHotkey);
            if (!ok && warn) MessageBox.Show(this, "Couldn't use " + KeyName(currentHotkey) + " as the hotkey: another program may be using it. Click the hotkey button to choose a different key.", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return ok;
        }
        void BeginHotkeyCapture()
        {
            if (running) return;
            if (capturingHotkey) { EndHotkeyCapture(currentHotkey); return; }
            capturingHotkey = true;
            Native.UnregisterHotKey(Handle, HOTKEY_ID);
            btnHotkey.Text = "Press a key";
            btnHotkey.Fill = Theme.Accent; btnHotkey.HoverFill = Theme.AccentHover; btnHotkey.DownFill = Theme.AccentDown;
            btnHotkey.Invalidate();
            ActiveControl = null;
        }
        void EndHotkeyCapture(Keys key)
        {
            capturingHotkey = false;
            Keys old = currentHotkey;
            currentHotkey = key;
            if (!RegisterCurrentHotkey(false))
            {
                MessageBox.Show(this, "Couldn't use " + KeyName(key) + " as the hotkey: another program may be using it.", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                currentHotkey = old;
                RegisterCurrentHotkey(true);
            }
            btnHotkey.Fill = Theme.Grey; btnHotkey.HoverFill = Theme.GreyHover; btnHotkey.DownFill = Theme.GreyDown;
            UpdateButtonText();
            btnHotkey.Invalidate();
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (capturingHotkey)
            {
                Keys k = e.KeyCode;
                e.Handled = e.SuppressKeyPress = true;
                if (k == Keys.ShiftKey || k == Keys.ControlKey || k == Keys.Menu || k == Keys.LWin || k == Keys.RWin) return;
                EndHotkeyCapture(k == Keys.Escape ? currentHotkey : k);
                return;
            }
            base.OnKeyDown(e);
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Let the capture see keys like Tab/arrows/Enter before dialog navigation eats them.
            if (capturingHotkey && (msg.Msg == 0x100 || msg.Msg == 0x104))
            {
                OnKeyDown(new KeyEventArgs(keyData));
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
            {
                if (running) StopClicking(); else StartClicking();
                return;
            }
            base.WndProc(ref m);
        }

        // ---------------------------------------------------------- position picking
        void PickLocation()
        {
            Hide();
            Thread.Sleep(150);
            using (PickOverlay o = new PickOverlay())
            {
                if (o.ShowDialog() == DialogResult.OK)
                {
                    Point p = o.Picked;
                    inX.Value = p.X;
                    inY.Value = p.Y;
                    segPos.SelectedIndex = 1;
                }
            }
            Show();
            Activate();
        }

        // ---------------------------------------------------------- clicking
        // Shows the boxes for the chosen speed and repeat modes.
        void UpdateModes()
        {
            bool perSec = segSpeed.SelectedIndex == 1;
            foreach (NumInput n in new[] { inH, inM, inS, inMs }) n.Visible = !perSec;
            for (int i = 0; i < 4; i++) cInterval.SetCaption(capInterval[i], perSec ? "" : IntervalCaps[i]);
            inCps.Visible = perSec;
            cInterval.SetCaption(capCps, perSec ? "Clicks per second" : "");

            bool timed = segRepeat.SelectedIndex == 2;
            inTimes.Visible = !timed;
            inMin.Visible = inSec.Visible = timed;
            cRep.SetCaption(capTimes, timed ? "" : "Number of clicks");
            cRep.SetCaption(capMin, timed ? "Minutes" : "");
            cRep.SetCaption(capSec, timed ? "Seconds" : "");
            inTimes.Locked = running || segRepeat.SelectedIndex == 0;
        }

        void SetInputsEnabled(bool en)
        {
            foreach (Segmented s in new[] { segSpeed, segButton, segType, segRepeat, segPos }) s.Enabled = en;
            foreach (NumInput n in new[] { inH, inM, inS, inMs, inRand, inCps, inHold, inMin, inSec, inX, inY, inDelay }) n.Locked = !en;
            btnPick.Enabled = btnHotkey.Enabled = btnStart.Enabled = en;
            btnStop.Enabled = !en;
            UpdateModes();
        }

        ClickSettings ReadSettings()
        {
            ClickSettings s = new ClickSettings();
            if (segSpeed.SelectedIndex == 1) s.Interval = 1000.0 / Math.Max(1, inCps.Value);
            else s.Interval = Math.Max(1, inH.Value * 3600000L + inM.Value * 60000L + inS.Value * 1000L + inMs.Value);
            s.HoldMs = (int)inHold.Value;
            s.Random = (int)inRand.Value;
            switch (segButton.SelectedIndex)
            {
                case 1: s.Down = Native.RIGHTDOWN; s.Up = Native.RIGHTUP; break;
                case 2: s.Down = Native.MIDDLEDOWN; s.Up = Native.MIDDLEUP; break;
                default: s.Down = Native.LEFTDOWN; s.Up = Native.LEFTUP; break;
            }
            s.Double = segType.SelectedIndex == 1;
            s.MaxClicks = segRepeat.SelectedIndex == 1 ? inTimes.Value : -1;
            s.MaxMs = segRepeat.SelectedIndex == 2 ? Math.Max(1000, (inMin.Value * 60 + inSec.Value) * 1000) : -1;   // at least 1 second
            s.StartDelayMs = (int)inDelay.Value * 1000;
            s.FixedPos = segPos.SelectedIndex == 1;
            s.X = (int)inX.Value; s.Y = (int)inY.Value;
            return s;
        }

        void StartClicking()
        {
            if (running || capturingHotkey || clicker.Running) return;
            ClickSettings s = ReadSettings();
            long id = clicker.Start(s);
            if (id < 0) return;
            runId = id;
            ActiveControl = null;
            SetInputsEnabled(false);
            cornerStop = false;
            guard = new CornerGuard();
            guard.Hit += delegate { try { BeginInvoke((MethodInvoker)delegate { if (running) { cornerStop = true; StopClicking(); } }); } catch { } };
            runDelayMs = s.StartDelayMs; runClock = Stopwatch.StartNew();
            if (runDelayMs > 0)
            {
                ShowCountdown();
                countdown = new System.Windows.Forms.Timer { Interval = 100 };
                countdown.Tick += delegate { ShowCountdown(); };
                countdown.Start();
            }
            else status.Set("Running", Theme.Green);
        }

        void ShowCountdown()
        {
            if (!running || countdown == null && runDelayMs <= 0) return;
            long left = runDelayMs - runClock.ElapsedMilliseconds;
            if (left > 0) status.Set("Starting in " + (left + 999) / 1000 + "…", Theme.Accent);
            else { EndCountdown(); if (clicker.Count == 0) status.Set("Running", Theme.Green); }
        }
        void EndCountdown() { if (countdown != null) { countdown.Stop(); countdown.Dispose(); countdown = null; } }

        void StopClicking() { clicker.Stop(); }

        void OnStopped(long id, long count)
        {
            if (id != runId) return; // an older run finishing after a newer one started
            runId = -1;
            EndCountdown();
            if (guard != null) { guard.Dispose(); guard = null; }
            SetInputsEnabled(true);
            status.Set((cornerStop ? "Corner stop" : "Stopped") + "  ·  " + count.ToString("N0") + " clicks", Theme.Muted);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            StopClicking();
            if (guard != null) { guard.Dispose(); guard = null; }
            Native.UnregisterHotKey(Handle, HOTKEY_ID);
            if (updateTimer != null) updateTimer.Stop();
            // A downloaded update goes in now, quietly, so the next start is the new version.
            if (readyUpdate != null && !restarting) Updater.Install(readyUpdate.Sha);
            base.OnFormClosing(e);
        }
    }
}
