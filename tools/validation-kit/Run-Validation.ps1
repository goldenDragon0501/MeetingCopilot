<#
.SYNOPSIS
  Measures the whole AIVoice Copilot app on THIS computer, in every call mode, with the same 34 spoken customer
  questions used for the development benchmarks.

.DESCRIPTION
  Free and local: no internet, no API key, no cost. It needs an installed AIVoice Copilot (0.5.0 or later) with the
  Balanced-mode models downloaded (Settings -> AI and Settings -> Speech).

  It:
    1. records the hardware and the background CPU load;
    2. once: writes the 34 English benchmark questions as speech with the Windows voices (System.Speech), into
       %LOCALAPPDATA%\AIVoiceCopilot\validation;
    3. for each call mode, starts AIVoice Copilot in its benchmark mode (--bench-callmode): a test player plays each
       question through the speakers, the app listens, transcribes and drafts live, and F8 is pressed 1 s after the
       question ends. Text mode posts each question as a typed message instead;
    4. writes one report per mode and a combined summary on the Desktop.

  The questions are AUDIBLE through the default playback device. Keep the volume low (not muted) and do not play
  other audio meanwhile, especially in Audio Only mode, which captures everything the computer plays.
  Your saved settings are not changed; no conversation is stored.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\Run-Validation.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\Run-Validation.ps1 -Modes VoiceCall,Text -Turns 12
#>
param(
    [string[]]$Modes = @("VoiceCall", "AudioOnly", "VideoCall", "Text"),
    [int]$Turns = 34,
    [string]$AppExe = (Join-Path $env:LOCALAPPDATA "Programs\AIVoiceCopilot\AIVoiceCopilot.exe"),
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath("Desktop")) "AIVoiceCopilot-validation"),
    [int]$TimeoutMinutes = 90,
    # Optional: measure another configuration than Balanced (for example the one Compare-Configurations recommended).
    [string]$Model = "qwen2.5-1.5b-instruct-q4_0.gguf",
    [int]$Threads = -1,      # -1 = keep the app setting; 0 = automatic
    [int]$GpuLayers = -1,    # -1 = keep the app setting; 0 = CPU; 99 = GPU (Vulkan)
    [switch]$Force
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$Modes = @($Modes | ForEach-Object { $_ -split "," } | Where-Object { $_ })
$kit = $PSScriptRoot
$player = Join-Path $kit "LiveBench\AIVoiceCopilot.LiveBench.exe"
$dataRoot = Join-Path $env:LOCALAPPDATA "AIVoiceCopilot"
$work = Join-Path $dataRoot "validation"
$data = Join-Path $work "data"
$tts = Join-Path $work "tts"
New-Item -ItemType Directory -Force $OutDir, $work | Out-Null
$stamp = Get-Date -Format "yyyy-MM-dd_HHmmss"
$summaryPath = Join-Path $OutDir "summary-$stamp.txt"
$summary = New-Object System.Collections.Generic.List[string]
function Add-Line([string]$s = "") { $summary.Add($s); Write-Host $s }

# ---------- Checks ----------
if (-not (Test-Path $AppExe)) { throw "AIVoice Copilot was not found at $AppExe. Install it first (install.ps1), or pass -AppExe." }
if (-not (Test-Path $player)) { throw "The test player is missing: $player. Extract the whole validation kit." }
if ((Get-Process AIVoiceCopilot -ErrorAction SilentlyContinue) -and -not $Force) {
    Write-Host "AIVoice Copilot is running. Close it first (or add -Force)." -ForegroundColor Yellow; exit 2
}
$modelPath = Join-Path $dataRoot "models\$Model"
if (-not (Test-Path $modelPath)) { throw "The answer model is missing ($modelPath). In AIVoice Copilot: Settings -> AI -> download it." }
$speech = Get-ChildItem (Join-Path $dataRoot "models\sherpa") -Directory -Filter "*nemotron*" -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $speech -and ($Modes | Where-Object { $_ -ne "Text" })) {
    throw "The Nemotron speech model is missing. In AIVoice Copilot: Settings -> Speech -> download Nemotron 3.5 multilingual."
}

# ---------- Hardware and background load ----------
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$cs = Get-CimInstance Win32_ComputerSystem
$gpus = (Get-CimInstance Win32_VideoController | ForEach-Object { $_.Name }) -join "; "
$appVersion = (Get-Item $AppExe).VersionInfo.ProductVersion
Add-Line "AIVoice Copilot validation  ($(Get-Date -Format 'yyyy-MM-dd HH:mm'))  app $appVersion"
Add-Line ("=" * 72)
Add-Line "CPU   : $($cpu.Name.Trim()) ($($cpu.NumberOfCores) cores, $($cpu.NumberOfLogicalProcessors) logical)"
Add-Line "RAM   : $([math]::Round($cs.TotalPhysicalMemory / 1GB, 1)) GB"
Add-Line "GPU   : $gpus"
Add-Line "Configuration: model $Model, engine threads $(if ($Threads -lt 0) { 'as saved in the app' } elseif ($Threads -eq 0) { 'auto' } else { $Threads }), GPU layers $(if ($GpuLayers -lt 0) { 'as saved in the app' } else { $GpuLayers })"
$load = (1..5 | ForEach-Object { (Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average; Start-Sleep -Milliseconds 800 } | Measure-Object -Average).Average
Add-Line "Background CPU before the test: $([math]::Round($load))%$(if ($load -gt 25) { '  (HIGH: close other programs for representative numbers)' })"
Add-Line ""

# ---------- Spoken questions (once) ----------
if (-not (Test-Path (Join-Path $data "index.json"))) {
    Write-Host "Preparing the 34 spoken questions (once, about 1 minute)..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Force $tts, $data | Out-Null
    $list = Join-Path $work "scenarios-en.txt"
    & $player export-scenarios --lang en --out $list | Out-Null
    Add-Type -AssemblyName System.Speech
    $probe = New-Object System.Speech.Synthesis.SpeechSynthesizer
    $voices = @($probe.GetInstalledVoices() | Where-Object { $_.Enabled -and $_.VoiceInfo.Culture.Name -like "en-*" } | ForEach-Object { $_.VoiceInfo.Name })
    $probe.Dispose()
    if ($voices.Count -eq 0) { throw "No English Windows voice is installed (Settings -> Time & language -> Speech -> add an English voice)." }
    $fmt = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
    $i = 0
    foreach ($line in Get-Content $list -Encoding UTF8) {
        $id, $text = $line -split '\|', 2
        $synth = New-Object System.Speech.Synthesis.SpeechSynthesizer
        $synth.SelectVoice($voices[$i % $voices.Count]); $i++
        $synth.SetOutputToWaveFile((Join-Path $tts "scn-$id.wav"), $fmt)
        $pb = New-Object System.Speech.Synthesis.PromptBuilder
        foreach ($sentence in ($text -split '(?<=[.?!,])\s+')) { $pb.AppendText($sentence); $pb.AppendBreak([TimeSpan]::FromMilliseconds(250)) }
        $synth.Speak($pb); $synth.Dispose()
        Set-Content -Path (Join-Path $tts "scn-$id.txt") -Value $text -Encoding UTF8
        Set-Content -Path (Join-Path $tts "scn-$id.terms") -Value "" -Encoding UTF8
    }
    & $player fetch-stt --data $data --tts $tts --skip-mls | Out-Null
    if (-not (Test-Path (Join-Path $data "index.json"))) { throw "Preparing the spoken questions failed." }
}
$ids = (1..([math]::Min(34, [math]::Max(1, $Turns))) | ForEach-Object { "en{0:00}" -f $_ }) -join ","

# ---------- Call modes ----------
foreach ($mode in $Modes) {
    $report = Join-Path $OutDir "$mode-$stamp.txt"
    Write-Host ""; Write-Host "Measuring $mode ($Turns questions; about $([math]::Ceiling($Turns * 0.6)) minutes or more)..." -ForegroundColor Cyan
    $appArgs = @("--bench-callmode", $mode, "--player", "`"$player`"", "--data", "`"$data`"", "--out", "`"$report`"", "--ids", $ids, "--model", $Model)
    if ($Threads -ge 0) { $appArgs += @("--threads", "$Threads") }
    if ($GpuLayers -ge 0) { $appArgs += @("--gpu-layers", "$GpuLayers") }
    $p = Start-Process -FilePath $AppExe -ArgumentList $appArgs -PassThru
    if (-not $p.WaitForExit($TimeoutMinutes * 60 * 1000)) { Stop-Process -Id $p.Id -Force; Add-Line "$mode : stopped after $TimeoutMinutes minutes" }
    Get-Process AIVoiceCopilot.LiveBench -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Add-Line "---------- $mode ----------"
    if (Test-Path $report) {
        $text = Get-Content $report -Encoding UTF8
        $start = [array]::IndexOf($text, "Summary")
        if ($start -ge 0) { $text[$start..($text.Count - 1)] | ForEach-Object { Add-Line $_ } }
        else { Add-Line "No summary (the run did not finish); see $report" }
    } else { Add-Line "No report was written." }
    Add-Line ""
    Start-Sleep -Seconds 5
}

$summary | Set-Content $summaryPath -Encoding UTF8
Write-Host ""; Write-Host "Summary saved to $summaryPath" -ForegroundColor Green
Write-Host "Per-mode reports (every question, its answer and timings) are in $OutDir."
