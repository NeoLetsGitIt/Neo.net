@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0..\samples\Cook\start.ps1"
if errorlevel 1 pause
