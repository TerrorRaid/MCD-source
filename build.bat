@echo off
rem Builds and tests Mod Conflict Detector, then publishes single-file EXEs to .\publish
rem (they run without installing .NET). Requires the .NET 8 SDK:
rem https://dotnet.microsoft.com/download/dotnet/8.0

setlocal
cd /d "%~dp0"

echo === Running tests ===
dotnet test tests\Mcd.Tests -c Release || goto :fail

echo === Publishing ModConflictDetector.exe (desktop app) ===
dotnet publish src\Mcd.App -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:EnableCompressionInSingleFile=true -p:DebugType=none ^
  -o publish || goto :fail

echo === Publishing mcd-cli.exe (command line) ===
dotnet publish src\Mcd.Cli -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none ^
  -o publish || goto :fail

echo.
echo Done. Start publish\ModConflictDetector.exe
exit /b 0

:fail
echo.
echo BUILD FAILED - copy the errors above and send them over.
exit /b 1
