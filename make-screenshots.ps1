# Makes the screenshots for the downloads repo (JakeCoolnia/TwinTap) and the website:
#   main.png        the plain window (480x672)
#   overview.png    the window on a 1280x800 backdrop, default settings
#   configured.png  20 a second, right double clicks, for 5 minutes, at 960, 540, after a 3-second countdown
#   hotkey.png      choosing a new start/stop hotkey ("Press a key")
# Builds a dry-run copy first (it never touches the real mouse) and drives it with posted window
# messages, so your own mouse and keyboard are never used and nothing outside the app is clicked.
# Settings aren't saved between runs, so every shot starts from the defaults.
#
#   powershell -File make-screenshots.ps1 [-OutDir test\out\screenshots]
# Then copy the PNGs to the downloads repo's screenshots\ folder.
param([string]$OutDir = 'test\out\screenshots')
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$Exe = Join-Path $PSScriptRoot 'test\out\TwinTap-shots.exe'
& "$PSScriptRoot\build.ps1" -Define DRYRUN -Out 'test\out\TwinTap-shots.exe' | Select-Object -First 1
$OutDir = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot $OutDir))
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing @'
using System; using System.Drawing; using System.Drawing.Drawing2D; using System.Runtime.InteropServices; using System.Text;
public static class Shot {
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] static extern IntPtr ChildWindowFromPointEx(IntPtr p, POINT pt, uint flags);
  [DllImport("user32.dll")] static extern int MapWindowPoints(IntPtr from, IntPtr to, ref POINT pt, int n);
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, string l);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
  public struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
  public struct RECT { public int L, T, R, B; }
  public static void Init() { SetProcessDPIAware(); }
  static float Scale(IntPtr main) { RECT r; GetClientRect(main, out r); return (r.R - r.L) / 480f; }
  // Finds the deepest child window under a point given in the app's 96-dpi layout units.
  static IntPtr Deepest(IntPtr main, float x, float y, out POINT local) {
    float s = Scale(main);
    POINT pt = new POINT((int)Math.Round(x * s), (int)Math.Round(y * s));
    IntPtr cur = main;
    while (true) {
      IntPtr c = ChildWindowFromPointEx(cur, pt, 1 /*skip invisible*/);
      if (c == IntPtr.Zero || c == cur) break;
      MapWindowPoints(cur, c, ref pt, 1);
      cur = c;
    }
    local = pt; return cur;
  }
  public static void Click(IntPtr main, float x, float y) {
    POINT p; IntPtr h = Deepest(main, x, y, out p);
    IntPtr lp = (IntPtr)((p.Y << 16) | (p.X & 0xFFFF));
    PostMessage(h, 0x0200, IntPtr.Zero, lp);          // WM_MOUSEMOVE
    PostMessage(h, 0x0201, (IntPtr)1, lp);            // WM_LBUTTONDOWN
    PostMessage(h, 0x0202, IntPtr.Zero, lp);          // WM_LBUTTONUP
  }
  // Presses Space on a button: its Click needs the button to be the top window under the real
  // mouse pointer, which a posted mouse click can't promise; Space works whatever is on top.
  public static void Press(IntPtr main, float x, float y) {
    POINT p; IntPtr h = Deepest(main, x, y, out p);
    PostMessage(h, 0x0100, (IntPtr)0x20, (IntPtr)1);  // WM_KEYDOWN, VK_SPACE
  }
  public static void SetText(IntPtr main, float x, float y, string text) {
    POINT p; IntPtr h = Deepest(main, x, y, out p);
    SendMessage(h, 0x000C, IntPtr.Zero, text);        // WM_SETTEXT
  }
  public static Bitmap Capture(IntPtr main) {
    RECT r; GetWindowRect(main, out r);
    Bitmap b = new Bitmap(r.R - r.L, r.B - r.T);
    using (Graphics g = Graphics.FromImage(b)) { IntPtr dc = g.GetHdc(); PrintWindow(main, dc, 2); g.ReleaseHdc(dc); }
    return b;
  }
  static GraphicsPath Round(RectangleF r, float rad) {
    GraphicsPath p = new GraphicsPath(); float d = rad * 2;
    p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
    p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
  }
  // Puts the window on a 1280x800 dark backdrop with a blurple glow, rounded corners and a soft shadow.
  public static void Stage(Bitmap win, string path) {
    int W = 1280, H = 800;
    using (Bitmap c = new Bitmap(W, H)) using (Graphics g = Graphics.FromImage(c)) {
      g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
      using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(-2, -2, W + 4, H + 4), Color.FromArgb(14, 16, 24), Color.FromArgb(7, 9, 13), 90f)) {
        bg.WrapMode = WrapMode.TileFlipXY; g.FillRectangle(bg, 0, 0, W, H);
      }
      using (GraphicsPath glow = new GraphicsPath()) {
        glow.AddEllipse(W / 2 - 520, H / 2 - 360, 1040, 720);
        using (PathGradientBrush pg = new PathGradientBrush(glow)) {
          pg.CenterColor = Color.FromArgb(70, 88, 101, 242); pg.SurroundColors = new[] { Color.FromArgb(0, 88, 101, 242) };
          g.FillPath(pg, glow);
        }
      }
      float x = (W - win.Width) / 2f, y = (H - win.Height) / 2f;
      for (int i = 28; i > 0; i -= 2) {
        using (GraphicsPath sp = Round(new RectangleF(x - i, y - i + 14, win.Width + i * 2, win.Height + i * 2), 10 + i))
        using (SolidBrush sb = new SolidBrush(Color.FromArgb(9, 0, 0, 0))) g.FillPath(sb, sp);
      }
      using (GraphicsPath clip = Round(new RectangleF(x, y, win.Width, win.Height), 10)) {
        g.SetClip(clip); g.DrawImage(win, x, y, win.Width, win.Height); g.ResetClip();
        using (Pen edge = new Pen(Color.FromArgb(60, 255, 255, 255), 1f)) g.DrawPath(edge, clip);
      }
      c.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }
  }
}
'@
[Shot]::Init()
New-Item -ItemType Directory -Force $OutDir | Out-Null

function Start-App {
  $p = Start-Process -FilePath $Exe -PassThru
  $h = [IntPtr]::Zero
  for ($i = 0; $i -lt 40 -and $h -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 200; $p.Refresh(); $h = $p.MainWindowHandle }
  Start-Sleep -Milliseconds 700
  return @{ P = $p; H = $h }
}
function Save-Shot($app, $name) {
  Start-Sleep -Milliseconds 600
  $b = [Shot]::Capture($app.H); [Shot]::Stage($b, (Join-Path $OutDir "$name.png")); $b.Dispose(); "saved $name.png"
}

try {
  # The plain window
  $a = Start-App; $b = [Shot]::Capture($a.H); $b.Save((Join-Path $OutDir 'main.png'), [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose(); 'saved main.png'; $a.P | Stop-Process

  # Default settings
  $a = Start-App; Save-Shot $a 'overview'; $a.P | Stop-Process

  # Configured (positions are in the window's 96-dpi layout units)
  $a = Start-App; $h = $a.H
  [Shot]::Click($h, 408, 66)                  # Set speed by: Per second
  Start-Sleep -Milliseconds 200
  [Shot]::SetText($h, 109, 118, '20')         # Clicks per second
  [Shot]::Click($h, 126, 231)                 # Mouse button: Right
  [Shot]::Click($h, 318, 231)                 # Click type: Double
  [Shot]::Click($h, 271, 343)                 # Repeat: Time
  Start-Sleep -Milliseconds 200
  [Shot]::SetText($h, 362, 343, '5')          # Minutes
  [Shot]::SetText($h, 424, 343, '0')          # Seconds
  [Shot]::Click($h, 154, 455)                 # Click at: Fixed spot
  [Shot]::SetText($h, 360, 455, '960')        # X
  [Shot]::SetText($h, 430, 455, '540')        # Y
  [Shot]::SetText($h, 162, 520, '3')          # Start delay
  Save-Shot $a 'configured'; $a.P | Stop-Process

  # Choosing a hotkey
  $a = Start-App; [Shot]::Press($a.H, 193, 636); Save-Shot $a 'hotkey'; $a.P | Stop-Process
} finally {
  Get-Process -Name 'TwinTap-shots' -ErrorAction SilentlyContinue | Stop-Process -Force
  Start-Sleep -Milliseconds 300
  Remove-Item "$Exe*" -Force -ErrorAction SilentlyContinue
}
"Screenshots in $OutDir"
