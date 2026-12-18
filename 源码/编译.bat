@echo off
rem Rebuild the program (the .exe one folder up) from the .cs files in this folder.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
pause
