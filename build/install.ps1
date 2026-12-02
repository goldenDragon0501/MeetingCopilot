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
Get-Process llama-server -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$target*" } | Stop-Process -Force
Copy-Item $source $target -Force
foreach ($f in "uninstall.ps1", "LICENSE", "THIRD-PARTY-NOTICES.md", "README.md") {
    Copy-Item (Join-Path $PSScriptRoot $f) $target -Force -ErrorAction SilentlyContinue
}
# Native libraries beside the exe (sherpa-onnx streaming speech: sherpa-onnx-c-api.dll, onnxruntime.dll).
Get-ChildItem $PSScriptRoot -Filter *.dll -ErrorAction SilentlyContinue | Copy-Item -Destination $target -Force
# Native libraries that stay beside the exe: whisper.cpp (speech) in runtimes, llama.cpp (language model) in engine.
foreach ($dir in "runtimes", "engine") {
    $src = Join-Path $PSScriptRoot $dir
    if (-not (Test-Path $src)) { continue }
    $dst = Join-Path $target $dir
    if (Test-Path $dst) { Remove-Item $dst -Recurse -Force }
    Copy-Item $src $dst -Recurse -Force
}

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
Write-Host "Start it from the Start menu (AIVoice Copilot). On first use, open Settings to download the open speech and language models."
