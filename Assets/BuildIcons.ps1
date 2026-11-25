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
    foreach ($variant in 'WinPod', 'TrayIdle') {
        $art = New-RippleArtwork $master ($variant -eq 'TrayIdle')
        try {
            $frames = foreach ($size in 16, 20, 24, 32, 48, 64, 128, 256) {
                [pscustomobject]@{ Size = $size; Png = Get-PngFrame $art $size }
            }
            Write-Icon (Join-Path $PSScriptRoot "$variant.ico") $frames
            if ($variant -eq 'WinPod') {
                [IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'WinPod.png'), ($frames | Where-Object Size -eq 128).Png)
                Write-Icon (Join-Path $PSScriptRoot 'TrayActive.ico') $frames
            }
        } finally { $art.Dispose() }
    }
} finally { $master.Dispose() }
