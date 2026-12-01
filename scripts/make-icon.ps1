# Draws ModIt's app icon (the sidebar brand mark: a rounded tile with a purple gradient and the white layers symbol)
# into src/ModIt.Desktop/Assets/ModIt.ico, at the sizes Windows uses for files, the taskbar and title bars.
# Run it again after changing the mark in MainWindow.axaml or IconLayers in Icons.axaml.
param([string]$Out = (Join-Path $PSScriptRoot '..\src\ModIt.Desktop\Assets\ModIt.ico'))

Add-Type -AssemblyName System.Drawing

# IconLayers from src/ModIt.UI/Themes/Icons.axaml (24x24 units; straight lines only).
$layers = 'M12,3 L22,8 L12,13 L2,8 Z M4.2,11.6 L12,15.5 L19.8,11.6 L22,12.7 L12,17.7 L2,12.7 Z M4.2,16 L12,19.9 L19.8,16 L22,17.1 L12,22.1 L2,17.1 Z'
$shapes = $layers -split 'Z' | Where-Object { $_.Trim() } | ForEach-Object {
    ,([regex]::Matches($_, '(-?[0-9.]+),(-?[0-9.]+)') | ForEach-Object { [double]$_.Groups[1].Value, [double]$_.Groups[2].Value })
}

function New-IconPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)

    # The tile: 34 units with 10-unit corners in the sidebar.
    $k = $size / 34.0
    $r = 10 * $k * 2
    $tile = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tile.AddArc(0, 0, $r, $r, 180, 90)
    $tile.AddArc($size - $r, 0, $r, $r, 270, 90)
    $tile.AddArc($size - $r, $size - $r, $r, $r, 0, 90)
    $tile.AddArc(0, $size - $r, $r, $r, 90, 90)
    $tile.CloseFigure()
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF $size, $size),
        ([System.Drawing.Color]::FromArgb(255, 0x7C, 0x83, 0xFF)), ([System.Drawing.Color]::FromArgb(255, 0x51, 0x46, 0xD9))
    $g.FillPath($brush, $tile)

    # The symbol: 18 of the tile's 34 units in the sidebar; drawn a little larger here so it reads at 16 px.
    $symbol = 22 * $k
    $scale = $symbol / 24.0
    $offset = ($size - $symbol) / 2
    foreach ($shape in $shapes) {
        $points = for ($i = 0; $i -lt $shape.Count; $i += 2) {
            New-Object System.Drawing.PointF ([float]($offset + $shape[$i] * $scale)), ([float]($offset + $shape[$i + 1] * $scale))
        }
        $g.FillPolygon([System.Drawing.Brushes]::White, [System.Drawing.PointF[]]$points)
    }

    $g.Dispose()
    $stream = New-Object System.IO.MemoryStream
    if ($size -ge 256) {
        $bmp.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    } else {
        # Smaller sizes as a classic bitmap (every Windows icon reader handles these): a BITMAPINFOHEADER with
        # double height, bottom-up 32-bit BGRA pixels, then an all-zero 1-bit mask (alpha does the work).
        $sw = New-Object System.IO.BinaryWriter $stream
        $sw.Write([uint32]40); $sw.Write([int32]$size); $sw.Write([int32]($size * 2)); $sw.Write([uint16]1); $sw.Write([uint16]32)
        $sw.Write([uint32]0); $sw.Write([uint32]0); $sw.Write([int32]0); $sw.Write([int32]0); $sw.Write([uint32]0); $sw.Write([uint32]0)
        for ($y = $size - 1; $y -ge 0; $y--) {
            for ($x = 0; $x -lt $size; $x++) {
                $c = $bmp.GetPixel($x, $y)
                $sw.Write([byte]$c.B); $sw.Write([byte]$c.G); $sw.Write([byte]$c.R); $sw.Write([byte]$c.A)
            }
        }
        $maskRow = [int]([math]::Ceiling($size / 32.0) * 4)
        $sw.Write((New-Object byte[] ($maskRow * $size)))
        $sw.Flush()
    }
    $bmp.Dispose()
    return ,$stream.ToArray()
}

# An .ico file: a header, one directory entry per size, then each image (bitmaps, and PNG for 256 px).
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = $sizes | ForEach-Object { ,(New-IconPng $_) }
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$file = [System.IO.File]::Create($Out)
$w = New-Object System.IO.BinaryWriter $file
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$dataOffset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$s); $w.Write([byte]$s); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$dataOffset)
    $dataOffset += $images[$i].Length
}
foreach ($image in $images) { $w.Write($image) }
$w.Dispose()
Write-Output "Wrote $Out"
