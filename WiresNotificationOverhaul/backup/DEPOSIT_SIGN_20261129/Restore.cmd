@echo off
tasklist /FI "IMAGENAME eq Valheim.exe" | find /I "Valheim.exe" >nul && (echo Close Valheim first. & exit /b 1)
copy /y "%~dp0gale.dll" "
C:\Users\kajet\AppData\Roaming\com.kesomannen.gale\valheim\profiles\Enngard\BepInEx\plugins\Wire-WiresNotificationOverhaul\WiresNotificationOverhaul.dll
.new"
move /y "
C:\Users\kajet\AppData\Roaming\com.kesomannen.gale\valheim\profiles\Enngard\BepInEx\plugins\Wire-WiresNotificationOverhaul\WiresNotificationOverhaul.dll
.new" "
C:\Users\kajet\AppData\Roaming\com.kesomannen.gale\valheim\profiles\Enngard\BepInEx\plugins\Wire-WiresNotificationOverhaul\WiresNotificationOverhaul.dll
"
copy /y "%~dp0gale.dll" "%~dp0..\..\package\WiresNotificationOverhaul.dll.new"
move /y "%~dp0..\..\package\WiresNotificationOverhaul.dll.new" "%~dp0..\..\package\WiresNotificationOverhaul.dll"
pause
