$d = $PSScriptRoot
if (-not ('Comp' -as [type])) { Add-Type -Path "$d\Comp.cs" -ReferencedAssemblies System.Drawing }
$W = [System.Drawing.Color]::White
$Soft = [System.Drawing.Color]::FromArgb(255, 222, 214, 196)
$Good = [System.Drawing.Color]::FromArgb(255, 150, 214, 120)
function Get-Rect($x,$y,$w,$h) { New-Object System.Drawing.Rectangle $x,$y,$w,$h }
function Get-RectF($x,$y,$w,$h) { New-Object System.Drawing.RectangleF $x,$y,$w,$h }
# Crops start below the benchmark text in the top left of both shots.
$c = New-Object Comp 2560, 1120, '20261204215928', (Get-Rect 400 130 2640 1310), 120
$y = 130; $h = 620; $pw = $h * 2400 / 1310; $gap = 80; $x = (2560 - 2 * $pw - $gap) / 2
# Numbers: the benchmark's mod against Valheim (the mod switched off), 2026-12-09, RTX 4090, i5-13600KF, 3440x1440.
$panels = @(
  @('20261204215928', (Get-Rect 520 130 2400 1310), 'Inside a base', '75 fps, Valheim 62 fps', '+13 fps, 2.8 ms faster'),
  @('20261204215803', (Get-Rect 1040 130 2400 1310), 'Outside', '80 fps, Valheim 68 fps', '+12 fps, 2.2 ms faster'))
foreach ($p in $panels) {
  $c.Panel($p[0], $p[1], (Get-RectF $x $y $pw $h))
  $c.Text($p[2], $x + $pw / 2, $y + $h + 36, 56, 1, $W, $true) | Out-Null
  $c.Text($p[3], $x + $pw / 2, $y + $h + 108, 40, 1, $Soft, $false) | Out-Null
  $c.Text($p[4], $x + $pw / 2, $y + $h + 168, 44, 1, $Good, $true) | Out-Null
  $x += $pw + $gap
}
$c.Text("RTX 4090, i5-13600KF, 3440x1440. 'Valheim' is the mod switched off, not a complete vanilla install.", 1280, 1060, 28, 1, $Soft, $false) | Out-Null
$c.Save("$d\performance.jpg", 90)
