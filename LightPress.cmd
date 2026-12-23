@echo off
setlocal
pushd "%~dp0" || exit /b 1
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy RemoteSigned -File ".\scripts\build.ps1"
if errorlevel 1 (
    echo Build failed. See README.md for troubleshooting.
    popd
    pause
    exit /b 1
)
start "" ".\dist\LightPress.exe"
popd
