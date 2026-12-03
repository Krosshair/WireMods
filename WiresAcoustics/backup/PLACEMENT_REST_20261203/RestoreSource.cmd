@echo off
rem Acoustics source back to before the rest of the placement update (shots, staffs, crossbow arms, creatures, tamed animals, equip, dodge, caches).
copy /y "%~dp0src\*.cs" "%~dp0..\..\src\"
copy /y "%~dp0MOD_CONTEXT.md" "%~dp0..\..\"
if not exist "%~dp0..\..\_removed" mkdir "%~dp0..\..\_removed"
if exist "%~dp0..\..\src\WeaponParts.cs" move /y "%~dp0..\..\src\WeaponParts.cs" "%~dp0..\..\_removed\WeaponParts.cs"
pause
