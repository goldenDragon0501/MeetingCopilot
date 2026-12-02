<#
.SYNOPSIS
  Removes AIVoice Copilot for the current user.
.PARAMETER RemoveData
  Also deletes settings and locally stored sessions (%APPDATA%\AIVoiceCopilot), stored keys, and the downloaded
  open models and engine (%LOCALAPPDATA%\AIVoiceCopilot).
#>
param([switch]$RemoveData)
$ErrorActionPreference = "SilentlyContinue"
$target = Join-Path $env:LOCALAPPDATA "Programs\AIVoiceCopilot"
Get-Process AIVoiceCopilot | Stop-Process -Force
Get-Process llama-server | Where-Object { $_.Path -like "$target*" -or $_.Path -like "$env:LOCALAPPDATA\AIVoiceCopilot*" } | Stop-Process -Force
Remove-Item $target -Recurse -Force
Remove-Item (Join-Path ([Environment]::GetFolderPath("Programs")) "AIVoice Copilot.lnk") -Force
Remove-Item (Join-Path ([Environment]::GetFolderPath("Desktop")) "AIVoice Copilot.lnk") -Force
if ($RemoveData) {
    Remove-Item (Join-Path $env:APPDATA "AIVoiceCopilot") -Recurse -Force
    Remove-Item (Join-Path $env:LOCALAPPDATA "AIVoiceCopilot") -Recurse -Force
    # Keys from this version and from 0.1.x.
    foreach ($name in "AIServer", "Anthropic", "OpenAI", "Deepgram") { cmdkey /delete:"AIVoiceCopilot:$name" | Out-Null }
}
Write-Host "AIVoice Copilot removed."
