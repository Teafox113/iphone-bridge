# Rebuild the native assets from the full-bleed 1024px app tile.
param([string]$Source = 'native/ios/IPhoneBridge/Assets.xcassets/AppIcon.appiconset/AppIcon.png')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$project = Split-Path $PSScriptRoot -Parent
$tile = 'native/ios/IPhoneBridge/Assets.xcassets/AppIcon.appiconset/AppIcon.png'
$sourceImage = [Drawing.Image]::FromFile((Resolve-Path -LiteralPath $Source).Path)
function Convert-BridgeIcon([int]$size, [bool]$rounded) {
    $format = if ($rounded) { [Drawing.Imaging.PixelFormat]::Format32bppArgb } else { [Drawing.Imaging.PixelFormat]::Format24bppRgb }
    $image = [Drawing.Bitmap]::new($size, $size, $format)
    $g = [Drawing.Graphics]::FromImage($image)
    $output = [IO.MemoryStream]::new()
    $wrap = [Drawing.Imaging.ImageAttributes]::new()
    try {
        $g.InterpolationMode = 'HighQualityBicubic'
        $g.PixelOffsetMode = 'HighQuality'
        $wrap.SetWrapMode([Drawing.Drawing2D.WrapMode]::TileFlipXY)
        $g.DrawImage($sourceImage, [Drawing.Rectangle]::new(0,0,$size,$size), 0,0,$sourceImage.Width,$sourceImage.Height,[Drawing.GraphicsUnit]::Pixel,$wrap)
        if ($rounded) {
            # Apply a one-pixel antialiased corner mask during ICO export.
            $r = $size * 0.227
            foreach ($x in 0..([int]$r)) {
                foreach ($y in 0..([int]$r)) {
                    $distance = [Math]::Sqrt([Math]::Pow($r - $x - 0.5,2) + [Math]::Pow($r - $y - 0.5,2))
                    if ($distance -lt ($r - 0.5)) { continue }
                    $alpha = [int](255 * [Math]::Max(0, $r - $distance + 0.5))
                    foreach ($i in @($x,($size-1-$x))) {
                        foreach ($j in @($y,($size-1-$y))) {
                            $image.SetPixel($i,$j,[Drawing.Color]::FromArgb($alpha, $image.GetPixel($i,$j)))
                        }
                    }
                }
            }
        }
        $image.Save($output, [Drawing.Imaging.ImageFormat]::Png)
        return ,$output.ToArray()
    } finally { $g.Dispose(); $image.Dispose(); $output.Dispose(); $wrap.Dispose() }
}
try {
    if ($Source -ne $tile) { [IO.File]::WriteAllBytes((Join-Path $project $tile), (Convert-BridgeIcon 1024 $false)) }
    $web = Convert-BridgeIcon 192 $false
    foreach ($path in 'web/icon.png','browser/icon.png','native/android/app/src/main/res/drawable-nodpi/bridge_icon.png') {
        [IO.File]::WriteAllBytes((Join-Path $project $path), $web)
    }
    $sizes = @(16,20,24,32,40,48,64,96,128,256)
    $data = [IO.MemoryStream]::new()
    $writer = [IO.BinaryWriter]::new($data)
    try {
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]$sizes.Count)
        $offset = 6 + $sizes.Count * 16
        $images = @{}
        foreach ($size in $sizes) {
            $png = Convert-BridgeIcon $size $true
            $images[$size] = $png
            $writer.Write([byte]($size % 256))
            $writer.Write([byte]($size % 256))
            $writer.Write([uint16]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([int]$png.Length)
            $writer.Write([int]$offset)
            $offset += $png.Length
        }
        foreach ($size in $sizes) { $writer.Write([byte[]]$images[$size]) }
        [IO.File]::WriteAllBytes((Join-Path $project 'IPhoneBridge.Windows/Assets/phone-bridge-preview.png'), $images[256])
        [IO.File]::WriteAllBytes((Join-Path $project 'IPhoneBridge.Windows/Assets/phone-bridge.ico'), $data.ToArray())
    } finally { $writer.Dispose(); $data.Dispose() }
} finally { $sourceImage.Dispose() }
