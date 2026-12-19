@echo off
rem Double-click me. Installs the Revit MCP add-in and server, and adds it to Claude Desktop.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1"
echo.
pause
