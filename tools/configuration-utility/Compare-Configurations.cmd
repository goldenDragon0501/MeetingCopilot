@echo off
rem Double-click to compare Qwen2.5 1.5B and SmolLM3 3B, CPU thread counts and the GPU (Vulkan) on this computer.
rem About 30-60 minutes. Close AIVoice Copilot first. The report is saved on your Desktop in AIVoiceCopilot-configuration.
rem Add -Apply to write the recommended settings to the app, for example: Compare-Configurations.cmd -Apply
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Compare-Configurations.ps1" %*
echo.
pause
