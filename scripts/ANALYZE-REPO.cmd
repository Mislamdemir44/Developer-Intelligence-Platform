@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0analyze-repo.ps1" %*
