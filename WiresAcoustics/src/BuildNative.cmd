@echo off
setlocal
rem VCVARS set already (the GitHub build): that one
if not defined VCVARS set "VCVARS=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
call "%VCVARS%" >nul
if errorlevel 1 exit /b 1
cd /d "%~dp0native"
cl /nologo /O2 /fp:strict /arch:AVX2 /EHsc /MT /c FirAvx.cpp /Fo:FirAvx.obj
if errorlevel 1 exit /b 1
cl /nologo /O2 /fp:strict /EHsc /LD /MT Binding.cpp FirAvx.obj /link /OUT:WireNativeBinding.dll
if errorlevel 1 exit /b 1
copy /y "WireNativeBinding.dll" "%~dp0WireNativeBinding.dll" >nul
if errorlevel 1 exit /b 1