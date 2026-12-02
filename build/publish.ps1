<#
.SYNOPSIS
  Builds the Windows x64 distribution of AIVoice Copilot and packages it as a zip.

.DESCRIPTION
  Produces a self-contained, single-file AIVoiceCopilot.exe (no .NET installation needed on the target PC), bundles
  the pinned open-source llama.cpp engine (MIT) in engine\, copies the install scripts, README and license notices,
  and zips everything into artifacts\.

  Model weights are not bundled (they are large): the app downloads them on first use from their official,
  pinned locations (Settings -> AI / Speech), or you can copy the files into %LOCALAPPDATA%\AIVoiceCopilot\models.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\publish.ps1
#>
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [switch]$NoEngine
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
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

if (-not $NoEngine) {
    # Pinned llama.cpp build (see ModelCatalog.EngineVersion). Downloaded once and cached under artifacts\cache.
    $engineVersion = (Select-String -Path "$root\src\AIVoiceCopilot.Core\AI\ModelCatalog.cs" -Pattern 'EngineVersion = "(b\d+)"').Matches[0].Groups[1].Value
    $cache = Join-Path $root "artifacts\cache"
    New-Item -ItemType Directory -Force $cache | Out-Null
    $engineZip = Join-Path $cache "llama-$engineVersion-bin-win-cpu-x64.zip"
    if (-not (Test-Path $engineZip)) {
        Invoke-WebRequest "https://github.com/ggml-org/llama.cpp/releases/download/$engineVersion/llama-$engineVersion-bin-win-cpu-x64.zip" -OutFile $engineZip
    }
    $engineDir = Join-Path $out "engine"
    Expand-Archive $engineZip -DestinationPath $engineDir
    # Keep only what the app runs: the server, its libraries and the license files.
    Get-ChildItem $engineDir -File | Where-Object {
        $_.Extension -eq ".exe" -and $_.Name -ne "llama-server.exe" -or ($_.Name -like "*-impl.dll" -and $_.Name -ne "llama-server-impl.dll")
    } | Remove-Item -Force
    "llama.cpp $engineVersion (CPU build), MIT License - https://github.com/ggml-org/llama.cpp" | Set-Content (Join-Path $engineDir "VERSION.txt")
    Invoke-WebRequest "https://raw.githubusercontent.com/ggml-org/llama.cpp/$engineVersion/LICENSE" -OutFile (Join-Path $engineDir "LICENSE-llama.cpp.txt")
}

Copy-Item "$PSScriptRoot\install.ps1", "$PSScriptRoot\uninstall.ps1" $out
Copy-Item "$root\README.md", "$root\LICENSE", "$root\THIRD-PARTY-NOTICES.md" $out
Compress-Archive -Path "$out\*" -DestinationPath $zip
$exe = Get-Item "$out\AIVoiceCopilot.exe"
"Published {0} ({1:N1} MB)" -f $exe.FullName, ($exe.Length / 1MB)
"Package   {0} ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB)
