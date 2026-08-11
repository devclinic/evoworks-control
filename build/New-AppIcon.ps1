[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$OutputPath
)

$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing

function New-RoundedRectanglePath {
    param(
        [System.Drawing.RectangleF]$Bounds,
        [single]$Radius
    )

    $diameter = $Radius * 2
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $path.AddArc($Bounds.X, $Bounds.Y, $diameter, $diameter, 180, 90)
    $path.AddArc($Bounds.Right - $diameter, $Bounds.Y, $diameter, $diameter, 270, 90)
    $path.AddArc($Bounds.Right - $diameter, $Bounds.Bottom - $diameter, $diameter, $diameter, 0, 90)
    $path.AddArc($Bounds.X, $Bounds.Bottom - $diameter, $diameter, $diameter, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-IconBitmap {
    param([int]$Size)

    $bitmap = [System.Drawing.Bitmap]::new($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)

    try {
        $graphics.Clear([System.Drawing.Color]::Transparent)
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

        $pad = $Size * 0.047
        $corner = $Size * 0.20
        $surfaceBounds = [System.Drawing.RectangleF]::new([single]$pad, [single]$pad, [single]($Size - ($pad * 2)), [single]($Size - ($pad * 2)))
        $surface = New-RoundedRectanglePath -Bounds $surfaceBounds -Radius $corner
        $surfaceBrush = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
            [System.Drawing.PointF]::new(0, 0),
            [System.Drawing.PointF]::new($Size, $Size),
            ([System.Drawing.Color]::FromArgb(255, 23, 35, 52)),
            ([System.Drawing.Color]::FromArgb(255, 9, 16, 25)))
        $borderPen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, 43, 66, 88), [single][Math]::Max(1, $Size * 0.03))

        try {
            $graphics.FillPath($surfaceBrush, $surface)
            $graphics.DrawPath($borderPen, $surface)
        }
        finally {
            $borderPen.Dispose()
            $surfaceBrush.Dispose()
            $surface.Dispose()
        }

        $accentBrush = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
            [System.Drawing.PointF]::new([single]($Size * 0.26), [single]($Size * 0.22)),
            [System.Drawing.PointF]::new([single]($Size * 0.74), [single]($Size * 0.78)),
            ([System.Drawing.Color]::FromArgb(255, 93, 249, 208)),
            ([System.Drawing.Color]::FromArgb(255, 33, 200, 246)))
        try {
            $x = $Size * 0.30
            $top = $Size * 0.23
            $bar = [Math]::Max(1, $Size * 0.12)
            $height = $Size * 0.52
            $right = $Size * 0.74
            $middle = $Size * 0.44
            $bottom = $Size * 0.65

            $graphics.FillRectangle($accentBrush, $x, $top, $bar, $height)
            $graphics.FillRectangle($accentBrush, $x + ($bar * 0.80), $top, $right - $x - ($bar * 0.80), $bar)
            $graphics.FillRectangle($accentBrush, $x + ($bar * 0.80), $middle, ($right - $x) * 0.78, $bar)
            $graphics.FillRectangle($accentBrush, $x + ($bar * 0.80), $bottom, $right - $x - ($bar * 0.80), $bar)

            $underlineY = $Size * 0.75
            $underlinePen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(105, 255, 255, 255), [single][Math]::Max(1, $Size * 0.045))
            $underlinePen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
            $underlinePen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
            try { $graphics.DrawLine($underlinePen, $x, $underlineY, $right, $underlineY) }
            finally { $underlinePen.Dispose() }
        }
        finally {
            $accentBrush.Dispose()
        }

        return $bitmap
    }
    finally {
        $graphics.Dispose()
    }
}

function Convert-BitmapToIconImage {
    param([System.Drawing.Bitmap]$Bitmap)

    $width = $Bitmap.Width
    $height = $Bitmap.Height
    $xorStride = $width * 4
    $andStride = [int]([Math]::Ceiling($width / 32.0) * 4)
    $andBytes = $andStride * $height
    $imageSize = 40 + ($xorStride * $height) + $andBytes
    $stream = New-Object System.IO.MemoryStream
    $writer = New-Object System.IO.BinaryWriter($stream)

    try {
        # BITMAPINFOHEADER. ICO DIBs store pixels bottom-up and report XOR+AND height.
        $writer.Write([int]40)
        $writer.Write([int]$width)
        $writer.Write([int]($height * 2))
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]0)
        $writer.Write([int]($xorStride * $height))
        $writer.Write([int]0)
        $writer.Write([int]0)
        $writer.Write([int]0)
        $writer.Write([int]0)

        for ($y = $height - 1; $y -ge 0; $y--) {
            for ($x = 0; $x -lt $width; $x++) {
                $colour = $Bitmap.GetPixel($x, $y)
                $writer.Write([byte]$colour.B)
                $writer.Write([byte]$colour.G)
                $writer.Write([byte]$colour.R)
                $writer.Write([byte]$colour.A)
            }
        }

        # A fully transparent pixel is masked; alpha covers modern Windows while the
        # mask keeps the icon legible in older shell surfaces.
        $row = [byte[]]::new($andStride)
        for ($y = $height - 1; $y -ge 0; $y--) {
            [Array]::Clear($row, 0, $row.Length)
            for ($x = 0; $x -lt $width; $x++) {
                if ($Bitmap.GetPixel($x, $y).A -eq 0) {
                    $byteIndex = [int][Math]::Floor($x / 8.0)
                    $row[$byteIndex] = $row[$byteIndex] -bor (0x80 -shr ($x % 8))
                }
            }
            $writer.Write($row)
        }

        return @{ Bytes = $stream.ToArray(); Size = $imageSize }
    }
    finally {
        $writer.Dispose()
        $stream.Dispose()
    }
}

$targetDirectory = Split-Path -Parent $OutputPath
if (-not [string]::IsNullOrWhiteSpace($targetDirectory)) {
    New-Item -ItemType Directory -Path $targetDirectory -Force | Out-Null
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$images = @()
foreach ($size in $sizes) {
    $bitmap = New-IconBitmap -Size $size
    try { $images += (Convert-BitmapToIconImage -Bitmap $bitmap) }
    finally { $bitmap.Dispose() }
}

$iconStream = New-Object System.IO.MemoryStream
$iconWriter = New-Object System.IO.BinaryWriter($iconStream)
try {
    $iconWriter.Write([uint16]0)
    $iconWriter.Write([uint16]1)
    $iconWriter.Write([uint16]$images.Count)

    $offset = 6 + (16 * $images.Count)
    for ($index = 0; $index -lt $images.Count; $index++) {
        $size = $sizes[$index]
        $iconWriter.Write([byte]$(if ($size -eq 256) { 0 } else { $size }))
        $iconWriter.Write([byte]$(if ($size -eq 256) { 0 } else { $size }))
        $iconWriter.Write([byte]0)
        $iconWriter.Write([byte]0)
        $iconWriter.Write([uint16]1)
        $iconWriter.Write([uint16]32)
        $iconWriter.Write([int]$images[$index].Bytes.Length)
        $iconWriter.Write([int]$offset)
        $offset += $images[$index].Bytes.Length
    }

    foreach ($image in $images) { $iconWriter.Write($image.Bytes) }
    [System.IO.File]::WriteAllBytes($OutputPath, $iconStream.ToArray())
}
finally {
    $iconWriter.Dispose()
    $iconStream.Dispose()
}
