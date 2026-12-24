$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$sourcePath = Join-Path $root "browser-logo-4477411-original (1).png"
$brandingDir = Join-Path $root "src/3rad/branding"

if (-not (Test-Path $sourcePath)) {
    throw "3rad logo was not found: $sourcePath"
}

New-Item -ItemType Directory -Force -Path $brandingDir | Out-Null

$source = [System.Drawing.Bitmap]::new($sourcePath)
try {
    # The uploaded artwork is centered on a large square canvas: the badge spans 35.3-55.3% of
    # its height and the wordmark starts at 59.5%. Crop the whole badge and stop well above the
    # wordmark, so the icon stays recognizable at 16-32 px and never repeats the product name.
    $side = [int]($source.Height * 0.21)
    $cropX = [int](($source.Width - $side) / 2)
    $cropY = [int]($source.Height * 0.348)

    $crop = [System.Drawing.Rectangle]::new($cropX, $cropY, $side, $side)
    $master = [System.Drawing.Bitmap]::new(512, 512, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $graphics = [System.Drawing.Graphics]::FromImage($master)
        try {
            $graphics.Clear([System.Drawing.Color]::Transparent)
            $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
            $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

            # The artwork is a white glyph on a transparent canvas, so it disappears on light
            # surfaces. Put a dark plate under the badge frame (coordinates follow the crop above).
            $plate = [System.Drawing.Drawing2D.GraphicsPath]::new()
            $plateBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 11, 12, 14))
            try {
                $diameter = 112
                $left = 69; $top = 24; $right = 445; $bottom = 490
                $plate.AddArc($left, $top, $diameter, $diameter, 180, 90)
                $plate.AddArc($right - $diameter, $top, $diameter, $diameter, 270, 90)
                $plate.AddArc($right - $diameter, $bottom - $diameter, $diameter, $diameter, 0, 90)
                $plate.AddArc($left, $bottom - $diameter, $diameter, $diameter, 90, 90)
                $plate.CloseFigure()
                $graphics.FillPath($plateBrush, $plate)
            }
            finally {
                $plateBrush.Dispose()
                $plate.Dispose()
            }

            $graphics.DrawImage($source, [System.Drawing.Rectangle]::new(8, 8, 496, 496), $crop, [System.Drawing.GraphicsUnit]::Pixel)
        }
        finally { $graphics.Dispose() }

        $pngPath = Join-Path $brandingDir "3rad-icon.png"
        $master.Save($pngPath, [System.Drawing.Imaging.ImageFormat]::Png)

        # Windows ICO supports PNG-compressed images, which keeps alpha and sharp edges.
        $sizes = @(16, 24, 32, 48, 64, 128, 256)
        $frames = [System.Collections.Generic.List[byte[]]]::new()
        foreach ($size in $sizes) {
            $frame = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            try {
                $g = [System.Drawing.Graphics]::FromImage($frame)
                try {
                    $g.Clear([System.Drawing.Color]::Transparent)
                    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
                    $g.DrawImage($master, [System.Drawing.Rectangle]::new(0, 0, $size, $size))
                }
                finally { $g.Dispose() }

                $stream = [System.IO.MemoryStream]::new()
                try {
                    $frame.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
                    $frames.Add($stream.ToArray())
                }
                finally { $stream.Dispose() }
            }
            finally { $frame.Dispose() }
        }

        $icoPath = Join-Path $brandingDir "3rad.ico"
        $file = [System.IO.File]::Create($icoPath)
        try {
            $writer = [System.IO.BinaryWriter]::new($file)
            try {
                $writer.Write([UInt16]0)
                $writer.Write([UInt16]1)
                $writer.Write([UInt16]$sizes.Count)
                $offset = 6 + (16 * $sizes.Count)
                for ($i = 0; $i -lt $sizes.Count; $i++) {
                    $size = $sizes[$i]
                    $writer.Write([byte]($(if ($size -eq 256) { 0 } else { $size })))
                    $writer.Write([byte]($(if ($size -eq 256) { 0 } else { $size })))
                    $writer.Write([byte]0)
                    $writer.Write([byte]0)
                    $writer.Write([UInt16]1)
                    $writer.Write([UInt16]32)
                    $writer.Write([UInt32]$frames[$i].Length)
                    $writer.Write([UInt32]$offset)
                    $offset += $frames[$i].Length
                }
                foreach ($frameData in $frames) {
                    $writer.Write($frameData)
                }
            }
            finally { $writer.Dispose() }
        }
        finally { $file.Dispose() }
    }
    finally { $master.Dispose() }
}
finally { $source.Dispose() }

Write-Host "Prepared 3rad app icon: $brandingDir"
