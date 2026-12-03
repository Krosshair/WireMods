@echo off
rem Acoustics source back to before the weapon animation sounds change.
copy /y "%~dp0src\*.cs" "%~dp0..\..\src\"
copy /y "%~dp0MOD_CONTEXT.md" "%~dp0..\..\"
pause
