@echo off
setlocal
set "finder=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq tokens=*" %%V in (`"%finder%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vs=%%V"
if not defined vs (
    echo Install Visual Studio C++ x64 build tools and the Windows 11 SDK.
    exit /b 1
)
call "%vs%\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1
cl /nologo /std:c++20 /EHsc /O2 /MT /LD Glass.cpp /Fo:obj\Glass.obj /Fe:obj\Luma.Glass.dll /link /IMPLIB:obj\Glass.lib windowsapp.lib dwmapi.lib CoreMessaging.lib user32.lib gdi32.lib
exit /b %errorlevel%
