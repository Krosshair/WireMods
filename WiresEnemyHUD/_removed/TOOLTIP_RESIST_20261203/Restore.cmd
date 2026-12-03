@echo off
rem Enemy HUD DLL and package back to before the tooltip resistance icons (Gale Enngard profile and package). Close Valheim first.
copy /y "%~dp0gale.dll" "%APPDATA%\com.kesomannen.galealheim\profilesnngard\BepInEx\plugins\Wire-WiresEnemyHUDnemyHudRework.dll"
copy /y "%~dp0package\*.*" "%~dp0..\..\package\"
pause
