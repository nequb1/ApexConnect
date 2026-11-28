param(
    [string]$OutPath = (Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) "ApexConnect.ico")
)

Add-Type -AssemblyName System.Drawing

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [float]$size
    $pad = $s * 0.06
    $rect = New-Object System.Drawing.RectangleF($pad, $pad, ($s - 2 * $pad), ($s - 2 * $pad))
    $radius = $s * 0.22

    # Rounded background path
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $radius * 2
    $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
    $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
    $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)),
        (New-Object System.Drawing.PointF($s, $s)),
        [System.Drawing.Color]::FromArgb(255, 22, 27, 36),
        [System.Drawing.Color]::FromArgb(255, 11, 15, 22)
    )
    $g.FillPath($bgBrush, $path)

    # Border glow
    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(230, 218, 41, 42), [Math]::Max(1.2, $s * 0.045))
    $g.DrawPath($borderPen, $path)

    # Apex A-Chevron
    $apexPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $pts = @(
        (New-Object System.Drawing.PointF(($s * 0.50), ($s * 0.17))),
        (New-Object System.Drawing.PointF(($s * 0.80), ($s * 0.78))),
        (New-Object System.Drawing.PointF(($s * 0.64), ($s * 0.78))),
        (New-Object System.Drawing.PointF(($s * 0.50), ($s * 0.45))),
        (New-Object System.Drawing.PointF(($s * 0.36), ($s * 0.78))),
        (New-Object System.Drawing.PointF(($s * 0.20), ($s * 0.78)))
    )
    $apexPath.AddPolygon($pts)

    $apexBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(($s * 0.5), ($s * 0.17))),
        (New-Object System.Drawing.PointF(($s * 0.5), ($s * 0.80))),
        [System.Drawing.Color]::FromArgb(255, 255, 70, 85),
        [System.Drawing.Color]::FromArgb(255, 195, 25, 32)
    )
    $g.FillPath($apexBrush, $apexPath)

    # Signal / Connection emerald node & arc in the center-bottom
    $nodeR = $s * 0.075
    $nodeBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 46, 204, 113))
    $g.FillEllipse($nodeBrush, ($s * 0.50 - $nodeR), ($s * 0.68 - $nodeR), ($nodeR * 2), ($nodeR * 2))

    if ($size -ge 24) {
        $arcPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(220, 56, 189, 248), [Math]::Max(1.5, $s * 0.04))
        $arcPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $arcPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $arcRect = New-Object System.Drawing.RectangleF(($s * 0.32), ($s * 0.53), ($s * 0.36), ($s * 0.30))
        $g.DrawArc($arcPen, $arcRect, 205, 130)
        $arcPen.Dispose()
    }

    $nodeBrush.Dispose()
    $apexBrush.Dispose()
    $apexPath.Dispose()
    $borderPen.Dispose()
    $bgBrush.Dispose()
    $path.Dispose()
    $g.Dispose()
    return $bmp
}

$sizes = @(16, 24, 32, 48, 64, 256)
$pngDatas = @()

foreach ($sz in $sizes) {
    $bmp = New-IconBitmap $sz
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngDatas += ,($ms.ToArray())
    $ms.Dispose()
    $bmp.Dispose()
}

# Build multi-size PNG-compressed ICO (supported by Vista+, WPF, and .NET csc.exe)
$outStream = New-Object System.IO.FileStream($OutPath, [System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter($outStream)

# ICONDIR header (6 bytes)
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]$sizes.Count)

$offset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $data = $pngDatas[$i]
    $w = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
    $h = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }

    $bw.Write($w)
    $bw.Write($h)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$data.Length)
    $bw.Write([uint32]$offset)
    $offset += $data.Length
}

foreach ($data in $pngDatas) {
    $bw.Write($data)
}

$bw.Flush()
$bw.Dispose()
$outStream.Dispose()

Write-Host "Icon generated: $OutPath ($((Get-Item $OutPath).Length) bytes)"
