param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

$brandRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$pngRoot = Join-Path $brandRoot 'png'
$uiAssets = Join-Path $brandRoot '..\dotnet\src\Thalita.UI\Assets'
New-Item -ItemType Directory -Path $pngRoot -Force | Out-Null
New-Item -ItemType Directory -Path $uiAssets -Force | Out-Null

$geometry = [System.Windows.Media.Geometry]::Parse('M 48,198 L 48,58 L 92,116 L 136,58 L 136,198 M 154,58 L 218,58 M 186,58 L 186,198')
$geometry.Freeze()

function New-BrandPng {
    param([Parameter(Mandatory)][int]$Size, [Parameter(Mandatory)][string]$Path)
    $scale = ($Size * 4.0) / 256.0
    $visual = [System.Windows.Media.DrawingVisual]::new()
    $context = $visual.RenderOpen()
    $context.PushTransform([System.Windows.Media.ScaleTransform]::new($scale, $scale))
    $background = [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromRgb(23, 19, 35))
    $white = [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromRgb(245, 242, 250))
    $violet = [System.Windows.Media.LinearGradientBrush]::new(
        [System.Windows.Media.Color]::FromRgb(167, 139, 250),
        [System.Windows.Media.Color]::FromRgb(128, 100, 217),
        [System.Windows.Point]::new(0, 0), [System.Windows.Point]::new(1, 1))
    $context.DrawRoundedRectangle($background, $null, [System.Windows.Rect]::new(8, 8, 240, 240), 62, 62)
    $mPen = [System.Windows.Media.Pen]::new($white, 18)
    $mPen.StartLineCap = [System.Windows.Media.PenLineCap]::Round
    $mPen.EndLineCap = [System.Windows.Media.PenLineCap]::Round
    $mPen.LineJoin = [System.Windows.Media.PenLineJoin]::Round
    $tGeometry = [System.Windows.Media.Geometry]::Parse('M 154,58 L 218,58 M 186,58 L 186,198')
    $tGeometry.Freeze()
    $tPen = [System.Windows.Media.Pen]::new($violet, 18)
    $tPen.StartLineCap = [System.Windows.Media.PenLineCap]::Round
    $tPen.EndLineCap = [System.Windows.Media.PenLineCap]::Round
    $tPen.LineJoin = [System.Windows.Media.PenLineJoin]::Round
    $mGeometry = [System.Windows.Media.Geometry]::Parse('M 48,198 L 48,58 L 92,116 L 136,58 L 136,198')
    $mGeometry.Freeze()
    $context.DrawGeometry($null, $mPen, $mGeometry)
    $context.DrawGeometry($null, $tPen, $tGeometry)
    $context.Pop()
    $context.Close()

    $large = [System.Windows.Media.Imaging.RenderTargetBitmap]::new($Size * 4, $Size * 4, 384, 384, [System.Windows.Media.PixelFormats]::Pbgra32)
    $large.Render($visual)
    $small = [System.Windows.Media.Imaging.TransformedBitmap]::new($large, [System.Windows.Media.ScaleTransform]::new(0.25, 0.25))
    $encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($small))
    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
    try { $encoder.Save($stream) } finally { $stream.Dispose() }
}

$pngSizes = @(16, 24, 32, 48, 64, 128, 256, 512)
foreach ($size in $pngSizes) {
    New-BrandPng -Size $size -Path (Join-Path $pngRoot "MyTali-$size.png")
}

$icoSizes = @(16, 24, 32, 48, 64, 256)
$entries = foreach ($size in $icoSizes) {
    $bytes = [System.IO.File]::ReadAllBytes((Join-Path $pngRoot "MyTali-$size.png"))
    [pscustomobject]@{ Size = $size; Bytes = $bytes }
}
$offset = 6 + (16 * $entries.Count)
$icoPath = Join-Path $uiAssets 'MyTali.ico'
$stream = [System.IO.File]::Open($icoPath, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
$writer = [System.IO.BinaryWriter]::new($stream)
try {
    $writer.Write([UInt16]0)
    $writer.Write([UInt16]1)
    $writer.Write([UInt16]$entries.Count)
    foreach ($entry in $entries) {
        $dim = if ($entry.Size -eq 256) { [byte]0 } else { [byte]$entry.Size }
        $writer.Write($dim)
        $writer.Write($dim)
        $writer.Write([byte]0)
        $writer.Write([byte]0)
        $writer.Write([UInt16]1)
        $writer.Write([UInt16]32)
        $writer.Write([UInt32]$entry.Bytes.Length)
        $writer.Write([UInt32]$offset)
        $offset += $entry.Bytes.Length
    }
    foreach ($entry in $entries) { $writer.Write([byte[]]$entry.Bytes) }
    $writer.Flush()
} finally { $writer.Dispose(); $stream.Dispose() }

Write-Host "Generated transparent PNG variants and ICO: $brandRoot"
