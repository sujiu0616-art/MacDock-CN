# Renders the two notification-area icons used by the "game mode" switch (UI/DndTray.cs):
#   MacDockDndOn.ico   purple plate + white moon  = do-not-disturb is on
#   MacDockDndOff.ico  light grey plate + white moon = off (deliberately quiet, it should not shout)
# WPF draws them (no Chrome / no System.Drawing), each entry is a PNG frame inside the .ico, which is
# what Windows expects for a 32-bit icon on Windows Vista and later.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

$out = Resolve-Path "$PSScriptRoot\.."

# A filled crescent reads at 16-24 px; the Segoe Fluent "QuietHours" glyph is a thin outline and turns to mush
# at tray size (that is why the icons looked blurry). Draw the moon as geometry instead: big disc minus a
# shifted disc (CombinedGeometry/Exclude).
#
# Centring: for an asymmetric shape the outline box centre is NOT what the eye reads as "middle" - the hook
# side carries more ink, so the moon looks pushed toward the thin side. The eye balances on the ink, so the
# area centroid is what gets put on the plate's centre.
$moonProbe = 256

function Measure-MoonCentroid {
    param([int]$Size)
    $s = [double]$Size
    $r = $s * 0.32
    $cx = $s / 2.0
    $cy = $s / 2.0
    $discA = New-Object System.Windows.Media.EllipseGeometry((New-Object System.Windows.Point($cx, $cy)), $r, $r)
    $discB = New-Object System.Windows.Media.EllipseGeometry(
        (New-Object System.Windows.Point(($cx + $r * 0.62), ($cy - $r * 0.10))), ($r * 0.98), ($r * 0.98))
    $crescent = New-Object System.Windows.Media.CombinedGeometry([System.Windows.Media.GeometryCombineMode]::Exclude, $discA, $discB)

    $white = New-Object System.Windows.Media.SolidColorBrush ([System.Windows.Media.Colors]::White)
    $visual = New-Object System.Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $dc.DrawGeometry($white, $null, $crescent)
    $dc.Close()

    $bitmap = New-Object System.Windows.Media.Imaging.RenderTargetBitmap($Size, $Size, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $stride = $Size * 4
    $pixels = New-Object byte[] ($stride * $Size)
    $bitmap.CopyPixels($pixels, $stride, 0)

    $weight = 0.0
    $sumX = 0.0
    $sumY = 0.0
    for ($y = 0; $y -lt $Size; $y++) {
        $row = $y * $stride
        for ($x = 0; $x -lt $Size; $x++) {
            $alpha = $pixels[$row + $x * 4 + 3]
            if ($alpha -eq 0) { continue }
            $weight += $alpha
            $sumX += $x * $alpha
            $sumY += $y * $alpha
        }
    }
    if ($weight -eq 0) { return @(0.0, 0.0) }
    $dx = ($sumX / $weight) - $s / 2.0
    $dy = ($sumY / $weight) - $s / 2.0
    return @($dx, $dy)
}

$centroid = Measure-MoonCentroid -Size $moonProbe
$centroidX = $centroid[0] / $moonProbe
$centroidY = $centroid[1] / $moonProbe
Write-Output ("moon ink centroid offset (ratio of size): {0:0.0000} / {1:0.0000}" -f $centroidX, $centroidY)

function Render-Png([int]$size, [string]$plate, [string]$moon, [double]$scale) {
    $s = [double]$size
    $visual = New-Object System.Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()

    $bg = New-Object System.Windows.Media.SolidColorBrush ([System.Windows.Media.ColorConverter]::ConvertFromString($plate))
    $fg = New-Object System.Windows.Media.SolidColorBrush ([System.Windows.Media.ColorConverter]::ConvertFromString($moon))
    $rect = New-Object System.Windows.Rect(0, 0, $s, $s)
    $radius = [Math]::Round($s * 0.24)
    $dc.DrawRoundedRectangle($bg, $null, $rect, $radius, $radius)

    # Moon: a filled crescent whose ink centroid sits on the plate's centre.
    $r = $s * 0.32 * $scale
    $cx = $s / 2 - $centroidX * $s
    $cy = $s / 2 - $centroidY * $s
    $discA = New-Object System.Windows.Media.EllipseGeometry((New-Object System.Windows.Point($cx, $cy)), $r, $r)
    $discB = New-Object System.Windows.Media.EllipseGeometry(
        (New-Object System.Windows.Point(($cx + $r * 0.62), ($cy - $r * 0.10))), ($r * 0.98), ($r * 0.98))
    $crescent = New-Object System.Windows.Media.CombinedGeometry([System.Windows.Media.GeometryCombineMode]::Exclude, $discA, $discB)
    $dc.DrawGeometry($fg, $null, $crescent)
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

$sizes = @(16, 20, 24, 28, 32, 36, 40, 48, 64, 96, 128, 256)
Write-Ico (Join-Path $out 'MacDockDndOn.ico') $sizes '#5B4BC4' '#FFFFFF' 1.0
Write-Ico (Join-Path $out 'MacDockDndOff.ico') $sizes '#C6C6CC' '#FFFFFF' 0.86
