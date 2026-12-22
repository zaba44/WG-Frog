@echo off
chcp 65001 >nul
title Build - WG-Frog
cd /d "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 goto brak_dotnet

:menu
cls
echo ========================================
echo    BUILD - WG-Frog
echo ========================================
echo.
echo    [1] Wersja lite - mala, wymaga .NET
echo    [2] Samodzielna x64
echo    [3] Samodzielna x86
echo    [4] Samodzielna arm64
echo    [5] Wszystkie samodzielne
echo    [6] Wszystko
echo    [7] Testy
echo    [0] Wyjscie
echo.
set "wybor="
set /p wybor=Wybierz opcje:
if "%wybor%"=="1" goto lite
if "%wybor%"=="2" goto b_x64
if "%wybor%"=="3" goto b_x86
if "%wybor%"=="4" goto b_arm64
if "%wybor%"=="5" goto wszystkie
if "%wybor%"=="6" goto calosc
if "%wybor%"=="7" goto testy
if "%wybor%"=="0" goto koniec
goto menu

:lite
call :czysc
echo.
echo [*] Buduje wersje lite...
dotnet publish FrogVXLAN.csproj -c Release --self-contained false -o output\lite
if errorlevel 1 goto blad
goto gotowe

:b_x64
call :czysc
call :buduj win-x64 x64
if errorlevel 1 goto blad
goto gotowe

:b_x86
call :czysc
call :buduj win-x86 x86
if errorlevel 1 goto blad
goto gotowe

:b_arm64
call :czysc
call :buduj win-arm64 arm64
if errorlevel 1 goto blad
goto gotowe

:wszystkie
call :czysc
call :buduj win-x64 x64
if errorlevel 1 goto blad
call :buduj win-x86 x86
if errorlevel 1 goto blad
call :buduj win-arm64 arm64
if errorlevel 1 goto blad
goto gotowe

:calosc
call :czysc
echo.
echo [*] Buduje wersje lite...
dotnet publish FrogVXLAN.csproj -c Release --self-contained false -o output\lite
if errorlevel 1 goto blad
call :buduj win-x64 x64
if errorlevel 1 goto blad
call :buduj win-x86 x86
if errorlevel 1 goto blad
call :buduj win-arm64 arm64
if errorlevel 1 goto blad
goto gotowe

:testy
call :czysc
echo.
echo [*] Uruchamiam testy...
dotnet test Testy\FrogVXLAN.Testy.csproj
if errorlevel 1 goto blad
goto gotowe

:gotowe
call :czysc
echo.
echo [OK] Gotowe. Programy sa w folderze output
echo.
pause
goto menu

:blad
call :czysc
echo.
echo [BLAD] Nie powiodlo sie. Przewin w gore po szczegoly.
echo.
pause
goto menu

:brak_dotnet
echo.
echo [BLAD] Nie znaleziono .NET SDK.
echo Pobierz go ze strony https://dotnet.microsoft.com/download
echo.
pause
goto koniec

:buduj
echo.
echo [*] Buduje wersje samodzielna %~2...
dotnet publish FrogVXLAN.csproj -c Release -r %~1 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o output\standalone\%~2
if errorlevel 1 exit /b 1
exit /b 0

:czysc
if exist bin rmdir /s /q bin
if exist obj rmdir /s /q obj
if exist Testy\bin rmdir /s /q Testy\bin
if exist Testy\obj rmdir /s /q Testy\obj
exit /b 0

:koniec
