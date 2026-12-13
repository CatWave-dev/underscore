# Lays the sizes of src\sizer.ico side by side on a grey strip, to look at the icon as Windows shows it.
# Output: docs\icon-preview.png
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$bytes = [IO.File]::ReadAllBytes((Join-Path $root 'src\sizer.ico'))
$count = [BitConverter]::ToUInt16($bytes, 4)
$images = @()
for ($i = 0; $i -lt $count; $i++) {
    $e = 6 + 16 * $i
    $size = [BitConverter]::ToUInt32($bytes, $e + 8)
    $off = [BitConverter]::ToUInt32($bytes, $e + 12)
    $ms = New-Object IO.MemoryStream (, $bytes[$off..($off + $size - 1)])
    $images += [Drawing.Image]::FromStream($ms)
}
$width = 24
foreach ($im in $images) { $width += $im.Width + 24 }
$sheet = New-Object Drawing.Bitmap $width, 300
$g = [Drawing.Graphics]::FromImage($sheet)
$g.Clear([Drawing.Color]::FromArgb(255, 58, 62, 70))
$x = 24
foreach ($im in $images) { $g.DrawImage($im, $x, [int](280 - $im.Height), $im.Width, $im.Height); $x += $im.Width + 24 }
$g.Dispose()
$out = Join-Path $root 'docs\icon-preview.png'
$sheet.Save($out, [Drawing.Imaging.ImageFormat]::Png)
"wrote $out"
