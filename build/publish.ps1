<#
.SYNOPSIS
  Builds the Windows x64 distribution of AIVoice Copilot and packages it as a zip.

.DESCRIPTION
  Produces a self-contained, single-file AIVoiceCopilot.exe (no .NET installation needed on the target PC),
  copies install.ps1 / uninstall.ps1 / README next to it, and zips everything into artifacts\.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\publish.ps1
#>
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content "$root\src\AIVoiceCopilot.App\AIVoiceCopilot.App.csproj")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$out = Join-Path $root "artifacts\AIVoiceCopilot-$version-$Runtime"
$zip = "$out.zip"

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }

dotnet publish "$root\src\AIVoiceCopilot.App\AIVoiceCopilot.App.csproj" `
    -c $Configuration -r $Runtime --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none `
    -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

Copy-Item "$PSScriptRoot\install.ps1", "$PSScriptRoot\uninstall.ps1" $out
Copy-Item "$root\README.md" $out
Compress-Archive -Path "$out\*" -DestinationPath $zip
$exe = Get-Item "$out\AIVoiceCopilot.exe"
"Published {0} ({1:N1} MB)" -f $exe.FullName, ($exe.Length / 1MB)
"Package   {0} ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB)
