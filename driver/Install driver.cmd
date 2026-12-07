@echo off
rem Double-click to install the ScanJet 5200C driver package (asks for administrator rights).
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-driver.ps1"
