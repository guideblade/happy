@echo off
setlocal
if "%~1"=="" exit /b 2
set "OUT=%~f1"
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" goto missing
for /f "usebackq tokens=*" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSROOT=%%i"
if not defined VSROOT goto missing
call "%VSROOT%\Common7\Tools\VsDevCmd.bat" -arch=x64 -host_arch=x64 -no_logo
if errorlevel 1 exit /b 1
pushd "%~dp0..\src\Native" || exit /b 1
for %%i in (Guard Switch) do (
    cl.exe /nologo /std:c++20 /O2 /MT /W4 /EHsc /utf-8 /DUNICODE /D_UNICODE /guard:cf /Fo"%OUT%\%%i.obj" /Fe"%OUT%\%%i.exe" %%i.cpp /link /Brepro /SUBSYSTEM:WINDOWS /DYNAMICBASE /NXCOMPAT /CETCOMPAT
    if errorlevel 1 exit /b 1
)
cl.exe /nologo /std:c++20 /O2 /MT /W4 /EHsc /utf-8 /DUNICODE /D_UNICODE /guard:cf /LD /Fo"%OUT%\Enrollment.obj" /Fe"%OUT%\Enrollment.dll" ..\..\installer\Enrollment.cpp /link /Brepro /DYNAMICBASE /NXCOMPAT /CETCOMPAT /IMPLIB:"%OUT%\Enrollment.lib"
if errorlevel 1 exit /b 1
popd
exit /b 0

:missing
echo Install Visual Studio Build Tools with the x64 C++ workload and Windows SDK.
exit /b 1
