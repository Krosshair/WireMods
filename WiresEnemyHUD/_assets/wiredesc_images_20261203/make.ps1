param([string]$Which = 'all')
$s = "C:\Users\kajet\AppData\Local\Temp\claude\s\650486850691\scratchpad"
$out = "$s\out"; New-Item -ItemType Directory -Force $out | Out-Null
if (-not ('Comp' -as [type])) { Add-Type -Path "$s\Comp.cs" -ReferencedAssemblies System.Drawing }
$W = [System.Drawing.Color]::White
$Soft = [System.Drawing.Color]::FromArgb(255, 222, 214, 196)
$Gold = [System.Drawing.Color]::FromArgb(255, 255, 214, 120)
function Get-Rect($x,$y,$w,$h) { New-Object System.Drawing.Rectangle $x,$y,$w,$h }
function Get-RectF($x,$y,$w,$h) { New-Object System.Drawing.RectangleF $x,$y,$w,$h }

# Maps a source pixel of a panel to canvas coordinates
function Get-Map($sx, $sy, $src, $dst) { @(($dst.X + ($sx - $src.X) * $dst.Width / $src.Width), ($dst.Y + ($sy - $src.Y) * $dst.Height / $src.Height)) }

if ($Which -in 'all','hero') {
  $c = New-Object Comp 2560, 1072, '20261019163426', (Get-Rect 1700 300 1600 700), 110
  $src = Get-Rect 2350 728 200 86; $dst = Get-RectF 110 290 1200 516
  $c.Panel('20261019163426', $src, $dst)
  $lx = 1440
  $p = Get-Map 2470 767 $src $dst; $c.Line($lx - 30, 330, $p[0], $p[1])
  $c.Text('Health', $lx, 290, 64, 0, $W, $true) | Out-Null
  $c.Text('current, current/max or percent', $lx, 366, 40, 0, $Soft, $false) | Out-Null
  $p = Get-Map 2440 780 $src $dst; $c.Line($lx - 30, 560, $p[0], $p[1])
  $c.Text('Stagger countdown', $lx, 520, 64, 0, $W, $true) | Out-Null
  $c.Text('double damage until the yellow runs out', $lx, 596, 40, 0, $Soft, $false) | Out-Null
  $p = Get-Map 2500 801 $src $dst; $c.Line($lx - 30, 790, $p[0] + 22, $p[1])
  $c.Text('Resistances', $lx, 750, 64, 0, $W, $true) | Out-Null
  $c.Text('draugr shrug off fire', $lx, 826, 40, 0, $Soft, $false) | Out-Null
  $c.Save("$out\hero.jpg", 90)
}

if ($Which -in 'all','icons') {
  $c = New-Object Comp 2560, 1072, '20261021144035', (Get-Rect 1000 0 2000 900), 120
  $ic = 'C:\Users\kajet\WireMods\WiresEnemyHUD\_assets\icons_640'
  $names = @(@('blunt','Blunt'),@('slash','Slash'),@('pierce','Pierce'),@('fire','Fire'),@('frost','Frost'),@('lightning','Lightning'),@('poison','Poison'),@('spirit','Spirit'),@('pickaxe','Pickaxe'),@('chop','Chop'))
  for ($i = 0; $i -lt 10; $i++) {
    $col = [math]::Floor($i / 5); $row = $i % 5
    $x = 130 + $col * 560; $y = 110 + $row * 175
    $c.Picture("$ic\$($names[$i][0]).png", (Get-RectF $x $y 120 120))
    $c.Text($names[$i][1], $x + 160, $y + 30, 60, 0, $W, $true) | Out-Null
  }
  $c.Panel('20261021144035', (Get-Rect 1690 48 180 86), (Get-RectF 1340 90 1080 516))
  $c.Panel('20261023162132', (Get-Rect 2180 572 165 80), (Get-RectF 1340 660 720 349))
  $c.Text('In color: weak', 2110, 690, 48, 0, $W, $true) | Out-Null
  $c.Text('In gray: resists', 2110, 760, 48, 0, $Soft, $true) | Out-Null
  $c.Text('Darker: immune', 2110, 830, 48, 0, [System.Drawing.Color]::FromArgb(255,150,146,140), $true) | Out-Null
  $c.Save("$out\icons.jpg", 90)
}

if ($Which -in 'all','health') {
  $c = New-Object Comp 2560, 1072, '20261019163536', (Get-Rect 800 0 2000 900), 120
  $c.Panel('20261019163536', (Get-Rect 1290 135 860 140), (Get-RectF 230 60 2100 342))
  $c.Text('Boss HP and DPS', 1280, 420, 52, 1, $W, $true) | Out-Null
  $y = 540
  $c.Panel('20261020191820', (Get-Rect 1612 540 180 76), (Get-RectF 110 $y 720 304))
  $c.Panel('20261020174252', (Get-Rect 486 452 196 82), (Get-RectF 920 $y 720 304))
  $c.Panel('20261020184245', (Get-Rect 1380 488 192 81), (Get-RectF 1730 $y 720 304))
  $c.Text('Hit prediction', 470, 875, 52, 1, $W, $true) | Out-Null
  $c.Text('Shaman bubble', 1280, 875, 52, 1, $W, $true) | Out-Null
  $c.Text('Staff of Protection bubble', 2090, 875, 52, 1, $W, $true) | Out-Null
  $c.Save("$out\health.jpg", 90)
}

if ($Which -in 'all','status') {
  $c = New-Object Comp 2560, 1072, '20261021152854', (Get-Rect 900 200 2000 900), 120
  $c.Panel('20261023162221', (Get-Rect 106 132 420 410), (Get-RectF 110 150 600 586))
  $c.Text('Icons in item tooltips', 410, 775, 52, 1, $W, $true) | Out-Null
  $c.Panel('20261021152854', (Get-Rect 1680 570 200 105), (Get-RectF 860 70 1000 525))
  $c.Panel('20261023162132', (Get-Rect 1860 628 185 90), (Get-RectF 860 650 760 370))
  $c.Text('Burning', 1910, 250, 64, 0, $W, $true) | Out-Null
  $c.Text('damage over time,', 1910, 330, 42, 0, $Soft, $false) | Out-Null
  $c.Text('left of the bar', 1910, 380, 42, 0, $Soft, $false) | Out-Null
  $c.Text('Wet', 1670, 760, 64, 0, $W, $true) | Out-Null
  $c.Text('its icons update:', 1670, 840, 42, 0, $Soft, $false) | Out-Null
  $c.Text('now weak to frost and lightning', 1670, 890, 42, 0, $Soft, $false) | Out-Null
  $c.Save("$out\status.jpg", 90)
}
