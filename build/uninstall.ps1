<#
.SYNOPSIS
  Removes AIVoice Copilot for the current user.
.PARAMETER RemoveData
  Also deletes settings and locally stored sessions (%APPDATA%\AIVoiceCopilot) and the stored API keys.
#>
param([switch]$RemoveData)
$ErrorActionPreference = "SilentlyContinue"
Get-Process AIVoiceCopilot | Stop-Process -Force
Remove-Item (Join-Path $env:LOCALAPPDATA "Programs\AIVoiceCopilot") -Recurse -Force
Remove-Item (Join-Path ([Environment]::GetFolderPath("Programs")) "AIVoice Copilot.lnk") -Force
Remove-Item (Join-Path ([Environment]::GetFolderPath("Desktop")) "AIVoice Copilot.lnk") -Force
if ($RemoveData) {
    Remove-Item (Join-Path $env:APPDATA "AIVoiceCopilot") -Recurse -Force
    foreach ($name in "Anthropic", "OpenAI", "Deepgram") { cmdkey /delete:"AIVoiceCopilot:$name" | Out-Null }
}
Write-Host "AIVoice Copilot removed."
