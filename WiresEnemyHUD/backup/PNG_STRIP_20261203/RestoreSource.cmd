@echo off
rem Enemy HUD icon PNGs back to before the metadata strip.
copy /y "%~dp0src\Assets\*.png" "%~dp0..\..\src\Assets\"
pause
