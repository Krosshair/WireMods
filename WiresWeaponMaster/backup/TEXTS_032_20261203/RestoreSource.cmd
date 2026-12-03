@echo off
copy /y "%~dp0README.md" "%~dp0..\..\package\README.md"
copy /y "%~dp0CHANGELOG.md" "%~dp0..\..\package\CHANGELOG.md"
if exist "%~dp0..\..\NEXUS_DESCRIPTION.txt" move /y "%~dp0..\..\NEXUS_DESCRIPTION.txt" "%~dp0NEXUS_DESCRIPTION.new.txt"
