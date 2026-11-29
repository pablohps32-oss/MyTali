@echo off
setlocal EnableExtensions
chcp 65001 >nul
rem Project Thalita 3.0 - Launcher com privilegio minimo (least-privilege).
rem GUI e modos somente leitura executam SEM administrador; elevacao ocorre apenas nos modos mutadores.

set "THALITA=%~dp0Project_Thalita_3.0.ps1"
if not exist "%THALITA%" set "THALITA=%~dp0Project_Thalita.ps1"
if not exist "%THALITA%" (
  echo Nao encontrei Project_Thalita_3.0.ps1 nem Project_Thalita.ps1 na mesma pasta.
  pause
  exit /b 1
)

set "THALITA_ARGS=%*"
if "%~1"=="" set "THALITA_ARGS=-Modo GUI"

set "NEEDS_ADMIN=0"
echo %THALITA_ARGS% | findstr /I /R "\-Modo[ ]*\(Aplicar\|Reverter\|Reparar\|Preflight\|PurgarQuarentena\|BackupDrivers\|Capturar\|Integridade\)" >nul
if %errorlevel%==0 set "NEEDS_ADMIN=1"

if "%NEEDS_ADMIN%"=="0" (
  powershell -NoProfile -ExecutionPolicy Bypass -File "%THALITA%" %THALITA_ARGS%
  if errorlevel 1 pause
  exit /b %errorlevel%
)

net session >nul 2>&1
if %errorlevel% neq 0 (
  echo Modo administrativo solicitado. Pedindo elevacao UAC...
  powershell -NoProfile -ExecutionPolicy Bypass -Command "$a = $env:THALITA_ARGS; Start-Process powershell.exe -Verb RunAs -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-File', $env:THALITA, $a)"
  exit /b
)

powershell -NoProfile -ExecutionPolicy Bypass -File "%THALITA%" %THALITA_ARGS%
if errorlevel 1 pause
