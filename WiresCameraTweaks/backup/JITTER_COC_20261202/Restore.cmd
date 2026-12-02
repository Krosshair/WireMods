@echo off
rem Camera Tweaks DLL and package back to before the jitter-compensated CoC. Close Valheim first.
copy /y "%~dp0package\WiresCameraTweaks.dll" "%APPDATA%\com.kesomannen.gale\valheim\profiles\Enngard\BepInEx\plugins\Wire-WiresCameraTweaks\WiresCameraTweaks.dll"
copy /y "%~dp0package\*.*" "%~dp0..\..\package\"
echo Restored.
pause
