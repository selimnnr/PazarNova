@echo off
cd /d "%~dp0"
echo PazarNova - http://127.0.0.1:5080
dotnet run --project src/Store --urls http://127.0.0.1:5080
if errorlevel 1 pause
