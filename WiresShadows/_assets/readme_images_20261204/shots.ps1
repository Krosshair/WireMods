# Plain mod-on screenshots for the README (no labels, no comparison), 2560x1072 like the old splits.
Add-Type -AssemblyName System.Drawing
$d = "C:\Users\kajet\WireMods\WiresShadows\images\new"
$pairs = @(
  @('basementmodded', 'shot_basement'), @('upstairsmodded', 'shot_upstairs'), @('showcaseimage', 'shot_showcase'),
  @('eitrlookon', 'shot_ao'), @('toonoff', 'shot_smooth'))
$enc = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
$ps = New-Object System.Drawing.Imaging.EncoderParameters 1
$ps.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 90L
foreach ($p in $pairs) {
  $src = [System.Drawing.Image]::FromFile("$d\$($p[0]).jpg")
  $b = New-Object System.Drawing.Bitmap 2560, 1072
  $g = [System.Drawing.Graphics]::FromImage($b)
  $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
  $g.DrawImage($src, (New-Object System.Drawing.Rectangle 0, 0, 2560, 1072), (New-Object System.Drawing.Rectangle 0, 0, $src.Width, $src.Height), 'Pixel')
  $b.Save("$d\$($p[1]).jpg", $enc, $ps)
  $g.Dispose(); $b.Dispose(); $src.Dispose()
  "$($p[1]): $($src.Width)x$($src.Height)"
}
