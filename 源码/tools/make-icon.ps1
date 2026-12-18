# 生成 app.ico（蓝色圆角方块 + 白色盾牌 + 对勾）。需要用 Windows PowerShell 5.1 运行：
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File make-icon.ps1
# 结果写到上一级的 源码\app.ico；之后运行 编译.bat 就会用上。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-IconBitmap([int]$S) {
    $bmp = New-Object System.Drawing.Bitmap $S, $S, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # 圆角方块
    $m = [Math]::Max(0.5, $S / 32.0)
    $r = $S * 0.22
    $rect = New-Object System.Drawing.RectangleF $m, $m, ($S - 2 * $m), ($S - 2 * $m)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
    $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
    $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $top = [System.Drawing.Color]::FromArgb(255, 79, 140, 255)
    $bottom = [System.Drawing.Color]::FromArgb(255, 29, 78, 216)
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $top, $bottom, 90.0
    $g.FillPath($brush, $path)

    # 盾牌
    $shield = New-Object System.Drawing.Drawing2D.GraphicsPath
    $cx = $S * 0.5
    $shield.AddLine($cx, $S * 0.18, $S * 0.76, $S * 0.28)
    $shield.AddLine($S * 0.76, $S * 0.28, $S * 0.76, $S * 0.50)
    $shield.AddBezier($S * 0.76, $S * 0.50, $S * 0.76, $S * 0.66, $S * 0.64, $S * 0.76, $cx, $S * 0.84)
    $shield.AddBezier($cx, $S * 0.84, $S * 0.36, $S * 0.76, $S * 0.24, $S * 0.66, $S * 0.24, $S * 0.50)
    $shield.AddLine($S * 0.24, $S * 0.50, $S * 0.24, $S * 0.28)
    $shield.CloseFigure()
    $g.FillPath([System.Drawing.Brushes]::White, $shield)

    # 对勾
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 37, 99, 235)), ([Math]::Max(1.6, $S * 0.075))
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $points = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ($S * 0.375), ($S * 0.51)),
        (New-Object System.Drawing.PointF ($S * 0.465), ($S * 0.60)),
        (New-Object System.Drawing.PointF ($S * 0.635), ($S * 0.42)))
    $g.DrawLines($pen, $points)
    $g.Dispose()
    return $bmp
}

# 32 位 BMP 格式的图标数据（BITMAPINFOHEADER + 自下而上的 BGRA 像素 + 全 0 的 AND 掩码）
function Get-DibBytes($bmp) {
    $S = $bmp.Width
    $ms = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $ms
    $maskRow = [int]([Math]::Ceiling($S / 32.0) * 4)
    $w.Write([int]40); $w.Write([int]$S); $w.Write([int]($S * 2)); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]0); $w.Write([int]($S * $S * 4 + $maskRow * $S)); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
    for ($y = $S - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $S; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A)
        }
    }
    $w.Write((New-Object byte[] ($maskRow * $S)))
    $w.Flush()
    return $ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = foreach ($size in $sizes) {
    $bmp = New-IconBitmap $size
    if ($size -ge 256) {
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        , $ms.ToArray()
    } else {
        , (Get-DibBytes $bmp)
    }
    $bmp.Dispose()
}

$out = Join-Path (Split-Path -Parent $PSScriptRoot) 'app.ico'
$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $size = $sizes[$i]
    $dim = if ($size -ge 256) { 0 } else { $size }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]$images[$i].Length); $w.Write([int]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write([byte[]]$img) }
$w.Close()
"已生成 $out"
