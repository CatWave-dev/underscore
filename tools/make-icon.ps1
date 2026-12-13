# Draws the hub's icon: the family's black tile with only the "_" cursor, in soft white. Writes src\underscore.ico.
param([string]$Color = '#E8EDF2')
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'src\underscore.ico'
$col = [Drawing.ColorTranslator]::FromHtml($Color)
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-Object Drawing.Bitmap $s, $s, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([Drawing.Color]::Transparent)
    $r = [math]::Max(2, $s * 0.18)
    $pad = [math]::Max(0.5, $s * 0.03)
    $w = $s - 2 * $pad
    $tile = New-Object Drawing.Drawing2D.GraphicsPath
    $tile.AddArc($pad, $pad, 2 * $r, 2 * $r, 180, 90)
    $tile.AddArc($pad + $w - 2 * $r, $pad, 2 * $r, 2 * $r, 270, 90)
    $tile.AddArc($pad + $w - 2 * $r, $pad + $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $tile.AddArc($pad, $pad + $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $tile.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 7, 9, 11))), $tile)
    $edge = [Drawing.Color]::FromArgb(255, [int]($col.R * 0.38), [int]($col.G * 0.38), [int]($col.B * 0.38))
    $g.DrawPath((New-Object Drawing.Pen $edge, ([math]::Max(1, $s / 40))), $tile)
    # one wide cursor, low in the tile
    $pen = New-Object Drawing.Pen $col, ([math]::Max(1.8, $s * 0.12))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $g.DrawLine($pen, [single]($s * 0.27), [single]($s * 0.70), [single]($s * 0.73), [single]($s * 0.70))
    $g.Dispose()
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    $pngs += , $ms.ToArray()
}
$mem = New-Object IO.MemoryStream
$bw = New-Object IO.BinaryWriter $mem
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $bw.Write([byte]($s % 256)); $bw.Write([byte]($s % 256)); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Flush()
[IO.File]::WriteAllBytes($out, $mem.ToArray())
"wrote $out ($($mem.Length) bytes, $($sizes.Count) sizes)"
