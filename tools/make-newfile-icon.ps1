# Renders art/newfile*.svg with headless Chrome and writes MacDockNewFile.ico (PNG-compressed ICO frames).
param([string]$Chrome = 'C:\Program Files\Google\Chrome\Application\chrome.exe')
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\.."
$work = Join-Path ([IO.Path]::GetTempPath()) 'macdock-newfile-icon'
New-Item -ItemType Directory -Force $work | Out-Null
Add-Type -AssemblyName System.Drawing
function Render([string]$Svg, [int]$Size, [string]$Out) {
    $html = Join-Path $work "render-$Size.html"
    $svgUrl = 'file:///' + ((Join-Path $root $Svg) -replace '\\', '/')
    Set-Content $html "<!doctype html><html><head><style>html,body{margin:0;background:transparent}img{display:block;width:${Size}px;height:${Size}px}</style></head><body><img src='${svgUrl}'></body></html>" -Encoding utf8
    $oldEap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    & $Chrome --headless=new --disable-gpu --hide-scrollbars --force-device-scale-factor=1 --default-background-color=00000000 "--window-size=${Size},${Size}" --virtual-time-budget=3000 "--screenshot=${Out}" ("file:///" + ($html -replace '\\', '/')) 2>$null | Out-Null
    $ErrorActionPreference = $oldEap
    if (-not (Test-Path $Out)) { throw "render failed: ${Out}" }
}
$master = Join-Path $work 'master-512.png'
$masterSmall = Join-Path $work 'master-small-512.png'
Render 'art\newfile.svg' 512 $master
Render 'art\newfile-small.svg' 512 $masterSmall
function Scale([string]$Src, [int]$Size) {
    $img = [System.Drawing.Image]::FromFile($Src)
    $bmp = New-Object System.Drawing.Bitmap $Size, $Size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.SmoothingMode = 'HighQuality'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $g.DrawImage($img, 0, 0, $Size, $Size)
    $g.Dispose(); $img.Dispose()
    return $bmp
}
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
$pngs = foreach ($n in $sizes) {
    $bmp = Scale ($(if ($n -le 32) { $masterSmall } else { $master })) $n
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($n -in 32, 48, 256) { $bmp.Save((Join-Path $work "preview-$n.png"), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
    , $ms.ToArray()
}
$ico = Join-Path $root 'MacDockNewFile.ico'
$fs = [System.IO.File]::Create($ico)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $n = $sizes[$i]
    $w.Write([byte]($(if ($n -ge 256) { 0 } else { $n }))); $w.Write([byte]($(if ($n -ge 256) { 0 } else { $n })))
    $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
'ico bytes=' + (Get-Item $ico).Length
'preview=' + (Join-Path $work 'preview-256.png')
