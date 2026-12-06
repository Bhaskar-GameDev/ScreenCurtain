@echo off
setlocal
cd /d "%~dp0"

rem ---- Check that the .NET SDK (not only the runtime) is installed ----
set HASSDK=
for /f "delims=" %%i in ('dotnet --list-sdks 2^>nul') do set HASSDK=1
if not defined HASSDK (
  echo.
  echo The .NET SDK was not found on this computer.
  echo Install the ".NET SDK" for Windows x64 ^(version 8 or newer^) from
  echo https://dotnet.microsoft.com/download  and then run build.bat again.
  echo.
  pause
  exit /b 1
)

set PUBLISHARGS=-c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=embedded -o publish

echo.
echo Building ScreenCurtain.exe ...
echo The first build downloads components from Microsoft and can take a few minutes.
echo.

dotnet publish ScreenCurtain.csproj %PUBLISHARGS% > build-log.txt 2>&1
if not errorlevel 1 goto :success

echo The normal build did not succeed. Trying the compatibility build
echo ^(Mode 2 then uses the older screen-capture method^) ...
echo.
copy /y build-log.txt build-log-first-attempt.txt > nul

dotnet publish ScreenCurtain.csproj %PUBLISHARGS% -p:UseWgc=false > build-log.txt 2>&1
if not errorlevel 1 goto :compat

echo.
echo BUILD FAILED.
echo Please send these two files from this folder to Claude:
echo   build-log-first-attempt.txt
echo   build-log.txt
echo.
findstr /c:"error" build-log.txt
echo.
pause
exit /b 1

:compat
echo.
echo Done ^(compatibility build^). Your app is here:
echo   %~dp0publish\ScreenCurtain.exe
echo.
echo It works, but please send build-log-first-attempt.txt to Claude so the
echo normal build can be fixed.
echo.
pause
exit /b 0

:success
echo Done. Your app is here:
echo   %~dp0publish\ScreenCurtain.exe
echo.
pause
exit /b 0
