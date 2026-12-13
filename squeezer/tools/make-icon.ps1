# Draws a family icon: black tile, one character, the "_" cursor, in one colour. Writes an .ico with 7 sizes.
#   make-icon.ps1                      -> src\squeezer.ico  ( < in orange )
#   make-icon.ps1 -Char '?' -Color '#5EEAD4' -Out 'X:\some\tool.ico'      for another tool of the family
param([string]$Char = '<', [string]$Color = '#FF8A4C', [string]$Out = '')
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
if (-not $Out) { $Out = Join-Path $root 'src\squeezer.ico' }
$col = [Drawing.ColorTranslator]::FromHtml($Color)

function Draw-Icon([Drawing.Graphics]$g, [single]$s, [string]$ch, [Drawing.Color]$col) {
    $r = [math]::Max(2, $s * 0.18)
    $pad = [math]::Max(0.5, $s * 0.03)
    $w = $s - 2 * $pad
    $tile = New-Object Drawing.Drawing2D.GraphicsPath
    $tile.AddArc($pad, $pad, 2 * $r, 2 * $r, 180, 90)
    $tile.AddArc($pad + $w - 2 * $r, $pad, 2 * $r, 2 * $r, 270, 90)
    $tile.AddArc($pad + $w - 2 * $r, $pad + $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $tile.AddArc($pad, $pad + $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $tile.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 7, 11, 8))), $tile)
    $edge = [Drawing.Color]::FromArgb(255, [int]($col.R * 0.38), [int]($col.G * 0.38), [int]($col.B * 0.38))
    $g.DrawPath((New-Object Drawing.Pen $edge, ([math]::Max(1, $s / 40))), $tile)

    if ($ch -eq '%') {
        # drawn by hand, so it stays readable when small: a slash and two rings (two dots under 40 px)
        $slash = New-Object Drawing.Pen $col, ([math]::Max(1.2, $s * 0.07))
        $slash.StartCap = 'Round'; $slash.EndCap = 'Round'
        $g.DrawLine($slash, [single]($s * 0.20), [single]($s * 0.71), [single]($s * 0.50), [single]($s * 0.29))
        $c1x = $s * 0.215; $c1y = $s * 0.345; $c2x = $s * 0.485; $c2y = $s * 0.655
        if ($s -ge 40) {
            $rad = $s * 0.068
            $ring = New-Object Drawing.Pen $col, ([math]::Max(1.2, $s * 0.048))
            $g.DrawEllipse($ring, [single]($c1x - $rad), [single]($c1y - $rad), [single](2 * $rad), [single](2 * $rad))
            $g.DrawEllipse($ring, [single]($c2x - $rad), [single]($c2y - $rad), [single](2 * $rad), [single](2 * $rad))
        }
        else {
            $rad = [math]::Max(1.3, $s * 0.075)
            $dot = New-Object Drawing.SolidBrush $col
            $g.FillEllipse($dot, [single]($c1x - $rad), [single]($c1y - $rad), [single](2 * $rad), [single](2 * $rad))
            $g.FillEllipse($dot, [single]($c2x - $rad), [single]($c2y - $rad), [single](2 * $rad), [single](2 * $rad))
        }
    }
    else {
        # any other character: Cascadia Mono Bold as it is (no extra thickening, it closes the small holes)
        $glyph = New-Object Drawing.Drawing2D.GraphicsPath
        $family = New-Object Drawing.FontFamily 'Cascadia Mono'
        $glyph.AddString($ch, $family, [int][Drawing.FontStyle]::Bold, 100, (New-Object Drawing.PointF 0, 0), [Drawing.StringFormat]::GenericTypographic)
        $b = $glyph.GetBounds()
        $scale = [math]::Min(0.34 * $s / $b.Width, 0.48 * $s / $b.Height)
        $m = New-Object Drawing.Drawing2D.Matrix
        $m.Translate(0.36 * $s - ($b.X + $b.Width / 2) * $scale, 0.50 * $s - ($b.Y + $b.Height / 2) * $scale)
        $m.Scale($scale, $scale)
        $glyph.Transform($m)
        $g.FillPath((New-Object Drawing.SolidBrush $col), $glyph)
    }

    $pen = New-Object Drawing.Pen $col, ([math]::Max(1.6, $s * 0.11))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $from = 0.60; $to = 0.80
    if ($ch -eq '%') { $from = 0.665; $to = 0.83 }      # the % is wide: keep the cursor clear of its lower ring
    $g.DrawLine($pen, [single]($s * $from), [single]($s * 0.72), [single]($s * $to), [single]($s * 0.72))
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-Object Drawing.Bitmap $s, $s, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([Drawing.Color]::Transparent)
    Draw-Icon $g $s $Char $col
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
[IO.File]::WriteAllBytes($Out, $mem.ToArray())
"wrote $Out ($($mem.Length) bytes, $($sizes.Count) sizes, '$Char' in $Color)"
