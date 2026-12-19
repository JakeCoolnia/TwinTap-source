// Shared helper for the PowerShell tests: finds TwinTap's windows, reads its status text, sends it the
// hotkey and measures its handles. Loaded with Add-Type (Windows PowerShell 5.1).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

public static class TT
{
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, StringBuilder l);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, int m, IntPtr w, IntPtr l, int flags, int timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern uint GetGuiResources(IntPtr p, uint flags);
    delegate bool EnumProc(IntPtr h, IntPtr l);

    public static string Text(IntPtr h)
    {
        StringBuilder sb = new StringBuilder(512);
        SendMessage(h, 0x000D /*WM_GETTEXT*/, (IntPtr)512, sb);
        return sb.ToString();
    }
    public static string ClassOf(IntPtr h) { StringBuilder sb = new StringBuilder(256); GetClassName(h, sb, 256); return sb.ToString(); }

    public static List<IntPtr> Children(IntPtr parent)
    {
        List<IntPtr> list = new List<IntPtr>();
        EnumChildWindows(parent, (h, l) => { list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    // Top-level visible windows of a process (main window, dialogs, the pick overlay).
    public static List<IntPtr> TopWindows(int pid)
    {
        List<IntPtr> list = new List<IntPtr>();
        EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    // The status pill's text ("Stopped", "Running · 1,234 clicks", ...).
    public static string Status(IntPtr main)
    {
        foreach (IntPtr h in Children(main))
        {
            string t = Text(h);
            if (t.StartsWith("Running") || t.StartsWith("Stopped") || t.StartsWith("Starting") || t.StartsWith("Corner stop")) return t;
        }
        return "";
    }
    public static long Count(IntPtr main)
    {
        string t = Status(main);
        int dot = t.IndexOf('·');
        if (dot < 0) return 0;
        string digits = "";
        foreach (char c in t.Substring(dot)) if (char.IsDigit(c)) digits += c;
        return digits.Length == 0 ? 0 : long.Parse(digits);
    }

    public static void Hotkey(IntPtr main) { PostMessage(main, 0x0312 /*WM_HOTKEY*/, (IntPtr)1, IntPtr.Zero); }

    // True once the window answers messages (its message loop is running).
    public static bool Responsive(IntPtr h)
    {
        IntPtr r;
        return SendMessageTimeout(h, 0, IntPtr.Zero, IntPtr.Zero, 0x2 /*SMTO_ABORTIFHUNG*/, 1000, out r) != IntPtr.Zero;
    }

    // ---- accessibility, read the way screen readers do (MSAA, which Narrator and NVDA bridge to UIA)
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object acc);
    static Guid IID_IAccessible = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
    public static Accessibility.IAccessible Acc(IntPtr h)
    {
        object o;
        if (AccessibleObjectFromWindow(h, 0xFFFFFFFC /*OBJID_CLIENT*/, ref IID_IAccessible, out o) != 0) return null;
        return o as Accessibility.IAccessible;
    }
    public static string AccName(IntPtr h) { try { var a = Acc(h); return a == null ? null : a.get_accName(0); } catch { return null; } }
    public static string AccValue(IntPtr h) { try { var a = Acc(h); return a == null ? null : a.get_accValue(0); } catch { return null; } }
    public static int AccRole(IntPtr h) { try { var a = Acc(h); return a == null ? 0 : Convert.ToInt32(a.get_accRole(0)); } catch { return 0; } }
    public static void AccPress(IntPtr h) { var a = Acc(h); if (a != null) a.accDoDefaultAction(0); }
    public static void AccSet(IntPtr h, string value) { var a = Acc(h); if (a != null) a.set_accValue(0, value); }
    public static IntPtr ByName(IntPtr main, string name)
    {
        foreach (IntPtr h in Children(main)) if (AccName(h) == name && (AccRole(h) == 42 || AccRole(h) == 43 || AccRole(h) == 33)) return h; // the field itself, not its frame
        return IntPtr.Zero;
    }
    public static void SetText(IntPtr h, string text) { SendMessageStr(h, 0x000C, IntPtr.Zero, text); }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")] static extern IntPtr SendMessageStr(IntPtr h, int m, IntPtr w, string l);

    public static int Gdi(Process p) { return (int)GetGuiResources(p.Handle, 0); }
    public static int User(Process p) { return (int)GetGuiResources(p.Handle, 1); }
}
