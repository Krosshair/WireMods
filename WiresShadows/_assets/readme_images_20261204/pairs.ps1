# Vanilla | modded split (Pair.cs). Shots from images\new. The number: where the split falls in the shot (of 3440 px).
$d = $PSScriptRoot
if (-not ('Pair' -as [type])) { Add-Type -Path "$d\Pair.cs" -ReferencedAssemblies System.Drawing }
function Get-R($x,$y,$w,$h) { New-Object System.Drawing.Rectangle $x,$y,$w,$h }
[Pair]::Make('basementvanilla', 'basementmodded', 'Vanilla', "Wire's Shadows", 1720, "$d\split_basement_2.jpg")
[Pair]::Make('upstairsvanilla', 'upstairsmodded', 'Vanilla', "Wire's Shadows", 1720, "$d\split_upstairs_2.jpg")
[Pair]::Make('offnature', 'onnature', 'Vanilla', "Wire's Shadows", 1720, "$d\split_nature_2.jpg")
[Pair]::Grid('eitrlookoff', 'eitrlookon', 'Vanilla', "Wire's Shadows", @((Get-R 1160 940 560 420), (Get-R 300 400 640 480)), "$d\closeup_ao_2.jpg")
[Pair]::Make('toonon', 'toonoff', 'Toon steps', 'Smooth shading', 1497, "$d\split_smooth_door_2.jpg")
