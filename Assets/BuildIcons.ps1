$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-RippleArtwork([Drawing.Bitmap]$master, [bool]$idle) {
    # A square crop around the selected artwork, with the same inset on every export.
    $crop = [Drawing.Rectangle]::new(128, 154, 980, 980)
    $art = $master.Clone($crop, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $bounds = [Drawing.Rectangle]::new(0, 0, $art.Width, $art.Height)
    $data = $art.LockBits($bounds, 'ReadWrite', 'Format32bppArgb')
    try {
        $pixels = [byte[]]::new($data.Stride * $art.Height)
        [Runtime.InteropServices.Marshal]::Copy($data.Scan0, $pixels, 0, $pixels.Length)
        # Remove the source image's translucent white matte before downsampling.
        $alpha = [byte[]](0..255 | ForEach-Object { [Math]::Min(255, [Math]::Max(0, [int](($_ - 100) * 255 / 146))) })
        for ($i = 0; $i -lt $pixels.Length; $i += 4) {
            $pixels[$i + 3] = $alpha[$pixels[$i + 3]]
            if ($idle -and $pixels[$i + 3]) {
                $shade = [int](62 + 0.32 * $pixels[$i + 1])
                $pixels[$i] = $shade + 33
                $pixels[$i + 1] = $shade + 18
                $pixels[$i + 2] = $shade
            }
        }
        [Runtime.InteropServices.Marshal]::Copy($pixels, 0, $data.Scan0, $pixels.Length)
    } finally { $art.UnlockBits($data) }
    if ($idle) {
        # A hollow transmitter dot also distinguishes standby on monochrome displays.
        $graphics = [Drawing.Graphics]::FromImage($art)
        try {
            $graphics.CompositingMode = 'SourceCopy'
            $graphics.SmoothingMode = 'AntiAlias'
            $graphics.FillEllipse([Drawing.Brushes]::Transparent, 204, 621, 162, 162)
        } finally { $graphics.Dispose() }
    }
    return $art
}

function New-SetupArtwork([Drawing.Bitmap]$master) {
    $base = New-RippleArtwork $master $false
    $art = [Drawing.Bitmap]::new(980, 980, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($art)
    try {
        $graphics.SmoothingMode = 'AntiAlias'
        $graphics.InterpolationMode = 'HighQualityBicubic'
        $graphics.PixelOffsetMode = 'HighQuality'
        $graphics.Clear([Drawing.Color]::Transparent)
        $graphics.DrawImage($base, [Drawing.Rectangle]::new(24, 18, 820, 820))

        $haloBrush = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(255, 248, 250, 252))
        $haloPen = [Drawing.Pen]::new([Drawing.Color]::FromArgb(32, 15, 23, 42), 6)
        $badgeRect = [Drawing.RectangleF]::new(560, 560, 374, 374)
        $badgeBrush = [Drawing.Drawing2D.LinearGradientBrush]::new(
            $badgeRect,
            [Drawing.Color]::FromArgb(255, 22, 193, 114),
            [Drawing.Color]::FromArgb(255, 10, 138, 84),
            [Drawing.Drawing2D.LinearGradientMode]::Vertical)
        $arrowPen = [Drawing.Pen]::new([Drawing.Color]::White, 44)
        $arrowPen.StartCap = 'Round'
        $arrowPen.EndCap = 'Round'
        $arrowPen.LineJoin = 'Round'
        try {
            $graphics.FillEllipse($haloBrush, 532, 532, 430, 430)
            $graphics.DrawEllipse($haloPen, 532, 532, 430, 430)
            $graphics.FillEllipse($badgeBrush, $badgeRect)

            $graphics.DrawLine($arrowPen, 747, 656, 747, 766)
            $graphics.DrawLines($arrowPen, [Drawing.PointF[]]@(
                [Drawing.PointF]::new(694, 718),
                [Drawing.PointF]::new(747, 768),
                [Drawing.PointF]::new(800, 718)
            ))
            $graphics.DrawLine($arrowPen, 678, 834, 816, 834)
        } finally {
            $arrowPen.Dispose()
            $badgeBrush.Dispose()
            $haloPen.Dispose()
            $haloBrush.Dispose()
        }
        return $art
    } catch {
        $art.Dispose()
        throw
    } finally {
        $graphics.Dispose()
        $base.Dispose()
    }
}

function Get-PngFrame([Drawing.Bitmap]$art, [int]$size) {
    $bitmap = [Drawing.Bitmap]::new($size, $size)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $stream = [IO.MemoryStream]::new()
    try {
        $graphics.InterpolationMode = 'HighQualityBicubic'
        $graphics.PixelOffsetMode = 'HighQuality'
        $graphics.DrawImage($art, [Drawing.Rectangle]::new(0, 0, $size, $size))
        $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
        return ,$stream.ToArray()
    } finally { $stream.Dispose(); $graphics.Dispose(); $bitmap.Dispose() }
}

function Write-Icon([string]$path, $frames) {
    $writer = [IO.BinaryWriter]::new([IO.File]::Create($path))
    try {
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]$frames.Count)
        $offset = 6 + 16 * $frames.Count
        foreach ($frame in $frames) {
            $side = [byte]($frame.Size % 256)
            $writer.Write($side)
            $writer.Write($side)
            $writer.Write([uint16]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([int]$frame.Png.Length)
            $writer.Write([int]$offset)
            $offset += $frame.Png.Length
        }
        foreach ($frame in $frames) { $writer.Write([byte[]]$frame.Png) }
    } finally { $writer.Dispose() }
}

$master = [Drawing.Bitmap]::new((Join-Path $PSScriptRoot 'Ripple-master.png'))
try {
    foreach ($variant in 'AirToss', 'TrayIdle') {
        $art = New-RippleArtwork $master ($variant -eq 'TrayIdle')
        try {
            $frames = foreach ($size in 16, 20, 24, 32, 48, 64, 128, 256) {
                [pscustomobject]@{ Size = $size; Png = Get-PngFrame $art $size }
            }
            Write-Icon (Join-Path $PSScriptRoot "$variant.ico") $frames
            if ($variant -eq 'AirToss') {
                [IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'AirToss.png'), ($frames | Where-Object Size -eq 128).Png)
                Write-Icon (Join-Path $PSScriptRoot 'TrayActive.ico') $frames
            }
        } finally { $art.Dispose() }
    }

    $setupArt = New-SetupArtwork $master
    try {
        $setupFrames = foreach ($size in 16, 20, 24, 32, 48, 64, 128, 256) {
            [pscustomobject]@{ Size = $size; Png = Get-PngFrame $setupArt $size }
        }
        Write-Icon (Join-Path $PSScriptRoot 'AirTossSetup.ico') $setupFrames
    } finally { $setupArt.Dispose() }
} finally { $master.Dispose() }
