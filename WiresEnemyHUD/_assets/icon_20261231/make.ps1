# The mod icon: a one star greydwarf in its idle animation under Shieldmaiden's lights, with the nameplate built
# from Valheim's HudBase and this mod's values (PanelIcon.cs here is an adapted copy of D:\WireMods\PanelIcon).
$env:PI_POSES = 'Idle@0.4'; $env:PI_YAWS = ''; $env:PI_BOTTOM = '-129'; $env:PI_PLATE = '1.75'; $env:PI_PLATEY = '25'
& "$PSScriptRoot\panel-icon.ps1" -Time 12am -Model Greydwarf -Pitch 5 -Yaw -25 -Size 265 -NoBloom -Out "$PSScriptRoot\icon.png"
