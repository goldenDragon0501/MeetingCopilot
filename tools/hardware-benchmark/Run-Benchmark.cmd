@echo off
rem Double-click to measure AIVoice Copilot's local answer speed on this computer (about 2-5 minutes).
rem Close AIVoice Copilot first. The report is saved on your Desktop in the folder AIVoiceCopilot-benchmark.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Measure-AIVoiceCopilot.ps1" %*
echo.
pause
