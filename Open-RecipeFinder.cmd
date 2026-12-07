@echo off
chcp 65001 >nul
pwsh.exe -NoProfile -File "%~dp0infra\open.ps1"
if errorlevel 1 pause
