# Builds duck.ico from the brand duck (duck-head.svg). Needs Microsoft Edge.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
function Inner($name) { (Get-Content "$root\$name" -Raw) -replace '^<svg[^>]*>', '' -replace '</svg>\s*$', '' }
$charcoal = '#23262E'; $accent = '#1FF9C3'; $outline = '#2A1512'; $metal = '#C9D1DC'

# Two robot antennae; the duck goes on last, so its hair covers their feet.
$full = @"
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024"><rect x="24" y="24" width="976" height="976" rx="210" fill="$charcoal" stroke="$accent" stroke-width="48"/>
<g fill="none" stroke-linecap="round"><path d="M410 380 L310 170 M670 380 L770 170" stroke="$outline" stroke-width="52"/><path d="M410 380 L310 170 M670 380 L770 170" stroke="$metal" stroke-width="22"/></g>
<g fill="$accent" stroke="$outline" stroke-width="20"><circle cx="310" cy="170" r="40"/><circle cx="770" cy="170" r="40"/></g>
<svg x="162" y="230" width="746" height="746" viewBox="142 40 746 746">$(Inner 'duck-head.svg')</svg></svg>
"@
# The bright rim keeps the dark tile from fading into a dark taskbar.

$work = Join-Path ([IO.Path]::GetTempPath()) ('quackdroid-icon-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
Set-Content "$work\full.svg" $full
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$x = 0; $places = @{}
$imgs = foreach ($s in $sizes) {
    $places[$s] = $x
    "<img src='full.svg' style='position:absolute;left:${x}px;top:0;width:${s}px;height:${s}px'>"
    $x += $s + 8
}
Set-Content "$work\sheet.html" "<!DOCTYPE html><style>html,body{margin:0;overflow:hidden}</style>$imgs"
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
Start-Process $edge -Wait -ArgumentList '--headless=new', '--disable-gpu', '--force-device-scale-factor=1', '--default-background-color=00000000',
    "--user-data-dir=`"$work\profile`"", '--window-size=800,400', "--screenshot=`"$work\sheet.png`"", "`"file:///$($work.Replace('\','/'))/sheet.html`""

Add-Type -AssemblyName System.Drawing
$sheet = [Drawing.Bitmap]::new("$work\sheet.png")
$pngs = foreach ($s in $sizes) {
    $cut = $sheet.Clone([Drawing.Rectangle]::new($places[$s], 0, $s, $s), [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    if ($cut.GetPixel(0, 0).A -gt 40 -or $cut.GetPixel([int]($s / 2), [int]($s / 2)).A -ne 255) { throw "bad render at $s px (corner $($cut.GetPixel(0, 0)), middle $($cut.GetPixel([int]($s / 2), [int]($s / 2))))" }
    $stream = [IO.MemoryStream]::new(); $cut.Save($stream, [Drawing.Imaging.ImageFormat]::Png); $cut.Dispose()
    , $stream.ToArray()
}
$sheet.Dispose()

$ico = [IO.MemoryStream]::new(); $w = [IO.BinaryWriter]::new($ico)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $side = [byte]($sizes[$i] % 256)
    $w.Write($side); $w.Write($side); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset); $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
[IO.File]::WriteAllBytes("$root\duck.ico", $ico.ToArray())
"duck.ico written ($($sizes -join ', ') px)"
