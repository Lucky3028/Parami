@echo off
setlocal
dotnet publish "%~dp0..\Parami.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
if errorlevel 1 exit /b %errorlevel%
copy /Y "%~dp0launch.bat" "%~dp0..\bin\Release\net10.0-windows\win-x64\publish\launch.bat" >nul
if errorlevel 1 exit /b %errorlevel%
echo.
echo Launcher: %~dp0..\bin\Release\net10.0-windows\win-x64\publish\launch.bat
echo EXE: %~dp0..\bin\Release\net10.0-windows\win-x64\publish\Parami.exe
