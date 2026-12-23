@echo off
rem Buduje WG-Frog-start.exe. Potrzebne sa Visual Studio Build Tools z C++. Gotowy plik jest w repozytorium,
rem wiec robi sie to tylko po zmianie start.c.
setlocal
cd /d "%~dp0"
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set VS=%%i
if not defined VS echo [BLAD] Brak narzedzi C++ & exit /b 1
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
rc /nologo /c65001 /fo start.res start.rc || exit /b 1
cl /nologo /utf-8 /W4 /WX /O1 /GS /guard:cf /MT /Brepro start.c start.res /Fe:WG-Frog-start.exe /link /SUBSYSTEM:WINDOWS /DYNAMICBASE /HIGHENTROPYVA /CETCOMPAT /guard:cf /Brepro kernel32.lib userenv.lib || exit /b 1
del start.res start.obj
