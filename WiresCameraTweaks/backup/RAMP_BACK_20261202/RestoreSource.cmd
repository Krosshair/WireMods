@echo off
rem Lens shader (in LightRework) and the embedded bundle back to before the ramp went back.
copy /y "%~dp0WireLens.shader" "C:\Users\kajet\LightRework\Assets\Shaders\WireLens.shader"
copy /y "%~dp0wirecameratweaks.bundle" "%~dp0..\..\src\wirecameratweaks.bundle"
echo Restored. Rebuild the bundle in LightRework if you want the DLL to match.
pause
