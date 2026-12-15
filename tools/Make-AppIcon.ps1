# Makes AppWindowManager/Assets/AppIcon.ico from AppIcon.svg, at the sizes Windows asks for: the taskbar, the tray,
# Explorer and Installed apps. Edge draws the SVG at each size, so small sizes are drawn sharp rather than shrunk.
# Run it after changing the icon; the .ico is checked in.
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

$assets = (Resolve-Path (Join-Path $PSScriptRoot '..\AppWindowManager\Assets')).Path
$edge = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
$sizes = 16, 20, 24, 32, 40, 48, 64, 256

# One page with the icon at every size in a row, on a transparent background, captured in one screenshot.
$work = Join-Path ([IO.Path]::GetTempPath()) "AppWindowManager.Icon.$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $work | Out-Null
try {
    Copy-Item (Join-Path $assets 'AppIcon.svg') $work
    $x = 0
    $images = foreach ($size in $sizes) {
        "<img src='AppIcon.svg' style='position:absolute;left:${x}px;top:0;width:${size}px;height:${size}px'>"
        $x += $size + 8
    }
    "<!DOCTYPE html><html><body style='margin:0;background:transparent'>$($images -join '')</body></html>" |
        Set-Content (Join-Path $work 'icon.html') -Encoding utf8

    $shot = Join-Path $work 'icon.png'
    $page = 'file:///' + ((Join-Path $work 'icon.html') -replace '\\', '/')
    Start-Process $edge -Wait -ArgumentList '--headless=new', '--disable-gpu', '--hide-scrollbars',
        '--force-device-scale-factor=1', '--default-background-color=00000000', "--window-size=$x,256",
        "--user-data-dir=$work\profile", "--screenshot=$shot", $page
    if (-not (Test-Path $shot)) { throw 'Edge did not draw the icon.' }

    # Each size cut out of the screenshot as its own PNG.
    $sheet = [System.Drawing.Bitmap]::FromFile($shot)
    $x = 0
    $pngs = foreach ($size in $sizes) {
        $image = $sheet.Clone((New-Object System.Drawing.Rectangle $x, 0, $size, $size), $sheet.PixelFormat)
        $stream = New-Object System.IO.MemoryStream
        $image.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
        $image.Dispose()
        ,$stream.ToArray()
        $x += $size + 8
    }
    $sheet.Dispose()
}
finally {
    Start-Sleep -Milliseconds 500 # Edge's helpers let go of the profile
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

# An .ico is a small header, one directory entry per size, then each size's image, here as PNG.
$out = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter $out
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dimension = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
    $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$pngs[$i].Length); $writer.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($png in $pngs) { $writer.Write($png) }
$writer.Flush()

$target = Join-Path $assets 'AppIcon.ico'
[System.IO.File]::WriteAllBytes($target, $out.ToArray())
Write-Host "Wrote $target"
