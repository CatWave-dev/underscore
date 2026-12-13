# Draws a preview sheet of the icon family: same black tile and "_" cursor, another character and colour per tool.
# Output: docs\icon-family.png. The tool names on the sheet are ideas only.
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'docs\icon-family.png'

function Draw-Icon([Drawing.Graphics]$g, [single]$x, [single]$y, [single]$s, [string]$ch, [Drawing.Color]$col) {
    $r = [math]::Max(2, $s * 0.18)
    $pad = [math]::Max(0.5, $s * 0.03)
    $w = $s - 2 * $pad
    $tile = New-Object Drawing.Drawing2D.GraphicsPath
    $tile.AddArc($x + $pad, $y + $pad, 2 * $r, 2 * $r, 180, 90)
    $tile.AddArc($x + $pad + $w - 2 * $r, $y + $pad, 2 * $r, 2 * $r, 270, 90)
    $tile.AddArc($x + $pad + $w - 2 * $r, $y + $pad + $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $tile.AddArc($x + $pad, $y + $pad + $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $tile.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 7, 11, 8))), $tile)
    $edge = [Drawing.Color]::FromArgb(255, [int]($col.R * 0.38), [int]($col.G * 0.38), [int]($col.B * 0.38))
    $g.DrawPath((New-Object Drawing.Pen $edge, ([math]::Max(1, $s / 40))), $tile)

    # the character, from Cascadia Mono Bold, fattened a little with a round outline
    $glyph = New-Object Drawing.Drawing2D.GraphicsPath
    $family = New-Object Drawing.FontFamily 'Cascadia Mono'
    $glyph.AddString($ch, $family, [int][Drawing.FontStyle]::Bold, 100, (New-Object Drawing.PointF 0, 0), [Drawing.StringFormat]::GenericTypographic)
    $b = $glyph.GetBounds()
    $scale = [math]::Min(0.34 * $s / $b.Width, 0.48 * $s / $b.Height)
    $m = New-Object Drawing.Drawing2D.Matrix
    $m.Translate($x + 0.36 * $s - ($b.X + $b.Width / 2) * $scale, $y + 0.50 * $s - ($b.Y + $b.Height / 2) * $scale)
    $m.Scale($scale, $scale)
    $glyph.Transform($m)
    $g.FillPath((New-Object Drawing.SolidBrush $col), $glyph)
    $outline = New-Object Drawing.Pen $col, ([math]::Max(0.6, $s * 0.022))
    $outline.LineJoin = 'Round'
    $g.DrawPath($outline, $glyph)

    # the "_" cursor
    $pen = New-Object Drawing.Pen $col, ([math]::Max(1.6, $s * 0.11))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $g.DrawLine($pen, [single]($x + $s * 0.60), [single]($y + $s * 0.72), [single]($x + $s * 0.80), [single]($y + $s * 0.72))
}

$set = @(
    @('>', '#37F58B', 'hauler', 'copy / move'),
    @('%', '#FFC857', 'sizer', 'what eats the disk'),
    @('?', '#5EEAD4', 'finder', 'instant file search'),
    @('#', '#FF7AD9', 'renamer', 'rename in bulk'),
    @('=', '#6BA8FF', 'twins', 'duplicate files'),
    @('!', '#FF6B5E', 'unlocker', 'what holds this file')
)
$big = 128; $small = 32; $gap = 44
$width = $gap + $set.Count * ($big + $gap)
$height = 290
$bmp = New-Object Drawing.Bitmap $width, $height, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$g.TextRenderingHint = 'AntiAliasGridFit'
$g.Clear([Drawing.Color]::FromArgb(255, 16, 22, 18))
$nameFont = New-Object Drawing.Font 'Cascadia Mono', 12, ([Drawing.FontStyle]::Bold)
$subFont = New-Object Drawing.Font 'Cascadia Mono', 8.5
$center = New-Object Drawing.StringFormat
$center.Alignment = 'Center'
for ($i = 0; $i -lt $set.Count; $i++) {
    $col = [Drawing.ColorTranslator]::FromHtml($set[$i][1])
    $x = $gap + $i * ($big + $gap)
    Draw-Icon $g $x 28 $big $set[$i][0] $col
    $g.DrawString($set[$i][2], $nameFont, (New-Object Drawing.SolidBrush $col), [single]($x + $big / 2), [single]172, $center)
    $g.DrawString($set[$i][3], $subFont, (New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 120, 150, 132))), [single]($x + $big / 2), [single]196, $center)
    Draw-Icon $g ($x + $big / 2 - $small / 2) 232 $small $set[$i][0] $col
}
$g.Dispose()
$bmp.Save($out, [Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
"wrote $out"
