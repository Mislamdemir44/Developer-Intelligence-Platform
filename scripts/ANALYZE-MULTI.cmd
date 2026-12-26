@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0analyze-multi.ps1" %*
