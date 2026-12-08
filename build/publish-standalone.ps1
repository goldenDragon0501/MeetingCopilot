<#
.SYNOPSIS
  Builds ONE self-contained AIVoiceCopilot.exe with the engines and default models embedded.

.DESCRIPTION
  The result runs on a Windows 10/11 x64 PC with nothing else installed: no .NET, no Python, no engine, no models,
  no internet. It carries:
    - the app and the .NET 10 runtime (self-contained single file);
    - native speech libraries: sherpa-onnx + onnxruntime (streaming speech), whisper.cpp (fallback speech);
    - llama.cpp b12918 llama-server, CPU build (engine\) and Vulkan GPU build (engine-vulkan\), server files only;
    - default models: Qwen2.5 1.5B Instruct Q4_0 (answers), Nemotron 3.5 streaming int8 (speech, auto default),
      Zipformer English int8 (fast English speech), Whisper Base q5_1 (fallback speech);
    - license notices.
  Layout: a .NET single-file bundle (app, runtime, native speech libraries; compressed, ~0.1 GB) followed by an
  uncompressed payload with the engines and models, a JSON index (path, offset, length, SHA-256 per file) and the
  trailer "AIVCPAY1" (see src\AIVoiceCopilot.Infrastructure\Models\EmbeddedPayload.cs).
  On first launch .NET unpacks its bundle into %TEMP%\.net\AIVoiceCopilot\<hash>, and the app copies the payload into
  %LOCALAPPDATA%\AIVoiceCopilot\builtin\<id> (checking every SHA-256) behind a progress window. Later launches reuse
  both. Settings stay in %APPDATA%\AIVoiceCopilot; optional models downloaded later go to %LOCALAPPDATA%\AIVoiceCopilot.

  Model and engine sources: the files the app downloads from the pinned URLs in ModelCatalog, taken by default from
  %LOCALAPPDATA%\AIVoiceCopilot (already downloaded by the app); the models are checked against the sizes in
  ModelCatalog, and the CPU engine comes from the pinned release zip in artifacts\cache when present.

.PARAMETER Source
  Folder holding models\ and engine\ (default %LOCALAPPDATA%\AIVoiceCopilot).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\publish-standalone.ps1
#>
param(
    [string]$Source = (Join-Path $env:LOCALAPPDATA "AIVoiceCopilot")
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content "$root\src\AIVoiceCopilot.App\AIVoiceCopilot.App.csproj")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$stage = Join-Path $root "artifacts\standalone-stage"
$out = Join-Path $root "artifacts\AIVoiceCopilot-$version-standalone"

foreach ($d in $stage, $out) { if (Test-Path $d) { Remove-Item $d -Recurse -Force } }
New-Item -ItemType Directory -Force "$stage\models\sherpa", "$stage\engine", "$stage\engine-vulkan", "$stage\licenses" | Out-Null

function Copy-Checked([string]$from, [string]$to, [long]$size = 0) {
    if (-not (Test-Path $from)) { throw "Missing $from (download it in the app first: Settings -> AI / Speech)" }
    if ($size -gt 0 -and (Get-Item $from).Length -ne $size) { throw "Size mismatch: $from" }
    Copy-Item $from $to
}

# ---- models (sizes from ModelCatalog) -------------------------------------------------------------------------
$m = Join-Path $Source "models"
Copy-Checked "$m\qwen2.5-1.5b-instruct-q4_0.gguf" "$stage\models\" 1066227232
Copy-Checked "$m\ggml-base-q5_1.bin" "$stage\models\" 59707625

$nemo = "sherpa-onnx-nemotron-3.5-asr-streaming-0.6b-320ms-int8-2026-06-11"
New-Item -ItemType Directory -Force "$stage\models\sherpa\$nemo" | Out-Null
foreach ($f in "encoder.int8.onnx", "decoder.int8.onnx", "joiner.int8.onnx", "tokens.txt", "README.md") {
    Copy-Checked "$m\sherpa\$nemo\$f" "$stage\models\sherpa\$nemo\"
}
# Zipformer: int8 encoder and joiner with the fp32 decoder (the pairing SherpaModelFiles.Find picks). The fp32
# encoder (261 MB) is never used when the int8 one is present, so it is left out.
$zip = "sherpa-onnx-streaming-zipformer-en-2023-06-26"
New-Item -ItemType Directory -Force "$stage\models\sherpa\$zip" | Out-Null
foreach ($f in "encoder-epoch-99-avg-1-chunk-16-left-128.int8.onnx", "decoder-epoch-99-avg-1-chunk-16-left-128.onnx",
               "decoder-epoch-99-avg-1-chunk-16-left-128.int8.onnx", "joiner-epoch-99-avg-1-chunk-16-left-128.int8.onnx",
               "tokens.txt", "bpe.model", "README.md") {
    Copy-Checked "$m\sherpa\$zip\$f" "$stage\models\sherpa\$zip\"
}

# ---- engines: llama-server and the libraries it loads; no other tools ---------------------------------------------
function Copy-Engine([string]$from, [string]$to) {
    if (-not (Test-Path "$from\llama-server.exe")) { throw "Missing engine in $from" }
    Get-ChildItem $from -File | Where-Object {
        ($_.Name -eq "llama-server.exe") -or
        ($_.Extension -eq ".dll" -and ($_.Name -notlike "*-impl.dll" -or $_.Name -eq "llama-server-impl.dll")) -or
        ($_.Name -like "LICENSE*")
    } | Copy-Item -Destination $to
}
$cpuZip = Join-Path $root "artifacts\cache\llama-b12918-bin-win-cpu-x64.zip"
if (Test-Path $cpuZip) {
    $tmp = Join-Path $env:TEMP "aivc-cpu-engine"; if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
    Expand-Archive $cpuZip $tmp; Copy-Engine $tmp "$stage\engine"; Remove-Item $tmp -Recurse -Force
} else { Copy-Engine "$Source\engine\llama-cpu" "$stage\engine" }
Copy-Engine "$Source\engine\llama-vulkan" "$stage\engine-vulkan"
"llama.cpp b12918 (CPU build), MIT License - https://github.com/ggml-org/llama.cpp" | Set-Content "$stage\engine\VERSION.txt"
"llama.cpp b12918 (Vulkan build), MIT License - https://github.com/ggml-org/llama.cpp" | Set-Content "$stage\engine-vulkan\VERSION.txt"

Copy-Item "$root\LICENSE", "$root\THIRD-PARTY-NOTICES.md" "$stage\licenses\"

# ---- publish the .NET part (app, runtime, native speech libraries) -----------------------------------------------
$sw = [Diagnostics.Stopwatch]::StartNew()
dotnet publish "$root\src\AIVoiceCopilot.App\AIVoiceCopilot.App.csproj" -c Release -r win-x64 `
    -p:Standalone=true -p:DebugType=none -p:DebugSymbols=false -p:EnableCompressionInSingleFile=true -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# Only the executable is the deliverable: anything else left in the publish folder means a file was not bundled.
$extra = Get-ChildItem $out -Recurse -File | Where-Object { $_.Name -ne "AIVoiceCopilot.exe" }
if ($extra) { throw "Files outside the executable: $($extra.FullName -join ', ')" }
$exePath = "$out\AIVoiceCopilot.exe"
$bundleBytes = (Get-Item $exePath).Length
# The .NET bundler writes an empty file instead of failing when the bundle is too large (measured at 2.06 GB).
if ($bundleBytes -lt 50MB) { throw "The .NET single-file bundle is only $bundleBytes bytes: bundling failed" }

# ---- append the payload: engines and models, uncompressed, with a SHA-256 per file (EmbeddedPayload.cs) -----------
$files = Get-ChildItem $stage -Recurse -File | Sort-Object FullName
$entries = New-Object System.Collections.Generic.List[object]
$offset = $bundleBytes
$out_fs = [IO.File]::Open($exePath, [IO.FileMode]::Append, [IO.FileAccess]::Write)
try {
    # Identical files (the CPU libraries shared by the CPU and Vulkan engines) are stored once; both entries point at it.
    $stored = @{}
    $script:dedupBytes = 0
    foreach ($f in $files) {
        $rel = $f.FullName.Substring($stage.Length + 1)
        $sha = (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($stored.ContainsKey($sha)) {
            $entries.Add([ordered]@{ path = $rel; offset = $stored[$sha]; length = $f.Length; sha256 = $sha })
            $script:dedupBytes += $f.Length
            continue
        }
        $in = [IO.File]::OpenRead($f.FullName)
        try { $in.CopyTo($out_fs, 4MB) } finally { $in.Dispose() }
        $entries.Add([ordered]@{ path = $rel; offset = $offset; length = $f.Length; sha256 = $sha })
        $stored[$sha] = $offset
        $offset += $f.Length
    }
    $total = ($files | Measure-Object Length -Sum).Sum
    $idHash = [Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes((($entries | ForEach-Object { $_.path + ":" + $_.sha256 }) -join "`n")))
    $id = "$version-" + ([BitConverter]::ToString($idHash).Replace("-", "").Substring(0, 12).ToLowerInvariant())
    $json = [ordered]@{ id = $id; totalBytes = $total; files = $entries } | ConvertTo-Json -Depth 4 -Compress
    $jsonBytes = [Text.Encoding]::UTF8.GetBytes($json)
    $out_fs.Write($jsonBytes, 0, $jsonBytes.Length)
    $len = [BitConverter]::GetBytes([long]$jsonBytes.Length)
    $out_fs.Write($len, 0, 8)
    $magic = [Text.Encoding]::ASCII.GetBytes("AIVCPAY1")
    $out_fs.Write($magic, 0, 8)
} finally { $out_fs.Dispose() }
if ((Get-Item $exePath).Length -ge 4GB) { throw "Windows cannot run an executable of 4 GB or more" }

$exe = Get-Item $exePath
$hash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  AIVoiceCopilot.exe" | Set-Content -Encoding ascii "$out\AIVoiceCopilot.exe.sha256"

# ---- size report ---------------------------------------------------------------------------------------------------
function Sum([string]$pattern) { ($files | Where-Object { $_.FullName.Substring($stage.Length + 1) -like $pattern } | Measure-Object Length -Sum).Sum }
$report = @(
    "AIVoiceCopilot.exe $version standalone - size breakdown (bytes)",
    ("  .NET bundle: app, .NET runtime, native speech libraries (compressed)  {0,15:N0}" -f $bundleBytes),
    ("  llama.cpp engine, CPU build (engine\)                                  {0,15:N0}" -f (Sum "engine\*")),
    ("  llama.cpp engine, Vulkan GPU build (engine-vulkan\)                    {0,15:N0}" -f (Sum "engine-vulkan\*")),
    ("  language model: Qwen2.5 1.5B Instruct Q4_0                            {0,15:N0}" -f (Sum "models\qwen*")),
    ("  speech model: Nemotron 3.5 streaming int8                             {0,15:N0}" -f (Sum "models\sherpa\sherpa-onnx-nemotron*")),
    ("  speech model: Zipformer English int8                                  {0,15:N0}" -f (Sum "models\sherpa\sherpa-onnx-streaming-zipformer*")),
    ("  speech model: Whisper Base q5_1 (fallback)                            {0,15:N0}" -f (Sum "models\ggml-*")),
    ("  license notices                                                       {0,15:N0}" -f (Sum "licenses\*")),
    ("  payload index and trailer                                             {0,15:N0}" -f ($jsonBytes.Length + 16)),
    ("  minus identical files stored once (shared engine libraries)          {0,15:N0}" -f (-$script:dedupBytes)),
    ("  total                                                                 {0,15:N0}" -f $exe.Length),
    "  payload id $id, $($files.Count) files",
    "SHA-256 $hash"
)
$report | Set-Content -Encoding utf8 "$out\size-report.txt"
$report
"Published {0} in {1:N0} s" -f $exe.FullName, $sw.Elapsed.TotalSeconds
