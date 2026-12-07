@echo off
rem Double-click to remove the ScanJet 5200C driver package (asks for administrator rights).
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall-driver.ps1"
