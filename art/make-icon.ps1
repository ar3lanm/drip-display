# Makes the app icon (every size Windows asks for) and the picture in the window header from logo.png.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$src = Join-Path (Split-Path $PSScriptRoot) 'src'
$logo = New-Object Drawing.Bitmap (Join-Path $PSScriptRoot 'logo.png')

function New-Tile([int]$n) {
    # The head on a white glass tile. Small sizes come closer, so the eyes stay readable.
    $crop = if ($n -le 32) { New-Object Drawing.RectangleF 98, 22, 690, 690 } else { New-Object Drawing.RectangleF 12, 6, 880, 880 }
    $big = $n * 4
    $b = New-Object Drawing.Bitmap $big, $big
    $g = [Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.InterpolationMode = 'HighQualityBicubic'

    $e = $big * 0.03; $w = $big - 2 * $e; $d = $w * 0.5
    $tile = New-Object Drawing.Drawing2D.GraphicsPath
    $tile.AddArc($e, $e, $d, $d, 180, 90); $tile.AddArc($e + $w - $d, $e, $d, $d, 270, 90)
    $tile.AddArc($e + $w - $d, $e + $w - $d, $d, $d, 0, 90); $tile.AddArc($e, $e + $w - $d, $d, $d, 90, 90); $tile.CloseFigure()
    $all = New-Object Drawing.RectangleF 0, 0, $big, $big
    $white = New-Object Drawing.Drawing2D.LinearGradientBrush $all, ([Drawing.Color]::White), ([Drawing.Color]::FromArgb(214, 214, 214)), 90
    $g.FillPath($white, $tile)

    # Fill with the picture through the tile's shape, so its edge is smooth too
    $pic = New-Object Drawing.Bitmap $big, $big
    $h = [Drawing.Graphics]::FromImage($pic); $h.InterpolationMode = 'HighQualityBicubic'; $h.PixelOffsetMode = 'HighQuality'
    $h.DrawImage($logo, $all, $crop, 'Pixel'); $h.Dispose()
    $g.FillPath((New-Object Drawing.TextureBrush $pic), $tile)
    $g.Dispose(); $pic.Dispose()

    $out = New-Object Drawing.Bitmap $n, $n
    $g = [Drawing.Graphics]::FromImage($out); $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
    $g.DrawImage($b, (New-Object Drawing.Rectangle 0, 0, $n, $n)); $g.Dispose(); $b.Dispose()
    $out
}
function Get-Png($image) {
    $ms = New-Object IO.MemoryStream; $image.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $image.Dispose()
    , $ms.ToArray()
}

function Get-Dib($image) {
    # The classic icon format: header, pixels from the bottom up, then an empty mask. .NET cannot read small PNG icons.
    $n = $image.Width
    $ms = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $ms
    $w.Write([int]40); $w.Write([int]$n); $w.Write([int](2 * $n)); $w.Write([int16]1); $w.Write([int16]32)
    foreach ($zero in 1..6) { $w.Write([int]0) }
    for ($y = $n - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $n; $x++) { $w.Write([int]$image.GetPixel($x, $y).ToArgb()) } }
    $w.Write((New-Object byte[] ([Math]::Ceiling($n / 32) * 4 * $n)))
    $image.Dispose()
    , $ms.ToArray()
}

[IO.File]::WriteAllBytes((Join-Path $src 'head.png'), (Get-Png (New-Tile 138)))

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = @{}; foreach ($n in $sizes) { $images[$n] = if ($n -ge 128) { Get-Png (New-Tile $n) } else { Get-Dib (New-Tile $n) } }
$w = New-Object IO.BinaryWriter ([IO.File]::Create((Join-Path $src 'app.ico')))
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)
$at = 6 + 16 * $sizes.Count
foreach ($n in $sizes) {
    $w.Write([byte]($n % 256)); $w.Write([byte]($n % 256)); $w.Write([int16]0)
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]$images[$n].Length); $w.Write([int]$at)
    $at += $images[$n].Length
}
foreach ($n in $sizes) { $w.Write([byte[]]$images[$n]) }
$w.Close(); $logo.Dispose()
