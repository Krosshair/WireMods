param([string]$Which = 'all')
$s = "C:\Users\kajet\AppData\Local\Temp\claude\s\650486850691\scratchpad"
$out = "$s\out"; New-Item -ItemType Directory -Force $out | Out-Null
if (-not ('Comp' -as [type])) { Add-Type -Path "$s\Comp.cs" -ReferencedAssemblies System.Drawing }
$W = [System.Drawing.Color]::White
$Soft = [System.Drawing.Color]::FromArgb(255, 222, 214, 196)
function Get-Rect($x,$y,$w,$h) { New-Object System.Drawing.Rectangle $x,$y,$w,$h }
function Get-RectF($x,$y,$w,$h) { New-Object System.Drawing.RectangleF $x,$y,$w,$h }
# Maps a source pixel of a panel to canvas coordinates
function Get-Map($sx, $sy, $src, $dst) { @(($dst.X + ($sx - $src.X) * $dst.Width / $src.Width), ($dst.Y + ($sy - $src.Y) * $dst.Height / $src.Height)) }
# Every crop: the nameplate's content box plus 16 px on each side (more on the short side to match a shared aspect).

if ($Which -in 'all','hero') {
  $c = New-Object Comp 2560, 1072, '20261019163426', (Get-Rect 1700 300 1600 700), 110
  $c.DX = 137
  $src = Get-Rect 2354 714 176 114; $dst = Get-RectF 110 154 1180 764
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
  # Legend and color key on the left, two nameplates of the same size stacked on the right.
  $c = New-Object Comp 2560, 1072, '20261021144035', (Get-Rect 1000 0 2000 900), 120
  $ic = 'C:\Users\kajet\WireMods\WiresEnemyHUD\_assets\icons_640\'
  $names = @(@('blunt','Blunt'),@('slash','Slash'),@('pierce','Pierce'),@('fire','Fire'),@('frost','Frost'),@('lightning','Lightning'),@('poison','Poison'),@('spirit','Spirit'),@('pickaxe','Pickaxe'),@('chop','Chop'))
  $x0 = 300; $y0 = 91
  for ($i = 0; $i -lt 10; $i++) {
    $col = [math]::Floor($i / 5); $row = $i % 5
    $x = $x0 + $col * 560; $y = $y0 + $row * 170
    $c.Picture("$ic$($names[$i][0]).png", (Get-RectF $x $y 120 120))
    $c.Text($names[$i][1], $x + 160, $y + 30, 60, 0, $W, $true) | Out-Null
  }
  $ky = $y0 + 830; $kx = $x0
  $kx += $c.Text('Color: weak', $kx, $ky, 44, 0, $W, $true).Width + 60
  $kx += $c.Text('Gray: resists', $kx, $ky, 44, 0, $Soft, $true).Width + 60
  $c.Text('Darker: immune', $kx, $ky, 44, 0, [System.Drawing.Color]::FromArgb(255,150,146,140), $true) | Out-Null
  $c.Panel('20261021144035', (Get-Rect 1685 42 187 106), (Get-RectF 1450 51 810 460))
  $c.Panel('20261023162132', (Get-Rect 2174 569 174 99), (Get-RectF 1450 561 810 460))
  $c.Save("$out\icons.jpg", 90)
}

if ($Which -in 'all','health') {
  $c = New-Object Comp 2560, 1072, '20261019163536', (Get-Rect 800 0 2000 900), 120
  $c.DX = 9
  $c.Panel('20261019163536', (Get-Rect 1299 130 841 160), (Get-RectF 90 60 2000 380))
  $c.Text('Boss HP and DPS', 1090, 460, 52, 1, $W, $true) | Out-Null
  $y = 570
  $c.Panel('20261020191820', (Get-Rect 1611 525 170 85), (Get-RectF 90 $y 620 310))
  $c.Panel('20261020174252', (Get-Rect 488 446 193 97), (Get-RectF 780 $y 620 310))
  $c.Panel('20261020184245', (Get-Rect 1388 484 176 88), (Get-RectF 1470 $y 620 310))
  $c.Panel('20261020184245', (Get-Rect 100 1005 140 380), (Get-RectF 2190 60 298 810))
  $c.Text('Hit prediction', 400, 910, 52, 1, $W, $true) | Out-Null
  $c.Text('Shaman bubble', 1090, 910, 52, 1, $W, $true) | Out-Null
  $c.Text('A friend''s bubble', 1780, 910, 52, 1, $W, $true) | Out-Null
  $c.Text('Yours', 2339, 910, 52, 1, $W, $true) | Out-Null
  $c.Save("$out\health.jpg", 90)
}

if ($Which -in 'all','status') {
  # Three panels of the same height in a row, captions underneath (like the health image).
  $c = New-Object Comp 2560, 1072, '20261021152854', (Get-Rect 900 200 2000 900), 120
  $y = 271; $h = 370
  $panels = @(
    @('20261021152854', (Get-Rect 1669 567 189 117), 'Burning', 'damage over time, left of the bar'),
    @('20261023162132', (Get-Rect 1857 622 193 101), 'Wet', 'now weak to frost and lightning'),
    @('20261023162221', (Get-Rect 110 446 230 99), 'Item tooltips', 'the same icons on your weapons'))
  $total = 0; foreach ($p in $panels) { $total += $h * $p[1].Width / $p[1].Height }
  $gap = 65; $x = (2560 - $total - $gap * 2) / 2
  foreach ($p in $panels) {
    $pw = $h * $p[1].Width / $p[1].Height
    $c.Panel($p[0], $p[1], (Get-RectF $x $y $pw $h))
    $c.Text($p[2], $x + $pw / 2, $y + $h + 36, 56, 1, $W, $true) | Out-Null
    $c.Text($p[3], $x + $pw / 2, $y + $h + 108, 40, 1, $Soft, $false) | Out-Null
    $x += $pw + $gap
  }
  $c.Save("$out\status.jpg", 90)
}
