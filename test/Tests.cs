// Unit tests for TwinTap: the updater, the click engine and the inputs. Nothing here touches the real
// mouse or the internet: clicks go to a counter and "GitHub" is a little web server on this PC.
// Run: .\test\run-unit.ps1   (compiles this file together with TwinTap.cs and runs it)
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace AutoClicker
{
    static class Tests
    {
        static int passed, failed;
        static void Check(string name, bool ok, string detail = null)
        {
            if (ok) passed++; else failed++;
            Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name + (detail != null ? "  (" + detail + ")" : ""));
        }

        static int Main()
        {
            Version();
            KeyNames();
            Inputs();
            ClickEngine();
            NewIn11();
            EmergencyStop();
            Layout();
            UpdateEtag();
            UpdateCheck();
            UpdateDownload();
            UpdateInstall();
            Console.WriteLine();
            Console.WriteLine(passed + " passed, " + failed + " failed");
            return failed == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------------ versions and key names
        static void Version()
        {
            Check("version: v1.2.3", Updater.ParseVersion("v1.2.3") == new Version(1, 2, 3));
            Check("version: 1.2 is 1.2.0", Updater.ParseVersion("1.2") == new Version(1, 2, 0));
            Check("version: pre-release tag ignored", Updater.ParseVersion("v2.0.0-beta.1") == new Version(2, 0, 0));
            Check("version: build metadata ignored", Updater.ParseVersion("V1.0.1+abc") == new Version(1, 0, 1));
            Check("version: junk is null", Updater.ParseVersion("latest") == null && Updater.ParseVersion("") == null && Updater.ParseVersion(null) == null);
            Check("version: 1.0.10 is newer than 1.0.9", Updater.ParseVersion("1.0.10") > Updater.ParseVersion("1.0.9"));
        }

        static void KeyNames()
        {
            Check("key name: D5 shows as 5", MainForm.KeyName(Keys.D5) == "5");
            Check("key name: NumPad3 shows as Num 3", MainForm.KeyName(Keys.NumPad3) == "Num 3");
            Check("key name: F6", MainForm.KeyName(Keys.F6) == "F6");
        }

        static void Inputs()
        {
            NumInput n = new NumInput(0, 999, 100, null);
            n.Value = 5000; Check("number box: too big is capped", n.Value == 999);
            n.Value = -3; Check("number box: below the minimum is raised", n.Value == 0);
            n.Value = 250; n.Box.Text = "abc"; Check("number box: text that isn't a number keeps the last value", n.Value == 250 && n.Box.Text == "250");
            n.Box.Text = "99999999999999999999"; Check("number box: a huge number doesn't crash", n.Value == 250);
            n.Box.Text = ""; Check("number box: empty keeps the last value", n.Value == 250);
            NumInput xy = new NumInput(-100000, 100000, 0, "X");
            xy.Box.Text = "-1920"; Check("number box: negative screen positions work", xy.Value == -1920);
        }

        // ------------------------------------------------------------------ click engine
        class Probe
        {
            public long Clicks, Presses, Moves, Concurrent, MaxConcurrent, Downs, Ups;
            public readonly List<string> PressLog = new List<string>();
            public int LastX, LastY;
            public readonly List<long> Times = new List<long>();
            public readonly Stopwatch Sw = Stopwatch.StartNew();
            public bool Record;
            public Clicker Make()
            {
                Clicker c = new Clicker();
                c.Throttle = on => { };
                c.MoveTo = (x, y) => { Interlocked.Increment(ref Moves); LastX = x; LastY = y; };
                c.Click = (d, u, dbl) =>
                {
                    long now = Interlocked.Increment(ref Concurrent);
                    long m; while (now > (m = Interlocked.Read(ref MaxConcurrent)) && Interlocked.CompareExchange(ref MaxConcurrent, now, m) != m) { }
                    Interlocked.Increment(ref Clicks);
                    Interlocked.Add(ref Presses, dbl ? 2 : 1);
                    if (Record) lock (Times) Times.Add(Sw.ElapsedTicks);
                    Interlocked.Decrement(ref Concurrent);
                };
                c.Press = f =>
                {
                    bool down = f == Native.LEFTDOWN || f == Native.RIGHTDOWN || f == Native.MIDDLEDOWN;
                    if (down) Interlocked.Increment(ref Downs); else Interlocked.Increment(ref Ups);
                    lock (PressLog) PressLog.Add((down ? "down@" : "up@") + Sw.ElapsedMilliseconds);
                };
                return c;
            }
        }

        static long RunFor(Clicker c, ClickSettings s, int ms, out long stoppedCount)
        {
            long got = -1; ManualResetEvent done = new ManualResetEvent(false);
            Action<long, long> h = (id, n) => { got = n; done.Set(); };
            c.Stopped += h;
            c.Start(s);
            Thread.Sleep(ms);
            Stopwatch sw = Stopwatch.StartNew();
            c.Stop();
            done.WaitOne(5000);
            long stopMs = sw.ElapsedMilliseconds;
            c.Stopped -= h;
            stoppedCount = got;
            return stopMs;
        }

        static void ClickEngine()
        {
            // Exact counts
            Probe p = new Probe(); Clicker c = p.Make();
            ManualResetEvent done = new ManualResetEvent(false); long final = -1;
            c.Stopped += (id, n) => { final = n; done.Set(); };
            Stopwatch sw = Stopwatch.StartNew();
            c.Start(new ClickSettings { Interval = 1, MaxClicks = 500 });
            bool fin = done.WaitOne(10000);
            Check("fixed count: exactly 500 clicks, then stops by itself", fin && final == 500 && p.Clicks == 500 && !c.Running, p.Clicks + " clicks, " + sw.ElapsedMilliseconds + " ms");
            Check("fixed count at 1 ms: takes about half a second", sw.ElapsedMilliseconds >= 450 && sw.ElapsedMilliseconds <= 1000, sw.ElapsedMilliseconds + " ms");

            // Speed accuracy (the schedule is absolute, so it mustn't drift)
            foreach (int[] t in new[] { new[] { 100, 3000 }, new[] { 10, 3000 }, new[] { 1, 2000 } })
            {
                p = new Probe(); c = p.Make(); long n;
                RunFor(c, new ClickSettings { Interval = t[0] }, t[1], out n);
                double expected = t[1] / (double)t[0] + 1; // the first click is at 0 ms
                double err = Math.Abs(p.Clicks - expected) / expected;
                // 1 ms clicks can lose a few to Windows scheduling; slower speeds must be near-exact.
                double allowed = t[0] == 1 ? 0.10 : 0.02;
                Check("speed: every " + t[0] + " ms for " + t[1] / 1000.0 + " s", err <= allowed, p.Clicks + " clicks, expected " + expected + " (" + (err * 100).ToString("0.0") + "% off)");
            }

            // Random variation stays in range and averages out
            p = new Probe { Record = true }; c = p.Make(); long rn;
            RunFor(c, new ClickSettings { Interval = 40, Random = 20 }, 4000, out rn);
            double minGap = double.MaxValue, maxGap = 0, sum = 0; int gaps = 0;
            lock (p.Times)
                for (int i = 1; i < p.Times.Count; i++)
                {
                    double g = (p.Times[i] - p.Times[i - 1]) * 1000.0 / Stopwatch.Frequency;
                    minGap = Math.Min(minGap, g); maxGap = Math.Max(maxGap, g); sum += g; gaps++;
                }
            double avg = sum / Math.Max(1, gaps);
            Check("random ± 20 ms around 40 ms: gaps stay between 20 and 60 ms (+2 ms slack)", minGap >= 18 && maxGap <= 62, "min " + minGap.ToString("0.0") + ", max " + maxGap.ToString("0.0"));
            Check("random ± 20 ms around 40 ms: averages about 40 ms", Math.Abs(avg - 40) <= 3, avg.ToString("0.0") + " ms");

            // Double clicks and fixed spot
            p = new Probe(); c = p.Make(); done = new ManualResetEvent(false);
            c.Stopped += (id, n) => done.Set();
            c.Start(new ClickSettings { Interval = 1, MaxClicks = 50, Double = true, FixedPos = true, X = -1920, Y = 540 });
            done.WaitOne(5000);
            Check("double click: two presses per click", p.Clicks == 50 && p.Presses == 100, p.Presses + " presses");
            Check("fixed spot: moves there before every click", p.Moves == 50 && p.LastX == -1920 && p.LastY == 540, p.Moves + " moves to " + p.LastX + "," + p.LastY);

            // Stop is immediate, even in the middle of a long wait
            p = new Probe(); c = p.Make(); long ln;
            long stopMs = RunFor(c, new ClickSettings { Interval = 3600000 }, 200, out ln);
            Check("stop: ends a 1-hour wait straight away", stopMs <= 100 && !c.Running && ln == 1, stopMs + " ms");

            // The hotkey race: toggling as fast as possible never runs two loops at once, and every run ends exactly once
            p = new Probe(); c = p.Make();
            long started = 0, ended = 0;
            c.Stopped += (id, n) => Interlocked.Increment(ref ended);
            for (int i = 0; i < 3000; i++)
            {
                // Blind spam, like holding the hotkey: starts arrive while the last run is still stopping.
                if (i % 2 == 0) { if (c.Start(new ClickSettings { Interval = 1 }) >= 0) started++; } else c.Stop();
                if (i % 7 == 0) Thread.Sleep(0);
            }
            c.Stop();
            Stopwatch w = Stopwatch.StartNew();
            while ((c.Running || Interlocked.Read(ref ended) < started) && w.ElapsedMilliseconds < 5000) Thread.Sleep(5);
            Check("rapid start/stop x3000: never two click loops at once", p.MaxConcurrent == 1, "max at once " + p.MaxConcurrent);
            Check("rapid start/stop x3000: every run ends exactly once", ended == started && !c.Running, started + " started, " + ended + " ended");

            // Start while the previous run is still finishing is refused, not doubled
            p = new Probe(); c = p.Make();
            ManualResetEvent inClick = new ManualResetEvent(false), release = new ManualResetEvent(false);
            c.Click = (d, u, dbl) => { inClick.Set(); release.WaitOne(); };
            c.Start(new ClickSettings { Interval = 1 });
            inClick.WaitOne(2000);
            c.Stop();
            long second = c.Start(new ClickSettings { Interval = 1 });
            release.Set();
            Check("start while the last run is still stopping: refused", second == -1);
            w = Stopwatch.StartNew(); while (c.Running && w.ElapsedMilliseconds < 2000) Thread.Sleep(5);

            // Power throttling is switched off while clicking and handed back afterwards
            p = new Probe(); c = p.Make(); List<bool> th = new List<bool>(); done = new ManualResetEvent(false);
            c.Throttle = on => { lock (th) th.Add(on); };
            c.Stopped += (id, n) => done.Set();
            c.Start(new ClickSettings { Interval = 1, MaxClicks = 5 });
            done.WaitOne(2000);
            Check("timers: kept accurate while clicking, released after", th.Count == 2 && th[0] && !th[1], string.Join(",", th));

            // StopAll (used by the crash handler) stops every engine
            p = new Probe(); c = p.Make(); c.Start(new ClickSettings { Interval = 5 });
            Thread.Sleep(50); Clicker.StopAll();
            w = Stopwatch.StartNew(); while (c.Running && w.ElapsedMilliseconds < 1000) Thread.Sleep(5);
            Check("crash handler: StopAll stops clicking", !c.Running);
        }

        // ------------------------------------------------------------------ 1.1: clicks per second, hold, time limit, start delay
        static long RunToEnd(Clicker c, ClickSettings s, int timeoutMs, out long count, out long ms)
        {
            long got = -1; ManualResetEvent done = new ManualResetEvent(false);
            Action<long, long> h = (id, n) => { got = n; done.Set(); };
            c.Stopped += h;
            Stopwatch sw = Stopwatch.StartNew();
            c.Start(s);
            bool fin = done.WaitOne(timeoutMs);
            ms = sw.ElapsedMilliseconds;
            c.Stopped -= h;
            count = got;
            return fin ? 1 : 0;
        }

        static void NewIn11()
        {
            long n, ms;
            // Clicks per second: 40/s is 25 ms apart; 3/s is 333.3 ms (not rounded to 333)
            Probe p = new Probe(); Clicker c = p.Make();
            RunFor(c, new ClickSettings { Interval = 1000.0 / 40 }, 2000, out n);
            Check("per second: 40 a second for 2 s", Math.Abs(p.Clicks - 81) <= 2, p.Clicks + " clicks, expected 81");
            p = new Probe(); c = p.Make();
            RunToEnd(c, new ClickSettings { Interval = 1000.0 / 3, MaxClicks = 31 }, 15000, out n, out ms);
            Check("per second: 3 a second keeps exact time (31 clicks in 10 s, not 9.99 s)", n == 31 && ms >= 9990 && ms <= 10100, ms + " ms");

            // Time limit: stops by itself, with the right number of clicks
            p = new Probe(); c = p.Make();
            RunToEnd(c, new ClickSettings { Interval = 100, MaxMs = 2000 }, 5000, out n, out ms);
            Check("time limit: 2 s at 100 ms gives 20 clicks, then stops by itself", n == 20 && p.Clicks == 20 && !c.Running, n + " clicks");
            Check("time limit: stops on time", ms >= 1990 && ms <= 2150, ms + " ms");
            p = new Probe(); c = p.Make();
            RunToEnd(c, new ClickSettings { Interval = 1, MaxMs = 1000, MaxClicks = 10 }, 5000, out n, out ms);
            Check("time limit and count: whichever comes first", n == 10 && ms < 500, n + " clicks in " + ms + " ms");

            // Start delay: nothing happens until it's over, then clicking runs as normal
            p = new Probe(); c = p.Make();
            long firstAt = -1;
            c.Progress += k => { if (firstAt < 0) firstAt = p.Sw.ElapsedMilliseconds; };
            long t0 = p.Sw.ElapsedMilliseconds;
            RunToEnd(c, new ClickSettings { Interval = 10, MaxClicks = 5, StartDelayMs = 1500 }, 5000, out n, out ms);
            Check("start delay: first click after 1.5 s, then the run as set", n == 5 && firstAt - t0 >= 1490 && ms >= 1530 && ms <= 1700, "first click at " + (firstAt - t0) + " ms, done at " + ms + " ms");
            p = new Probe(); c = p.Make();
            long stopMs = RunFor(c, new ClickSettings { Interval = 1, StartDelayMs = 5000 }, 300, out n);
            Check("start delay: stopping during the countdown ends at once with no clicks", n == 0 && p.Clicks == 0 && p.Downs == 0 && stopMs <= 100 && !c.Running, n + " clicks, " + stopMs + " ms");
            p = new Probe(); c = p.Make();
            RunToEnd(c, new ClickSettings { Interval = 100, MaxMs = 1000, StartDelayMs = 1000 }, 5000, out n, out ms);
            Check("start delay: doesn't count towards the time limit", n == 10 && ms >= 1990 && ms <= 2150, n + " clicks in " + ms + " ms");

            // Hold: press, wait, release, every time
            p = new Probe(); c = p.Make();
            RunToEnd(c, new ClickSettings { Interval = 200, HoldMs = 60, MaxClicks = 3 }, 5000, out n, out ms);
            List<long> holds = new List<long>();
            lock (p.PressLog) for (int i = 0; i + 1 < p.PressLog.Count; i += 2)
                    if (p.PressLog[i].StartsWith("down@") && p.PressLog[i + 1].StartsWith("up@"))
                        holds.Add(long.Parse(p.PressLog[i + 1].Substring(3)) - long.Parse(p.PressLog[i].Substring(5)));
            Check("hold: 3 clicks, each held about 60 ms", n == 3 && p.Clicks == 0 && holds.Count == 3 && holds.TrueForAll(h => h >= 58 && h <= 80), string.Join(", ", holds) + " ms");
            Check("hold: still 200 ms from one click to the next", ms >= 450 && ms <= 520, ms + " ms");
            p = new Probe(); c = p.Make();
            RunToEnd(c, new ClickSettings { Interval = 50, HoldMs = 10, MaxClicks = 4, Double = true }, 5000, out n, out ms);
            Check("hold: a double click is two held presses", n == 4 && p.Downs == 8 && p.Ups == 8, p.Downs + " down, " + p.Ups + " up");
            p = new Probe(); c = p.Make();
            stopMs = RunFor(c, new ClickSettings { Interval = 1, HoldMs = 5000 }, 300, out n);
            Check("hold: stopping mid-hold lets go of the button straight away", p.Downs == 1 && p.Ups == 1 && stopMs <= 100 && !c.Running, p.Downs + " down, " + p.Ups + " up, " + stopMs + " ms");
        }

        // ------------------------------------------------------------------ 1.1: emergency stop (corner of the screen)
        static void EmergencyStop()
        {
            Rectangle main = new Rectangle(0, 0, 1920, 1080), right = new Rectangle(1920, 0, 2560, 1440), above = new Rectangle(0, -1080, 1920, 1080);
            Rectangle[] one = { main }, two = { main, right }, stacked = { main, above };
            Check("corner: each corner of a single screen", CornerGuard.InCorner(new Point(0, 0), one) && CornerGuard.InCorner(new Point(1919, 0), one) && CornerGuard.InCorner(new Point(0, 1079), one) && CornerGuard.InCorner(new Point(1919, 1079), one));
            Check("corner: within a few pixels counts, further in doesn't", CornerGuard.InCorner(new Point(2, 2), one) && !CornerGuard.InCorner(new Point(3, 0), one) && !CornerGuard.InCorner(new Point(960, 0), one) && !CornerGuard.InCorner(new Point(0, 540), one));
            Check("corner: where two side-by-side screens meet isn't a corner", !CornerGuard.InCorner(new Point(1919, 0), two) && !CornerGuard.InCorner(new Point(1920, 0), two));
            Check("corner: the outer corners of two screens still are", CornerGuard.InCorner(new Point(0, 0), two) && CornerGuard.InCorner(new Point(4479, 0), two) && CornerGuard.InCorner(new Point(4479, 1439), two));
            Check("corner: the lower-right corner of the smaller screen, beside the taller one, isn't", !CornerGuard.InCorner(new Point(1919, 1079), two) && CornerGuard.InCorner(new Point(0, 1079), two));
            Check("corner: stacked screens, the shared edge isn't a corner", !CornerGuard.InCorner(new Point(0, 0), stacked) && CornerGuard.InCorner(new Point(0, -1080), stacked));
            // Fixed spot at the centre: the cursor keeps going back there, but the user's pushes add up.
            Point spot = new Point(960, 540), vp = spot;
            for (int i = 0; i < 5; i++) vp = CornerGuard.Track(vp, spot, new Point(spot.X - 300, spot.Y - 200), one);
            Check("corner: in fixed-spot mode, pushes add up to the top-left corner", vp == new Point(0, 0) && CornerGuard.InCorner(vp, one), vp.ToString());
            vp = CornerGuard.Track(new Point(100, 100), new Point(500, 500), new Point(520, 490), one);
            Check("corner: a small move moves the virtual pointer by the same amount", vp == new Point(120, 90), vp.ToString());
            vp = CornerGuard.Track(new Point(1900, 500), new Point(1900, 500), new Point(1950, 500), two);
            Check("corner: the pointer crosses onto the next screen", vp == new Point(1950, 500), vp.ToString());
            vp = CornerGuard.Track(new Point(100, 1000), new Point(0, 0), new Point(0, 300), two);
            Check("corner: off the bottom of the shorter screen, it's held on the nearest one", vp == new Point(100, 1079), vp.ToString());
            Check("tagged clicks: TwinTap's own input is marked", Native.Marker != IntPtr.Zero);
        }

        // ------------------------------------------------------------------ 1.1: layout at every display scale
        static void Layout()
        {
            foreach (float scale in new[] { 1f, 1.25f, 1.5f, 1.75f, 2f })
            {
                Theme.SetScale(scale);
                List<string> bad = new List<string>();
                using (MainForm f = new MainForm())
                {
                    Walk(f, bad);
                    // 1080p laptop at 150%: 1032 px of screen above the taskbar
                    if (scale <= 1.5f && f.Height > 1032) bad.Add("window " + f.Height + " px tall");
                }
                Check("layout at " + (scale * 100) + "%: nothing overlaps, spills or gets cut off", bad.Count == 0, bad.Count == 0 ? null : string.Join("; ", bad));
            }
            Theme.SetScale(1f);
        }

        static void Walk(Control parent, List<string> bad)
        {
            List<Control> kids = new List<Control>();
            foreach (Control c in parent.Controls) if (c.Visible || !(parent is Form) && c.Parent != null) kids.Add(c);
            foreach (Control c in parent.Controls)
            {
                string name = c.AccessibleName ?? c.Text ?? c.GetType().Name;
                if (!(c is TextBox) && !parent.ClientRectangle.Contains(c.Bounds)) bad.Add(name + " sticks out of " + (parent.AccessibleName ?? parent.Text));
                RoundButton b = c as RoundButton;
                if (b != null)
                {
                    foreach (string text in new[] { b.Text, "Start  (Num 0)", "Stop  (Num 0)", "Press a key" })
                    {
                        if (b.Width > Theme.S(200) && text == "Press a key") continue;
                        if (b.Width < Theme.S(200) && text.Contains("(")) continue;
                        if (TextRenderer.MeasureText(text, b.TextFont).Width > b.Width - Theme.S(8)) bad.Add("'" + text + "' too wide for its button");
                    }
                }
                Segmented s = c as Segmented;
                if (s != null)
                    for (int i = 0; i < s.Items.Length; i++)
                        if (TextRenderer.MeasureText(s.Items[i], Theme.ButtonFont).Width > s.ItemRect(i).Width - Theme.S(4)) bad.Add("'" + s.Items[i] + "' too wide in " + s.AccessibleName);
                Card card = c as Card;
                if (card != null)
                {
                    List<KeyValuePair<string, Point>> caps = new List<KeyValuePair<string, Point>>(card.Captions);
                    foreach (KeyValuePair<string, Point> a in caps)
                    {
                        if (a.Key == "") continue;
                        int w = TextRenderer.MeasureText(a.Key, Theme.Small).Width;
                        if (a.Value.X + w > card.Width - Theme.S(8)) bad.Add("caption '" + a.Key + "' runs off " + card.AccessibleName);
                        foreach (KeyValuePair<string, Point> o in caps)
                            if (o.Key != "" && o.Value.Y == a.Value.Y && o.Value.X > a.Value.X && a.Value.X + w > o.Value.X - Theme.S(4)) bad.Add("captions '" + a.Key + "' and '" + o.Key + "' touch");
                    }
                    foreach (KeyValuePair<string, Rectangle> nt in card.Notes)
                    {
                        Size need = TextRenderer.MeasureText(nt.Key, Theme.Small, new Size(nt.Value.Width, 1000), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
                        if (need.Height > nt.Value.Height) bad.Add("note '" + nt.Key + "' doesn't fit");
                    }
                }
                Walk(c, bad);
            }
            // visible siblings mustn't overlap
            List<Control> vis = new List<Control>();
            foreach (Control c in parent.Controls) if (!(c is TextBox) && IsShown(c)) vis.Add(c);
            for (int i = 0; i < vis.Count; i++)
                for (int j = i + 1; j < vis.Count; j++)
                    if (vis[i].Bounds.IntersectsWith(vis[j].Bounds)) bad.Add((vis[i].AccessibleName ?? vis[i].Text) + " overlaps " + (vis[j].AccessibleName ?? vis[j].Text));
        }
        // Visible as far as the control itself says (the form isn't shown in tests).
        static bool IsShown(Control c)
        {
            System.Reflection.MethodInfo m = typeof(Control).GetMethod("GetState", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            return (bool)m.Invoke(c, new object[] { 2 /*STATE_VISIBLE*/ });
        }

        // ------------------------------------------------------------------ fake GitHub
        class FakeServer : IDisposable
        {
            HttpListener l = new HttpListener();
            public string Url;
            public Dictionary<string, Func<HttpListenerContext, bool>> Routes = new Dictionary<string, Func<HttpListenerContext, bool>>();
            public FakeServer()
            {
                for (int port = 18700; ; port++)
                {
                    try { l = new HttpListener(); Url = "http://127.0.0.1:" + port + "/"; l.Prefixes.Add(Url); l.Start(); break; }
                    catch (HttpListenerException) { if (port > 18800) throw; }
                }
                Thread t = new Thread(delegate ()
                {
                    while (l.IsListening)
                    {
                        HttpListenerContext ctx;
                        try { ctx = l.GetContext(); } catch { return; }
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            try
                            {
                                Func<HttpListenerContext, bool> h;
                                if (Routes.TryGetValue(ctx.Request.Url.AbsolutePath, out h)) h(ctx);
                                else ctx.Response.StatusCode = 404;
                                ctx.Response.Close();
                            }
                            catch { }
                        });
                    }
                });
                t.IsBackground = true; t.Start();
            }
            public void Text(string path, string body, int status = 200)
            {
                Routes[path] = ctx => { ctx.Response.StatusCode = status; byte[] b = Encoding.UTF8.GetBytes(body); ctx.Response.OutputStream.Write(b, 0, b.Length); return true; };
            }
            public void Bytes(string path, byte[] body)
            {
                Routes[path] = ctx => { ctx.Response.ContentLength64 = body.Length; ctx.Response.OutputStream.Write(body, 0, body.Length); return true; };
            }
            public void Dispose() { try { l.Stop(); l.Close(); } catch { } }
        }

        // ------------------------------------------------------------------ 1.1: "304 Not Modified" when nothing changed
        static void UpdateEtag()
        {
            using (FakeServer f = new FakeServer())
            {
                Environment.SetEnvironmentVariable("AC_TEST_API", f.Url + "latest");
                Updater.ForgetLastCheck();
                string body = Release(f.Url, "v1.5.0"), etag = "\"abc123\"";
                int full = 0, notModified = 0;
                f.Routes["/latest"] = ctx =>
                {
                    if (ctx.Request.Headers["If-None-Match"] == etag) { Interlocked.Increment(ref notModified); ctx.Response.StatusCode = 304; return true; }
                    Interlocked.Increment(ref full);
                    ctx.Response.AddHeader("ETag", etag);
                    byte[] b = Encoding.UTF8.GetBytes(body); ctx.Response.OutputStream.Write(b, 0, b.Length); return true;
                };
                UpdateInfo a = Updater.Check(), b2 = Updater.Check(), c = Updater.Check();
                Check("lighter checks: later checks ask 'anything new?' and get 'not modified'", full == 1 && notModified == 2, full + " full, " + notModified + " not modified");
                Check("lighter checks: 'not modified' still reports the waiting update", a != null && b2 != null && c != null && c.Version == new Version(1, 5, 0));
                etag = "\"changed\""; body = Release(f.Url, "v1.6.0");
                UpdateInfo d = Updater.Check();
                Check("lighter checks: a changed release is fetched in full", d != null && d.Version == new Version(1, 6, 0) && full == 2);
                Updater.ForgetLastCheck();
            }
        }

        static string Release(string url, string tag, bool exe = true, bool sha = true)
        {
            string assets = "";
            if (exe) assets += "{\"name\":\"TwinTap.exe\",\"browser_download_url\":\"" + url + "dl/TwinTap.exe\"}";
            if (sha) assets += (exe ? "," : "") + "{\"name\":\"TwinTap.exe.sha256\",\"browser_download_url\":\"" + url + "dl/TwinTap.exe.sha256\"}";
            return "{\"tag_name\":\"" + tag + "\",\"assets\":[" + assets + "]}";
        }

        static void UpdateCheck()
        {
            using (FakeServer f = new FakeServer())
            {
                Environment.SetEnvironmentVariable("AC_TEST_API", f.Url + "latest");
                Func<string, UpdateInfo> check = body => { f.Text("/latest", body); return Updater.Check(); };
                // This test build calls itself 0.9.0.
                UpdateInfo u = check(Release(f.Url, "v1.0.1"));
                Check("update check: finds a newer release", u != null && u.Version == new Version(1, 0, 1) && u.ExeUrl.EndsWith("/dl/TwinTap.exe") && u.ShaUrl.EndsWith(".sha256"));
                Check("update check: same version is not an update", check(Release(f.Url, "v0.9.0")) == null);
                Check("update check: older version is not an update", check(Release(f.Url, "v0.8.9")) == null);
                Check("update check: release without an exe is ignored", check(Release(f.Url, "v2.0.0", exe: false)) == null);
                Check("update check: release without a checksum is ignored", check(Release(f.Url, "v2.0.0", sha: false)) == null);
                Check("update check: odd tag name is ignored", check(Release(f.Url, "nightly")) == null);
                Check("update check: assets with missing fields don't crash", check("{\"tag_name\":\"v3.0.0\",\"assets\":[{\"size\":1},{\"name\":\"x.exe\"}]}") == null);
                bool threw = false;
                try { check("<html>rate limited</html>"); } catch { threw = true; }
                Check("update check: broken reply is an error, not a crash", threw);
                threw = false; f.Text("/latest", "{}", 403);
                try { Updater.Check(); } catch { threw = true; }
                Check("update check: GitHub refusing (403) is an error", threw);

                // A server that never answers must not hang the check
                f.Routes["/slow"] = ctx => { Thread.Sleep(8000); return true; };
                Environment.SetEnvironmentVariable("AC_TEST_API", f.Url + "slow");
                Updater.TimeoutMs = 1500;
                Stopwatch sw = Stopwatch.StartNew(); threw = false;
                try { Updater.Check(); } catch { threw = true; }
                Check("update check: gives up on a server that doesn't answer", threw && sw.ElapsedMilliseconds < 4000, sw.ElapsedMilliseconds + " ms");
                Updater.TimeoutMs = 20000;

                Environment.SetEnvironmentVariable("AC_TEST_API", "http://127.0.0.1:1/nothing");
                threw = false; try { Updater.Check(); } catch { threw = true; }
                Check("update check: no connection is an error", threw);
            }
        }

        // Runs callbacks straight away instead of on a window's thread.
        class Direct : ISynchronizeInvoke
        {
            public bool InvokeRequired { get { return false; } }
            public IAsyncResult BeginInvoke(Delegate m, object[] a) { m.DynamicInvoke(a); return null; }
            public object EndInvoke(IAsyncResult r) { return null; }
            public object Invoke(Delegate m, object[] a) { return m.DynamicInvoke(a); }
        }

        static string Sha(byte[] b) { using (SHA256 h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(b)).Replace("-", "").ToLowerInvariant(); }

        static string Download(UpdateInfo info, out List<int> progress)
        {
            string err = "(never finished)"; ManualResetEvent done = new ManualResetEvent(false);
            List<int> prog = new List<int>();
            Updater.Download(info, new Direct(), p => { lock (prog) prog.Add(p); }, e => { err = e; done.Set(); });
            done.WaitOne(30000);
            progress = prog;
            return err;
        }

        static void UpdateDownload()
        {
            string dir = Path.Combine(Path.GetTempPath(), "twintap-unit-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            string exe = Path.Combine(dir, "TwinTap.exe");
            File.WriteAllText(exe, "old");
            Updater.ExePathOverride = exe;
            byte[] good = new byte[300000]; new Random(1).NextBytes(good); good[0] = (byte)'M'; good[1] = (byte)'Z';
            using (FakeServer f = new FakeServer())
            {
                UpdateInfo info = new UpdateInfo { Version = new Version(1, 0, 1), Tag = "v1.0.1", ExeUrl = f.Url + "dl/TwinTap.exe", ShaUrl = f.Url + "dl/TwinTap.exe.sha256" };
                List<int> prog;

                f.Bytes("/dl/TwinTap.exe", good); f.Text("/dl/TwinTap.exe.sha256", Sha(good) + "  TwinTap.exe\n");
                string err = Download(info, out prog);
                Check("download: good file with matching checksum", err == null && File.Exists(exe + ".new") && new FileInfo(exe + ".new").Length == good.Length, err);
                Check("download: remembers the checked hash for installing later", info.Sha == Sha(good));
                Thread.Sleep(200); int top; lock (prog) top = prog.Count == 0 ? -1 : prog[prog.Count - 1]; lock (prog) foreach (int v in prog) top = Math.Max(top, v);
                Check("download: reports progress up to 100%", top == 100, prog.Count + " updates, highest " + top);

                f.Text("/dl/TwinTap.exe.sha256", new string('0', 64));
                err = Download(info, out prog);
                Check("download: wrong checksum is refused and the file deleted", err != null && err.Contains("checksum") && !File.Exists(exe + ".new"), err);

                f.Text("/dl/TwinTap.exe.sha256", "not a hash");
                err = Download(info, out prog);
                Check("download: unreadable checksum file is refused", err != null && !File.Exists(exe + ".new"), err);

                byte[] html = Encoding.UTF8.GetBytes("<html>error page</html>");
                f.Bytes("/dl/TwinTap.exe", html); f.Text("/dl/TwinTap.exe.sha256", Sha(html));
                err = Download(info, out prog);
                Check("download: something that isn't a program is refused", err != null && err.Contains("valid program") && !File.Exists(exe + ".new"), err);

                UpdateInfo noSha = new UpdateInfo { Version = info.Version, ExeUrl = info.ExeUrl };
                err = Download(noSha, out prog);
                Check("download: no checksum, no install", err != null && !File.Exists(exe + ".new"), err);

                f.Routes.Remove("/dl/TwinTap.exe");
                f.Text("/dl/TwinTap.exe.sha256", Sha(good));
                err = Download(info, out prog);
                Check("download: missing file (404) is an error", err != null && !File.Exists(exe + ".new"), err);

                // A folder the app can't write to gives the plain-English message
                f.Bytes("/dl/TwinTap.exe", good);
                string ro = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "TwinTap.exe");
                Updater.ExePathOverride = ro;
                err = Download(info, out prog);
                Check("download: read-only folder explains what to do", err != null && err.Contains("read-only"), err);
                Updater.ExePathOverride = exe;
            }
            try { Directory.Delete(dir, true); } catch { }
        }

        static void UpdateInstall()
        {
            string dir = Path.Combine(Path.GetTempPath(), "twintap-unit-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            string exe = Path.Combine(dir, "TwinTap.exe");
            Updater.ExePathOverride = exe;
            string started = null;
            Updater.StartProcess = (file, args) => { started = file + " " + args; };

            File.WriteAllText(exe, "old"); File.WriteAllText(exe + ".new", "new");
            string err = Updater.InstallAndRestart();
            Check("install: new version swapped in, old kept as .old", err == null && File.ReadAllText(exe) == "new" && File.ReadAllText(exe + ".old") == "old", err);
            Check("install: restarts the new version and waits for this one", started != null && started.StartsWith(exe) && started.Contains("--wait-pid " + Process.GetCurrentProcess().Id), started);

            File.WriteAllText(exe, "old2"); File.WriteAllText(exe + ".old", "stale"); File.WriteAllText(exe + ".new", "new2");
            err = Updater.InstallAndRestart();
            Check("install: works with a leftover .old from last time", err == null && File.ReadAllText(exe) == "new2", err);

            File.WriteAllText(exe, "keep"); File.Delete(exe + ".new");
            err = Updater.InstallAndRestart();
            Check("install: nothing downloaded leaves the app as it was", err != null && File.ReadAllText(exe) == "keep", err);

            File.WriteAllText(exe, "old3"); File.WriteAllText(exe + ".new", "new3");
            Updater.StartProcess = (file, args) => { throw new Win32Exception(5); };
            err = Updater.InstallAndRestart();
            Check("install: if the new version can't start, the old one is put back", err != null && File.ReadAllText(exe) == "old3", err);

            // Silent updates: swapped in when TwinTap closes, without restarting it
            Updater.StartProcess = (file, args) => { started = "should not start"; };
            started = null;
            byte[] nb = Encoding.UTF8.GetBytes("MZ new version");
            File.WriteAllText(exe, "running"); File.WriteAllBytes(exe + ".new", nb); File.Delete(exe + ".old");
            err = Updater.Install(Sha(nb));
            Check("install on close: new version in place, nothing started", err == null && File.ReadAllText(exe) == "MZ new version" && File.ReadAllText(exe + ".old") == "running" && started == null, err);

            File.WriteAllText(exe, "running"); File.WriteAllBytes(exe + ".new", nb);
            File.AppendAllText(exe + ".new", "tampered after download");
            err = Updater.Install(Sha(nb));
            Check("install on close: a download changed since it was checked is refused", err != null && File.ReadAllText(exe) == "running" && !File.Exists(exe + ".new"), err);

            File.WriteAllText(exe, "running"); File.Delete(exe + ".new");
            err = Updater.Install(Sha(nb));
            Check("install on close: nothing downloaded leaves the app alone", err != null && File.ReadAllText(exe) == "running", err);

            Updater.StartProcess = (file, args) => { started = file + " " + args; };
            File.WriteAllText(exe, "running"); File.WriteAllBytes(exe + ".new", nb);
            err = Updater.InstallAndRestart(Sha(nb));
            Check("restart to update: checks the download, swaps and restarts", err == null && File.ReadAllText(exe) == "MZ new version" && started != null && started.Contains("--wait-pid"), err);

            File.WriteAllText(exe + ".old", "x"); File.WriteAllText(exe + ".new", "y");
            Updater.CleanupOldFiles();
            Check("cleanup: leftover .old and .new are removed at start", !File.Exists(exe + ".old") && !File.Exists(exe + ".new"));

            Updater.StartProcess = (file, args) => Process.Start(file, args);
            Updater.ExePathOverride = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
