# Generates app.ico for TwinTap: blurple rounded tile with two pointers (light one behind, white one in front).
# Matches Theme.DrawLogo in TwinTap.cs.
param([string]$Out = (Join-Path $PSScriptRoot "app.ico"))
Add-Type -AssemblyName System.Drawing

$shape = @(0,0, 0,32, 8,24, 14,36, 19.5,33.8, 13.6,22.4, 25,21.6)

function Add-Pointer($g, [double]$x, [double]$y, [double]$s, $color) {
    $pts = New-Object 'System.Drawing.PointF[]' ($shape.Count / 2)
    for ($i = 0; $i -lt $pts.Length; $i++) {
        $pts[$i] = New-Object System.Drawing.PointF ([single]($x + $shape[$i*2] * $s)), ([single]($y + $shape[$i*2+1] * $s))
    }
    # Dark indigo outline, drawn first and twice as thick so the fill covers its inner half
    $o = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 0x1E, 0x21, 0x60)), ([single](3.8 * $s))
    $o.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $g.DrawPolygon($o, $pts); $o.Dispose()
    $b = New-Object System.Drawing.SolidBrush $color
    $g.FillPolygon($b, $pts); $b.Dispose()
}

function New-IconPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $u = $size / 64.0
    $r = [single](15 * $u); $d = $r * 2; $s = [single]($size - 1)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, $d, $d, 180, 90); $path.AddArc($s - $d, 0, $d, $d, 270, 90)
    $path.AddArc($s - $d, $s - $d, $d, $d, 0, 90); $path.AddArc(0, $s - $d, $d, $d, 90, 90); $path.CloseFigure()
    $tile = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0x58, 0x65, 0xF2))
    $g.FillPath($tile, $path); $tile.Dispose()
    Add-Pointer $g (14 * $u) (9 * $u) (0.95 * $u) ([System.Drawing.Color]::FromArgb(255, 0xAE, 0xB5, 0xFA))
    Add-Pointer $g (26 * $u) (19 * $u) (0.95 * $u) ([System.Drawing.Color]::White)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$images = $sizes | ForEach-Object { ,(New-IconPng $_) }
$fs = [System.IO.File]::Create($Out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $b = if ($sz -ge 256) { 0 } else { $sz }
    $bw.Write([byte]$b); $bw.Write([byte]$b); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$images[$i].Length); $bw.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $bw.Write($img) }
$bw.Close()
"Wrote $Out"
