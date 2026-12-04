@echo off
rem Double-click to measure AIVoice Copilot on this computer in every call mode (about 1-2 hours).
rem Close AIVoice Copilot first. Keep the volume low: the test questions are played through the speakers.
rem The reports are saved on your Desktop in the folder AIVoiceCopilot-validation.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Run-Validation.ps1" %*
echo.
pause
