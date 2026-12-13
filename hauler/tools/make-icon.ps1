# Draws the app icon (a green ">_" prompt on black) and writes src\hauler.ico. Run once; rebuild after.
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$ico = Join-Path $root 'src\hauler.ico'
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
    $path = New-Object Drawing.Drawing2D.GraphicsPath
    $path.AddArc($pad, $pad, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($pad + $w - 2 * $r, $pad, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($pad + $w - 2 * $r, $pad + $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc($pad, $pad + $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 7, 11, 8))), $path)
    $green = [Drawing.Color]::FromArgb(255, 55, 245, 139)
    $g.DrawPath((New-Object Drawing.Pen ([Drawing.Color]::FromArgb(255, 28, 90, 56)), ([math]::Max(1, $s / 40))), $path)
    # the ">" chevron and the "_" cursor, drawn as thick lines so they stay crisp at 16 px
    $pen = New-Object Drawing.Pen $green, ([math]::Max(1.6, $s * 0.11))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $pts = @(
        (New-Object Drawing.PointF ($s * 0.24), ($s * 0.30)),
        (New-Object Drawing.PointF ($s * 0.48), ($s * 0.50)),
        (New-Object Drawing.PointF ($s * 0.24), ($s * 0.70)))
    $g.DrawLines($pen, [Drawing.PointF[]]$pts)
    $g.DrawLine($pen, [single]($s * 0.56), [single]($s * 0.72), [single]($s * 0.78), [single]($s * 0.72))
    $g.Dispose()
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    $pngs += , $ms.ToArray()
}
$out = New-Object IO.MemoryStream
$bw = New-Object IO.BinaryWriter $out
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
[IO.File]::WriteAllBytes($ico, $out.ToArray())
"wrote $ico ($($out.Length) bytes, $($sizes.Count) sizes)"
