// Helpers for inside.ps1 (runs inside Windows Sandbox, where real input is safe):
//  - Target: a window that counts the clicks it receives, by button, plus double clicks
//  - Input: real key presses through SendInput
//  - MiniServer: a tiny local "GitHub" for the update test (no network in the Sandbox)
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

public class Target : Form
{
    public static Target Current;
    public int Left_, Right_, Middle_, Doubles;
    // How long each left press was held, in ms (for the "Hold" setting)
    public static List<long> Holds = new List<long>();
    static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    long downAt = -1;
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    public static void Open(int x, int y, int w, int h)
    {
        ManualResetEvent ready = new ManualResetEvent(false);
        Thread t = new Thread(delegate ()
        {
            SetProcessDPIAware();
            Target f = new Target();
            f.StartPosition = FormStartPosition.Manual;
            f.FormBorderStyle = FormBorderStyle.None;
            f.Bounds = new Rectangle(x, y, w, h);
            f.BackColor = Color.FromArgb(40, 120, 60);
            f.TopMost = true; f.ShowInTaskbar = false;
            f.Shown += delegate { Current = f; ready.Set(); };
            Application.Run(f);
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        ready.WaitOne(10000);
    }
    public static void Reset() { Target f = Current; f.Left_ = f.Right_ = f.Middle_ = f.Doubles = 0; lock (Holds) Holds.Clear(); }
    public static string HoldTimes() { lock (Holds) return string.Join(",", Holds); }
    public static string Counts() { Target f = Current; return f.Left_ + "," + f.Right_ + "," + f.Middle_ + "," + f.Doubles; }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case 0x0201: Left_++; downAt = clock.ElapsedMilliseconds; break;   // WM_LBUTTONDOWN
            case 0x0202: if (downAt >= 0) lock (Holds) Holds.Add(clock.ElapsedMilliseconds - downAt); downAt = -1; break; // WM_LBUTTONUP
            case 0x0204: Right_++; break;                      // WM_RBUTTONDOWN
            case 0x0207: Middle_++; break;                     // WM_MBUTTONDOWN
            case 0x0203: Left_++; Doubles++; break;            // WM_LBUTTONDBLCLK (second press of a double)
            case 0x0206: Right_++; Doubles++; break;           // WM_RBUTTONDBLCLK
            case 0x0209: Middle_++; Doubles++; break;          // WM_MBUTTONDBLCLK
        }
        base.WndProc(ref m);
    }
    protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ClassStyle |= 0x8; /*CS_DBLCLKS*/ return cp; } }
}

public static class Input
{
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] struct U { [FieldOffset(0)] public KEYBDINPUT k; [FieldOffset(0)] public MOUSEINPUT m; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public U u; }
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetFocus();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);

    public static void Key(ushort vk)
    {
        INPUT[] i = new INPUT[2];
        i[0].type = 1; i[0].u.k.wVk = vk;
        i[1].type = 1; i[1].u.k.wVk = vk; i[1].u.k.dwFlags = 2; // KEYEVENTF_KEYUP
        SendInput(2, i, Marshal.SizeOf(typeof(INPUT)));
        Thread.Sleep(60);
    }
    public static void Click(int x, int y)
    {
        SetCursorPos(x, y); Thread.Sleep(50);
        INPUT[] i = new INPUT[2];
        i[0].type = 0; i[0].u.m.flags = 2; i[1].type = 0; i[1].u.m.flags = 4;
        SendInput(2, i, Marshal.SizeOf(typeof(INPUT)));
        Thread.Sleep(100);
    }
    // A real (untagged) relative mouse move, like the user shoving the mouse.
    public static void Move(int dx, int dy)
    {
        INPUT[] i = new INPUT[1];
        i[0].type = 0; i[0].u.m.dx = dx; i[0].u.m.dy = dy; i[0].u.m.flags = 1; // MOUSEEVENTF_MOVE
        SendInput(1, i, Marshal.SizeOf(typeof(INPUT)));
        Thread.Sleep(30);
    }
    public static void Front(IntPtr h)
    {
        // Windows only lets the foreground program hand over focus; borrow its input queue for a moment.
        uint fg = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero), me = GetCurrentThreadId();
        AttachThreadInput(me, fg, true); SetForegroundWindow(h); AttachThreadInput(me, fg, false);
        Thread.Sleep(200);
    }
    // The control that has keyboard focus in the foreground window's thread.
    public static IntPtr Focused()
    {
        IntPtr fgw = GetForegroundWindow();
        uint fg = GetWindowThreadProcessId(fgw, IntPtr.Zero), me = GetCurrentThreadId();
        AttachThreadInput(me, fg, true); IntPtr f = GetFocus(); AttachThreadInput(me, fg, false);
        return f;
    }
}

// Serves fixed files over plain HTTP on 127.0.0.1 (TcpListener, so it needs no URL reservation).
public static class MiniServer
{
    static TcpListener l;
    public static Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();
    public static int Start()
    {
        l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        Thread t = new Thread(delegate ()
        {
            while (true)
            {
                TcpClient c;
                try { c = l.AcceptTcpClient(); } catch { return; }
                ThreadPool.QueueUserWorkItem(delegate { try { Serve(c); } catch { } });
            }
        });
        t.IsBackground = true; t.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }
    static void Serve(TcpClient c)
    {
        using (c) using (NetworkStream s = c.GetStream())
        {
            StreamReader r = new StreamReader(s, Encoding.ASCII);
            string first = r.ReadLine() ?? "";
            string line; while (!string.IsNullOrEmpty(line = r.ReadLine())) { }
            string[] parts = first.Split(' ');
            string path = parts.Length > 1 ? parts[1] : "/";
            byte[] body; string status = "200 OK";
            if (!Files.TryGetValue(path, out body)) { body = Encoding.ASCII.GetBytes("not found"); status = "404 Not Found"; }
            byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
            s.Write(head, 0, head.Length); s.Write(body, 0, body.Length);
        }
    }
}
