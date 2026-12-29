@echo off
title Chaos Server - Iniciando Atualizador...
setlocal
set "APP_DIR=%LOCALAPPDATA%\ChaosServerUpdater"
set "PS_SCRIPT=%APP_DIR%\ChaosServer-Launcher.ps1"
set "SCRIPT_URL=https://raw.githubusercontent.com/yoranreis/chaos-server/main/ChaosServer-Launcher.ps1"

if not exist "%APP_DIR%" mkdir "%APP_DIR%" >nul 2>&1

:: Baixa sempre a versao mais recente do script do launcher (auto-update silencioso)
curl -fsSL --connect-timeout 6 "%SCRIPT_URL%?t=%RANDOM%%RANDOM%" -o "%PS_SCRIPT%.tmp" >nul 2>&1
if exist "%PS_SCRIPT%.tmp" (
    for %%A in ("%PS_SCRIPT%.tmp") do if %%~zA GTR 2000 move /Y "%PS_SCRIPT%.tmp" "%PS_SCRIPT%" >nul 2>&1
    if exist "%PS_SCRIPT%.tmp" del /F /Q "%PS_SCRIPT%.tmp" >nul 2>&1
)

:: Fallback: se existir copia local ao lado do .bat (uso offline/primeira execucao)
if not exist "%PS_SCRIPT%" (
    if exist "%~dp0ChaosServer-Launcher.ps1" copy /Y "%~dp0ChaosServer-Launcher.ps1" "%PS_SCRIPT%" >nul 2>&1
)

if not exist "%PS_SCRIPT%" (
    echo [ERRO] Nao foi possivel baixar o atualizador do GitHub. Verifique sua internet e tente novamente.
    pause
    exit /b 1
)

start "" /B powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "%PS_SCRIPT%"
exit /b 0
