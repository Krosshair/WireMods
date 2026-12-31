<#
.SYNOPSIS
  A mod icon: Valheim's inventory panel at a time of day, with a model from the game on it.

.EXAMPLE
  .\panel-icon.ps1 -Time 4am -Model piece_sconce -Out ..\SomeMod\package\icon.png
  .\panel-icon.ps1 -Time 7:19 -Model StaffSkeleton -Parts skull -Yaw -26 -Pitch 8 -Roll 3 -BackLight "#DC26E3"
  .\panel-icon.ps1 -Model piece_sconce -Sheet       # eight angles to pick a yaw from
  .\panel-icon.ps1 -Gradient                        # the panel at every hour
#>
param(
    [string]$Time = '7:19',      # 4am, 16:40, or a day fraction such as 0.305 (sunrise 6:00, sunset 18:00)
    [string]$Model = '',         # a prefab name in the game; empty gives the bare panel
    [string]$Parts = '',         # only the renderers whose names contain one of these (comma separated)
    [float]$Yaw = 0,
    [float]$Pitch = 8,
    [float]$Roll = 0,
    [float]$Size = 162,          # the model's longer side, in pixels of a 256 icon
    [string]$BackLight = '',     # a coloured light from behind, such as "#DC26E3"
    [string]$Weather = 'Clear',
    [int]$Canvas = 256,
    [string]$Out = '',
    [switch]$Particles,
    [switch]$NoBloom,
    [switch]$Sheet,
    [switch]$Gradient
)
$ErrorActionPreference = 'Stop'
$unity = 'D:\Unity\6000.0.85f2\Editor\Unity.exe'
$project = Join-Path $env:LOCALAPPDATA 'Temp\WirePanelIcon'

function ConvertTo-DayFraction($text) {
    $t = $text.Trim().ToLower()
    if ($t -match '^(\d{1,2})(?::(\d\d))?\s*(am|pm)?$') {
        $hour = [int]$Matches[1]; $minute = [int]$Matches[2]
        if ($Matches[3]) { $hour = $hour % 12; if ($Matches[3] -eq 'pm') { $hour += 12 } }
        return ($hour + $minute / 60.0) / 24.0
    }
    return [double]::Parse($t, [Globalization.CultureInfo]::InvariantCulture)
}

if (-not $Out) { $Out = Join-Path $PSScriptRoot $(if ($Gradient) { 'gradient.png' } elseif ($Sheet) { 'sheet.png' } else { 'icon.png' }) }
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)

# the Unity project lives in Temp and is made again if it is gone
New-Item -ItemType Directory -Force "$project\Assets\Editor", "$project\Packages" | Out-Null
$modules = 'animation', 'assetbundle', 'audio', 'imageconversion', 'particlesystem', 'physics', 'ui'
$deps = @('"com.unity.ugui":"2.0.0"') + ($modules | ForEach-Object { "`"com.unity.modules.$_`":`"1.0.0`"" })
[IO.File]::WriteAllText("$project\Packages\manifest.json", '{"dependencies":{' + ($deps -join ',') + '}}')
Copy-Item (Join-Path $PSScriptRoot 'PanelIcon.cs') "$project\Assets\Editor\PanelIcon.cs" -Force

function Invoke-PanelUnity($method) {
    $p = Start-Process $unity -Wait -PassThru -ArgumentList "-batchmode -quit -force-d3d11 -projectPath `"$project`" -executeMethod $method -logFile `"$project\unity.log`""
    if ($p.ExitCode -ne 0) { throw "Unity failed, see $project\unity.log" }
}
if (-not (Test-Path "$project\ready")) { Invoke-PanelUnity 'PanelIcon.Setup'; New-Item -ItemType File "$project\ready" | Out-Null }

$invariant = [Globalization.CultureInfo]::InvariantCulture
$settings = @{
    PI_MODE = $(if ($Gradient) { 'gradient' } elseif ($Sheet) { 'sheet' } else { '' })
    PI_TIME = (ConvertTo-DayFraction $Time).ToString($invariant)
    PI_MODEL = $Model; PI_PARTS = $Parts; PI_BACKLIGHT = $BackLight; PI_WEATHER = $Weather; PI_OUT = $Out
    PI_YAW = $Yaw.ToString($invariant); PI_PITCH = $Pitch.ToString($invariant); PI_ROLL = $Roll.ToString($invariant)
    PI_SIZE = $Size.ToString($invariant); PI_CANVAS = "$Canvas"
    PI_PARTICLES = $(if ($Particles) { '1' } else { '' }); PI_NOBLOOM = $(if ($NoBloom) { '1' } else { '' })
    PI_LOG = "$project\result.txt"
}
foreach ($k in $settings.Keys) { [Environment]::SetEnvironmentVariable($k, $settings[$k]) }
if (Test-Path "$project\result.txt") { Remove-Item "$project\result.txt" }
Invoke-PanelUnity 'PanelIcon.Run'
$result = if (Test-Path "$project\result.txt") { Get-Content "$project\result.txt" -Raw } else { "nothing ran, see $project\unity.log" }
if ($result.Trim() -ne 'done') { throw $result }
"wrote $Out"
