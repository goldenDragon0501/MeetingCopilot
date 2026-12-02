<#
.SYNOPSIS
  Installs AIVoice Copilot for the current user (no administrator rights needed).

.DESCRIPTION
  Copies AIVoiceCopilot.exe to %LOCALAPPDATA%\Programs\AIVoiceCopilot and creates Start menu and
  (optionally) desktop shortcuts. Run it from the extracted distribution folder:
    powershell -ExecutionPolicy Bypass -File .\install.ps1 [-Desktop]
#>
param([switch]$Desktop)
$ErrorActionPreference = "Stop"
$source = Join-Path $PSScriptRoot "AIVoiceCopilot.exe"
if (-not (Test-Path $source)) { throw "AIVoiceCopilot.exe not found next to install.ps1" }

$target = Join-Path $env:LOCALAPPDATA "Programs\AIVoiceCopilot"
New-Item -ItemType Directory -Force $target | Out-Null
Get-Process AIVoiceCopilot -ErrorAction SilentlyContinue | Stop-Process -Force
Copy-Item $source $target -Force
Copy-Item (Join-Path $PSScriptRoot "uninstall.ps1") $target -Force -ErrorAction SilentlyContinue

$shell = New-Object -ComObject WScript.Shell
function New-Shortcut($path) {
    $lnk = $shell.CreateShortcut($path)
    $lnk.TargetPath = Join-Path $target "AIVoiceCopilot.exe"
    $lnk.WorkingDirectory = $target
    $lnk.Description = "AIVoice Copilot - AI meeting assistant"
    $lnk.Save()
}
New-Shortcut (Join-Path ([Environment]::GetFolderPath("Programs")) "AIVoice Copilot.lnk")
if ($Desktop) { New-Shortcut (Join-Path ([Environment]::GetFolderPath("Desktop")) "AIVoice Copilot.lnk") }

Write-Host "Installed to $target"
Write-Host "Start it from the Start menu (AIVoice Copilot), then open Settings to add your API keys."
