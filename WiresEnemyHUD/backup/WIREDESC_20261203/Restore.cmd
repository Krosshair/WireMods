@echo off
rem README, Nexus description and changelog back to before the wiredesc rewrite. The new images folder stays.
copy /y "%~dp0README.md" "%~dp0..\..\package\README.md"
copy /y "%~dp0CHANGELOG.md" "%~dp0..\..\package\CHANGELOG.md"
copy /y "%~dp0NEXUS_DESCRIPTION.txt" "%~dp0..\..\NEXUS_DESCRIPTION.txt"
echo Restored.
pause
