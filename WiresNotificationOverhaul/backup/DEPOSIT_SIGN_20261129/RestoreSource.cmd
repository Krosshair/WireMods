@echo off
copy /y "%~dp0src\CompactFormat.cs" "%~dp0..\..\src\CompactFormat.cs"
copy /y "%~dp0src\NotificationSystem.cs" "%~dp0..\..\src\NotificationSystem.cs"
copy /y "%~dp0CHANGELOG.md" "%~dp0..\..\package\CHANGELOG.md"
pause
