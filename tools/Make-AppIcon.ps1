# Makes AppWindowManager/Assets/AppIcon.ico from the shapes in AppIcon.svg, at the sizes Windows asks for: the taskbar,
# the tray, Explorer and Installed apps. Run it after changing the icon; the .ico is checked in.
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

# x, y, width, height and color of each bar, on the SVG's 24 x 24 grid. Keep in step with AppIcon.svg.
$bars = @(
    @(3, 3.5, 9, 4.5, '#60CDFF'),
    @(3, 9.75, 13.5, 4.5, '#C8C8C8'),
    @(3, 16, 18, 4.5, '#8A8A8A')
)
$radius = 1.5

function New-IconImage([int] $size) {
    $bitmap = New-Object System.Drawing.Bitmap $size, $size
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = 'AntiAlias'
    $graphics.Clear([System.Drawing.Color]::Transparent)
    $scale = $size / 24.0
    foreach ($bar in $bars) {
        $x = $bar[0] * $scale; $y = $bar[1] * $scale; $w = $bar[2] * $scale; $h = $bar[3] * $scale
        $d = 2 * $radius * $scale
        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $path.AddArc($x, $y, $d, $d, 180, 90)
        $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
        $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
        $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
        $path.CloseFigure()
        $brush = New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml($bar[4]))
        $graphics.FillPath($brush, $path)
        $brush.Dispose(); $path.Dispose()
    }
    $graphics.Dispose()
    $stream = New-Object System.IO.MemoryStream
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    return ,$stream.ToArray()
}

# An .ico is a small header, one directory entry per size, then each size's image, here as PNG.
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = foreach ($size in $sizes) { ,(New-IconImage $size) }

$out = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter $out
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dimension = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
    $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write($image) }
$writer.Flush()

$target = Join-Path $PSScriptRoot '..\AppWindowManager\Assets\AppIcon.ico'
[System.IO.File]::WriteAllBytes((Resolve-Path (Split-Path $target)).Path + '\AppIcon.ico', $out.ToArray())
Write-Host "Wrote $target"
