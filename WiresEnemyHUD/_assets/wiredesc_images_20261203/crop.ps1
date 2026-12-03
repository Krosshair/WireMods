param([string]$Src, [int]$X, [int]$Y, [int]$W, [int]$H, [string]$Out, [double]$Scale = 1)
Add-Type -AssemblyName System.Drawing
$d = "C:\Program Files (x86)\Steam\userdata\1149924396\760\remote\892970\screenshots"
if (-not (Test-Path $Src)) { $Src = Join-Path $d ($Src + "_1.jpg") }
$img = [System.Drawing.Image]::FromFile($Src)
$ow = [int]($W * $Scale); $oh = [int]($H * $Scale)
$bmp = New-Object System.Drawing.Bitmap $ow, $oh
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.InterpolationMode = 'HighQualityBicubic'
$g.DrawImage($img, (New-Object System.Drawing.Rectangle 0, 0, $ow, $oh), (New-Object System.Drawing.Rectangle $X, $Y, $W, $H), 'Pixel')
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$img.Dispose()
