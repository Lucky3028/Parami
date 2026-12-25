@echo off
setlocal
set "INSTALL_DIR=%LOCALAPPDATA%\Parami"
if not exist "%INSTALL_DIR%" mkdir "%INSTALL_DIR%"
xcopy "%~dp0Parami.exe" "%INSTALL_DIR%\" /D /Y /Q >nul
if not exist "%INSTALL_DIR%\Parami.exe" (
  echo Could not copy Parami.exe to %INSTALL_DIR%.
  exit /b 1
)
start "" "%INSTALL_DIR%\Parami.exe"
