# Renders the two notification-area icons used by the "game mode" switch (UI/DndTray.cs):
#   MacDockDndOn.ico   purple plate + white moon  = do-not-disturb is on
#   MacDockDndOff.ico  light grey plate + white moon = off (deliberately quiet, it should not shout)
# WPF draws them (no Chrome / no System.Drawing), each entry is a PNG frame inside the .ico, which is
# what Windows expects for a 32-bit icon on Windows Vista and later.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

$out = Resolve-Path "$PSScriptRoot\.."

# The crescent glyph is lopsided (the hook curls inward), so centring it on the drawing origin looks visibly
# off. Measure the bounding box of the white pixels once, then put that box centre on the plate's centre:
# what people read as "the moon is in the middle" is the outline, not the ink centroid.
$glyphFont = New-Object System.Windows.Media.Typeface('Segoe Fluent Icons, Segoe MDL2 Assets')
$glyphChar = [string][char]0xE708
$probeEm = 96.0

function Measure-GlyphBox {
    param([double]$Em)
    $box = [int][Math]::Ceiling($Em * 2.6)
    $white = New-Object System.Windows.Media.SolidColorBrush ([System.Windows.Media.Colors]::White)
    $text = New-Object System.Windows.Media.FormattedText(
        $glyphChar,
        [Globalization.CultureInfo]::InvariantCulture,
        [System.Windows.FlowDirection]::LeftToRight,
        $glyphFont,
        $Em,
        $white,
        (1.0))
    $origin = New-Object System.Windows.Point(($Em * 0.8), ($Em * 0.8))
    $visual = New-Object System.Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $dc.DrawText($text, $origin)
    $dc.Close()

    $bitmap = New-Object System.Windows.Media.Imaging.RenderTargetBitmap($box, $box, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $stride = $box * 4
    $pixels = New-Object byte[] ($stride * $box)
    $bitmap.CopyPixels($pixels, $stride, 0)

    $minX = $box; $maxX = -1; $minY = $box; $maxY = -1
    for ($y = 0; $y -lt $box; $y++) {
        $row = $y * $stride
        for ($x = 0; $x -lt $box; $x++) {
            if ($pixels[$row + $x * 4 + 3] -eq 0) { continue }
            if ($x -lt $minX) { $minX = $x }
            if ($x -gt $maxX) { $maxX = $x }
            if ($y -lt $minY) { $minY = $y }
            if ($y -gt $maxY) { $maxY = $y }
        }
    }
    if ($maxX -lt 0) { return @(0.0, 0.0) }   # font missing the glyph: fall back to no correction
    # box centre relative to the drawing origin, in em units
    $offsetX = ((($minX + $maxX) / 2.0) - $origin.X) / $Em
    $offsetY = ((($minY + $maxY) / 2.0) - $origin.Y) / $Em
    return @($offsetX, $offsetY)
}

$boxCentre = Measure-GlyphBox -Em $probeEm
$centroidX = $boxCentre[0]
$centroidY = $boxCentre[1]
Write-Output ("glyph box centre (em): {0:0.000} / {1:0.000}" -f $centroidX, $centroidY)

function Render-Png([int]$size, [string]$plate, [string]$moon, [double]$scale) {
    $s = [double]$size
    $visual = New-Object System.Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()

    $bg = New-Object System.Windows.Media.SolidColorBrush ([System.Windows.Media.ColorConverter]::ConvertFromString($plate))
    $fg = New-Object System.Windows.Media.SolidColorBrush ([System.Windows.Media.ColorConverter]::ConvertFromString($moon))
    $rect = New-Object System.Windows.Rect(0, 0, $s, $s)
    $radius = [Math]::Round($s * 0.26)
    $dc.DrawRoundedRectangle($bg, $null, $rect, $radius, $radius)

    # Moon: the glyph from Segoe Fluent Icons (U+E708 QuietHours). Geometry maths for a crescent read as a
    # ring at 16 px; a real icon glyph stays crisp at every size Windows asks for.
    $em = $s * 0.66 * $scale
    $text = New-Object System.Windows.Media.FormattedText(
        $glyphChar,
        [Globalization.CultureInfo]::InvariantCulture,
        [System.Windows.FlowDirection]::LeftToRight,
        $glyphFont,
        $em,
        $fg,
        (1.0))
    # centroid of the glyph at this em, then put it on the plate's centre
    $at = New-Object System.Windows.Point(
        ($s / 2 - $centroidX * $em),
        ($s / 2 - $centroidY * $em))
    $dc.DrawText($text, $at)
    $dc.Close()

    $bitmap = New-Object System.Windows.Media.Imaging.RenderTargetBitmap($size, $size, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = New-Object System.IO.MemoryStream
    $encoder.Save($stream)
    return $stream.ToArray()
}

function Write-Ico([string]$path, [int[]]$sizes, [string]$plate, [string]$moon, [double]$scale) {
    $frames = foreach ($size in $sizes) {
        [pscustomobject]@{ Size = $size; Bytes = (Render-Png $size $plate $moon $scale) }
    }
    $count = @($frames).Count
    $header = [byte[]](0, 0, 1, 0, [byte]$count, 0)
    $offset = 6 + 16 * $count
    $entries = New-Object System.Collections.Generic.List[byte]
    foreach ($frame in $frames) {
        $dim = if ($frame.Size -ge 256) { 0 } else { $frame.Size }
        $entries.AddRange([byte[]]([byte]$dim, [byte]$dim, 0, 0))
        $entries.AddRange([BitConverter]::GetBytes([uint16]1))
        $entries.AddRange([BitConverter]::GetBytes([uint16]32))
        $entries.AddRange([BitConverter]::GetBytes([uint32]$frame.Bytes.Length))
        $entries.AddRange([BitConverter]::GetBytes([uint32]$offset))
        $offset += $frame.Bytes.Length
    }
    $all = New-Object System.Collections.Generic.List[byte]
    $all.AddRange($header)
    $all.AddRange($entries)
    foreach ($frame in $frames) { $all.AddRange([byte[]]$frame.Bytes) }
    [IO.File]::WriteAllBytes($path, $all.ToArray())
    Write-Output ("wrote {0} ({1} bytes, {2} frames)" -f $path, $all.Count, $count)
}

$sizes = @(16, 20, 24, 32, 40, 48, 64)
Write-Ico (Join-Path $out 'MacDockDndOn.ico') $sizes '#5B4BC4' '#FFFFFF' 1.0
Write-Ico (Join-Path $out 'MacDockDndOff.ico') $sizes '#C6C6CC' '#FFFFFF' 0.9
