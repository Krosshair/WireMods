param([switch]$Source)
$ErrorActionPreference = 'Stop'
if (Get-Process valheim -ErrorAction SilentlyContinue) { throw 'Close Valheim first.' }
$b = $PSScriptRoot
$d = 'C:\Users\kajet\WireMods\WiresAI'
if ($Source) {
    Copy-Item "$b\Moment.cs" "$d\src\Moment.cs" -Force
    Copy-Item "$b\CHANGELOG.md" "$d\package\CHANGELOG.md" -Force
    Copy-Item "$b\MOD_CONTEXT.md" "$d\MOD_CONTEXT.md" -Force
    (Get-Item "$d\src\Moment.cs").LastWriteTime = Get-Date
    Write-Host 'Source restored. Run Restore.cmd for the DLL.'
} else {
    $g = "$env:APPDATA\com.kesomannen.gale\valheim\profiles\Enngard\BepInEx\plugins\Wire-WiresAI\WiresAI.dll"
    foreach ($p in @(@("$b\gale.dll", $g), @("$b\package.dll", "$d\package\WiresAI.dll"))) {
        Copy-Item $p[0] "$($p[1]).new" -Force
        Move-Item "$($p[1]).new" $p[1] -Force
    }
    Write-Host 'Previous DLL restored to Gale and package.'
}
