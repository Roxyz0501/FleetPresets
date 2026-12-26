# Rebuild the original 512 px Fleet Presets icon from vector primitives.
using namespace System.Drawing
using namespace System.Drawing.Drawing2D
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$canvas = [Bitmap]::new(512,512)
$g = [Graphics]::FromImage($canvas)
$g.SmoothingMode = 'AntiAlias'
$g.PixelOffsetMode = 'HighQuality'
function Get-Tint($hex) { [ColorTranslator]::FromHtml("#$hex") }
function Get-Ink($hex) { [SolidBrush]::new((Get-Tint $hex)) }
function Paint-Capsule($x,$y,$w,$h,$r,$color,$end='') {
    $path = [GraphicsPath]::new()
    $d = 2*$r
    $path.AddArc($x,$y,$d,$d,180,90)
    $path.AddArc(($x+$w-$d),$y,$d,$d,270,90)
    $path.AddArc(($x+$w-$d),($y+$h-$d),$d,$d,0,90)
    $path.AddArc($x,($y+$h-$d),$d,$d,90,90)
    $path.CloseFigure()
    $fill = if ($end) { [LinearGradientBrush]::new([Rectangle]::new($x,$y,$w,$h),(Get-Tint $color),(Get-Tint $end),90.0) }
            else { Get-Ink $color }
    $g.FillPath($fill,$path)
    $fill.Dispose()
    $path.Dispose()
}
function Paint-Dot($x,$y,$radius,$color) {
    $fill = Get-Ink $color
    $g.FillEllipse($fill,($x-$radius),($y-$radius),($radius*2),($radius*2))
    $fill.Dispose()
}
try {
    Paint-Capsule 0 0 512 512 98 '0C4959' '06172E'
    Paint-Capsule 9 9 494 494 90 '197E87' '092039'
    Paint-Capsule 16 16 480 480 84 '105E6C' '06182D'
    $pen = [Pen]::new((Get-Tint '2C878F'),5)
    foreach ($r in 135,176,217) { $g.DrawArc($pen,(257-$r),(256-$r),(2*$r),(2*$r),208,123) }
    $pen.Dispose()
    Paint-Dot 108 158 12 '6BD7D3'
    Paint-Dot 147 117 8 'BAF9DF'
    Paint-Dot 388 148 15 '78DED6'
    Paint-Dot 388 148 8 '0F5465'
    Paint-Dot 354 107 7 'A2F3E6'
    Paint-Capsule 225 85 33 89 16 'FFF1AA' 'E99230'
    Paint-Capsule 225 83 65 29 14 'FFF1AA' 'FFBA47'
    Paint-Capsule 271 78 24 39 10 'FFFECE' 'F0AB35'
    Paint-Capsule 187 147 121 72 26 'FFF2A7' 'E67E22'
    Paint-Capsule 88 228 93 40 17 'FFCC5D' 'E87C28'
    Paint-Capsule 64 192 38 113 19 'FFF1AC' 'F29D35'
    Paint-Capsule 106 195 345 143 71 '041F34'
    Paint-Capsule 106 183 345 143 71 'FFF8B6' 'F48B28'
    Paint-Capsule 115 192 326 112 56 'FFDD6A' 'FDB137'
    foreach ($x in 191,279,367) {
        Paint-Dot $x 252 37 'FFE095'
        Paint-Dot $x 249 35 '092D41'
        Paint-Dot $x 249 23 '4DCCD1'
        Paint-Dot ($x-7) 241 9 'DEFFF3'
    }
    Paint-Capsule 94 367 324 14 7 '55C9C5'
    Paint-Capsule 94 423 324 14 7 '55C9C5'
    foreach ($k in @(@(186,374),@(322,430))) {
        Paint-Dot $k[0] $k[1] 30 '07243A'
        Paint-Dot $k[0] $k[1] 22 'CEFFF3'
        Paint-Dot $k[0] $k[1] 10 '1F9FA6'
    }
    $canvas.Save((Join-Path $PSScriptRoot 'FleetPresets/images/icon.png'),[Imaging.ImageFormat]::Png)
} finally { $g.Dispose(); $canvas.Dispose() }
