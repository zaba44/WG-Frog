@echo off
chcp 65001 >nul
title Build - WG-Frog
cd /d "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 goto no_dotnet

:menu
cls
echo ========================================
echo    BUILD - WG-Frog
echo ========================================
echo.
echo    [1] Lite, needs .NET         / Lite, wymaga .NET
echo    [2] Standalone x64           / Samodzielna x64
echo    [3] Standalone x86           / Samodzielna x86
echo    [4] Standalone arm64         / Samodzielna arm64
echo    [5] All standalone           / Wszystkie samodzielne
echo    [6] Everything               / Wszystko
echo    [7] Installer x64            / Instalator x64
echo    [8] Tests                    / Testy
echo    [0] Exit                     / Wyjscie
echo.
set "choice="
set /p "choice=Choose / Wybierz: "
if "%choice%"=="1" goto lite
if "%choice%"=="2" goto b_x64
if "%choice%"=="3" goto b_x86
if "%choice%"=="4" goto b_arm64
if "%choice%"=="5" goto all_standalone
if "%choice%"=="6" goto everything
if "%choice%"=="7" goto installer
if "%choice%"=="8" goto tests
if "%choice%"=="0" goto end
goto menu

:lite
call :clean
echo.
echo [*] Building the lite version...
dotnet publish FrogVXLAN.csproj -c Release --self-contained false -o output\lite
if errorlevel 1 goto failed
goto done

:b_x64
call :clean
call :build win-x64 x64
if errorlevel 1 goto failed
goto done

:b_x86
call :clean
call :build win-x86 x86
if errorlevel 1 goto failed
goto done

:b_arm64
call :clean
call :build win-arm64 arm64
if errorlevel 1 goto failed
goto done

:all_standalone
call :clean
call :build win-x64 x64
if errorlevel 1 goto failed
call :build win-x86 x86
if errorlevel 1 goto failed
call :build win-arm64 arm64
if errorlevel 1 goto failed
goto done

:everything
call :clean
echo.
echo [*] Building the lite version...
dotnet publish FrogVXLAN.csproj -c Release --self-contained false -o output\lite
if errorlevel 1 goto failed
call :build win-x64 x64
if errorlevel 1 goto failed
call :build win-x86 x86
if errorlevel 1 goto failed
call :build win-arm64 arm64
if errorlevel 1 goto failed
goto done

:installer
if not exist "%ProgramFiles%\Inno Setup 7\ISCC.exe" goto no_inno
call :clean
call :build win-x64 x64 output\installer-program "-p:ForInstaller=true"
if errorlevel 1 goto failed
"%ProgramFiles%\Inno Setup 7\ISCC.exe" /Qp Installer\setup.iss
if errorlevel 1 goto failed
goto done

:tests
call :clean
echo.
echo [*] Running the tests...
dotnet test Tests\FrogVXLAN.Tests.csproj
if errorlevel 1 goto failed
goto done

:done
call :clean
echo.
echo [OK] Done, see the output folder / Gotowe, programy sa w folderze output
echo.
pause
goto menu

:failed
call :clean
echo.
echo [ERROR] Failed, scroll up for details / Nie powiodlo sie, szczegoly sa wyzej
echo.
pause
goto menu

:no_dotnet
echo.
echo [ERROR] .NET SDK not found / Nie znaleziono .NET SDK
echo Download it from https://dotnet.microsoft.com/download
echo.
pause
goto end

:no_inno
echo.
echo [ERROR] Inno Setup 7 not found / Nie znaleziono Inno Setup 7
echo Download it from https://jrsoftware.org/isdl.php
echo.
pause
goto menu

:build
echo.
echo [*] Building the standalone version %~2...
set "folder=%~3"
if not defined folder set "folder=output\standalone\%~2"
dotnet publish FrogVXLAN.csproj -c Release -r %~1 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none %4 -o "%folder%"
if errorlevel 1 exit /b 1
exit /b 0

:clean
if exist bin rmdir /s /q bin
if exist obj rmdir /s /q obj
if exist Tests\bin rmdir /s /q Tests\bin
if exist Tests\obj rmdir /s /q Tests\obj
exit /b 0

:end
