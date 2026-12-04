@echo off
powershell.exe -NoProfile -Sta -ExecutionPolicy Bypass -File "%~dp0TusCapture.ps1" %*
