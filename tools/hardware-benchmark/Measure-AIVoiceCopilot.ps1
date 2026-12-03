<#
.SYNOPSIS
  Measures how fast AIVoice Copilot's local answer model runs on THIS computer and recommends an operating mode.

.DESCRIPTION
  Standalone: it needs only an installed AIVoice Copilot (0.4.0 or later) and a downloaded answer model.
  No .NET SDK, no internet, no API keys, no cost.

  It:
    1. records the hardware (CPU, cores, instruction sets, RAM, GPUs, virtual machine or not, power plan, background load);
    2. starts the same llama.cpp engine the app uses, with the same model, on 127.0.0.1 only;
    3. sends the same kind of request the app sends (system prompt + profile + customer turn, about 56 output tokens),
       several times, for each engine (CPU, plus GPU/Vulkan if downloaded) and thread setting;
    4. writes a report and the raw numbers, and recommends Maximum Speed, Balanced or Maximum Quality.

  Close AIVoice Copilot (or at least end the AI session) before running it, otherwise both compete for the CPU.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\Measure-AIVoiceCopilot.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\Measure-AIVoiceCopilot.ps1 -Runs 8 -Models qwen2.5-1.5b-instruct-q4_0.gguf,Qwen3-1.7B-Q4_K_M.gguf
#>
param(
    [string[]]$Models = @("qwen2.5-1.5b-instruct-q4_0.gguf"),
    [int]$Runs = 5,
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath("Desktop")) "AIVoiceCopilot-benchmark"),
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\AIVoiceCopilot"),
    [switch]$Force
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
# Accept "a,b" passed as one string by powershell -File.
$Models = @($Models | ForEach-Object { $_ -split "," } | Where-Object { $_ })
$dataDir = Join-Path $env:LOCALAPPDATA "AIVoiceCopilot"
$modelsDir = Join-Path $dataDir "models"
New-Item -ItemType Directory -Force $OutDir | Out-Null
$stamp = Get-Date -Format "yyyy-MM-dd_HHmmss"
$reportPath = Join-Path $OutDir "report-$stamp.txt"
$csvPath = Join-Path $OutDir "runs-$stamp.csv"
$report = New-Object System.Collections.Generic.List[string]
function Add-Line([string]$s = "") { $report.Add($s); Write-Host $s }
$inv = [Globalization.CultureInfo]::InvariantCulture
function Fmt([double]$v, [string]$f = "0.0") { $v.ToString($f, $inv) }
function Get-Median([double[]]$v) {
    if (-not $v -or $v.Count -eq 0) { return [double]::NaN }
    $s = $v | Sort-Object; $n = $s.Count
    if ($n % 2) { return [double]$s[($n - 1) / 2] } else { return ([double]$s[$n / 2 - 1] + [double]$s[$n / 2]) / 2 }
}

# ---------- 0. Is the app running? ----------
$running = Get-Process AIVoiceCopilot -ErrorAction SilentlyContinue
if ($running -and -not $Force) {
    Write-Host "AIVoice Copilot is running. Close it first so it does not compete for the CPU (or add -Force)." -ForegroundColor Yellow
    exit 2
}

# ---------- 1. Hardware ----------
Add-Line "AIVoice Copilot hardware benchmark  ($(Get-Date -Format 'yyyy-MM-dd HH:mm'))"
Add-Line ("=" * 72)
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$cpuCount = @(Get-CimInstance Win32_Processor).Count
$cs = Get-CimInstance Win32_ComputerSystem
$os = Get-CimInstance Win32_OperatingSystem
$gpus = @(Get-CimInstance Win32_VideoController)
$physical = [int](@(Get-CimInstance Win32_Processor | Measure-Object NumberOfCores -Sum).Sum)
$logical = [int](@(Get-CimInstance Win32_Processor | Measure-Object NumberOfLogicalProcessors -Sum).Sum)
$isVm = ($cs.Model -match "Virtual|VMware|KVM|QEMU|HVM|Standard PC") -or ($cs.Manufacturer -match "QEMU|VMware|Xen|innotek|Microsoft Corporation" -and $cs.Model -match "Virtual")
$battery = Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue
$plan = (powercfg /getactivescheme 2>$null) -replace '^.*\((.*)\).*$', '$1'
Add-Line "CPU            : $($cpu.Name.Trim())$(if ($cpuCount -gt 1) { " x$cpuCount" })"
Add-Line "Cores          : $physical physical, $logical logical, $($cpu.MaxClockSpeed) MHz max"
Add-Type -Namespace Bench -Name Cpu -MemberDefinition '[DllImport("kernel32.dll")] public static extern bool IsProcessorFeaturePresent(uint feature);'
$features = [ordered]@{ "SSE4.2" = 38; "AVX" = 39; "AVX2" = 40; "AVX-512" = 41 }
$isa = ($features.Keys | ForEach-Object { "$_ $(if ([Bench.Cpu]::IsProcessorFeaturePresent($features[$_])) { 'yes' } else { 'no' })" }) -join ", "
Add-Line "Instructions   : $isa$(if (-not [Bench.Cpu]::IsProcessorFeaturePresent(40)) { '  (no AVX2: local answers will be slow)' })"
Add-Line "RAM            : $(Fmt ($cs.TotalPhysicalMemory / 1GB)) GB total, $(Fmt ($os.FreePhysicalMemory / 1MB)) GB free"
Add-Line "Machine        : $($cs.Manufacturer) $($cs.Model)$(if ($isVm) { '  (VIRTUAL MACHINE: results depend on the host)' })"
Add-Line "Windows        : $($os.Caption) $($os.Version)"
Add-Line "Power plan     : $plan$(if ($battery) { "  | battery: $(if ($battery.BatteryStatus -eq 2) { 'plugged in' } else { 'ON BATTERY (slower)' })" })"
foreach ($g in $gpus) {
    $vram = if ($g.AdapterRAM -gt 0) { "$(Fmt ($g.AdapterRAM / 1GB)) GB reported" } else { "VRAM not reported" }
    Add-Line "GPU            : $($g.Name)  ($vram, driver $($g.DriverVersion))"
}
$samples = 1..5 | ForEach-Object { (Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average; Start-Sleep -Milliseconds 800 }
$idleLoad = ($samples | Measure-Object -Average).Average
Add-Line "Background CPU : $(Fmt $idleLoad '0')% before the test$(if ($idleLoad -gt 25) { '  (HIGH: close other programs for accurate numbers)' })"
Add-Line ""

# ---------- 2. Engines and models ----------
$engines = New-Object System.Collections.Generic.List[object]
$cpuExe = Join-Path $InstallDir "engine\llama-server.exe"
if (Test-Path $cpuExe) { $engines.Add([pscustomobject]@{ Name = "CPU"; Exe = $cpuExe; Gpu = $false }) }
$vk = Get-ChildItem (Join-Path $dataDir "engine") -Recurse -Filter llama-server.exe -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match "vulkan" } | Select-Object -First 1
if ($vk) { $engines.Add([pscustomobject]@{ Name = "GPU (Vulkan)"; Exe = $vk.FullName; Gpu = $true }) }
if ($engines.Count -eq 0) { throw "No llama.cpp engine found in $InstallDir\engine. Install AIVoice Copilot 0.4.0 or later first." }
if (-not $vk) { Add-Line "GPU engine     : not downloaded (Settings -> AI -> GPU (Vulkan) engine). Only the CPU is tested." }
else {
    $devices = (& $vk.FullName --list-devices 2>&1 | Out-String).Trim() -replace "\s*\r?\n\s*", "; "
    Add-Line "GPU engine     : $devices"
}

$models = @($Models | Where-Object { Test-Path (Join-Path $modelsDir $_) })
foreach ($m in $Models | Where-Object { $models -notcontains $_ }) { Add-Line "Model missing  : $m (download it in Settings -> AI)" }
if ($models.Count -eq 0) { throw "None of the requested models are downloaded in $modelsDir." }

$threadSettings = @(0)   # 0 = the app's default (llama.cpp chooses)
if ($physical -gt 1 -and $physical -ne $logical) { $threadSettings += $physical }
if ($physical -gt 3) { $threadSettings += ($physical - 1) }   # leave a core for speech recognition
$threadSettings = @($threadSettings | Select-Object -Unique | Where-Object { $_ -eq 0 -or $_ -lt $logical })

# The same shape of request the app sends in its default modes (compact one-line answer, ~56 tokens).
$system = @"
You are a real-time conversation copilot for a professional on a live customer call. Write what the professional should say next, in the customer's language. Be brief: 1-2 spoken sentences (20-40 words), then exactly two short follow-up questions (under 12 words each). Never invent experience, prices or deadlines. You are the professional replying. Never repeat, quote or rephrase the customer's message: answer it. Format: one line, answer - question? - question?
"@
$userProfile = "Profile: senior full-stack developer (C#, .NET, React, Azure, AWS). Builds web apps, APIs and integrations. Available from next week."
$turns = @(
    "We have an online store on Shopify and the checkout keeps failing for customers in Brazil. Can you look at that and also tell me how long it would take?",
    "Our team uses an old PHP system for invoices and we want to move it to the cloud without stopping the business. How would you approach it?",
    "Do you have experience with real-time dashboards? We need one for our warehouse that updates every few seconds."
)

function Get-FreePort {
    $l = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0); $l.Start(); $p = $l.LocalEndpoint.Port; $l.Stop(); $p
}

$rows = New-Object System.Collections.Generic.List[object]
$summary = New-Object System.Collections.Generic.List[object]
foreach ($engine in $engines) {
    foreach ($model in $models) {
        foreach ($threads in $threadSettings) {
            $label = "$($engine.Name) | $model | threads $(if ($threads -eq 0) { 'auto' } else { $threads })"
            Write-Host ""; Write-Host "Testing $label ..." -ForegroundColor Cyan
            $port = Get-FreePort
            $log = Join-Path $OutDir "engine-$stamp-$port.log"
            $engineArgs = @("-m", "`"$(Join-Path $modelsDir $model)`"", "--host", "127.0.0.1", "--port", "$port", "-c", "4096", "-np", "1", "--no-webui")
            if ($threads -gt 0) { $engineArgs += @("-t", "$threads") }
            if ($engine.Gpu) { $engineArgs += @("-ngl", "99") }
            $proc = Start-Process -FilePath $engine.Exe -ArgumentList $engineArgs -WindowStyle Hidden -PassThru -RedirectStandardError $log -RedirectStandardOutput "$log.out"
            try {
                $base = "http://127.0.0.1:$port"
                $deadline = (Get-Date).AddMinutes(3); $ready = $false; $loadSw = [Diagnostics.Stopwatch]::StartNew()
                while ((Get-Date) -lt $deadline -and -not $proc.HasExited) {
                    try { $h = Invoke-RestMethod "$base/health" -TimeoutSec 2; if ($h.status -eq "ok") { $ready = $true; break } } catch { }
                    Start-Sleep -Milliseconds 300
                }
                if (-not $ready) { Add-Line "$label : engine did not start (see $log)"; continue }
                $loadSec = $loadSw.Elapsed.TotalSeconds

                $gen = @(); $pre = @(); $total = @(); $promptTok = @()
                for ($i = 0; $i -le $Runs; $i++) {   # run 0 is a warm-up and is not counted
                    $turn = $turns[$i % $turns.Count]
                    $body = @{
                        messages = @(@{ role = "system"; content = $system }, @{ role = "user"; content = "$userProfile`n`nCustomer: $turn" })
                        max_tokens = 56; temperature = 0; ignore_eos = $true; cache_prompt = $false
                        chat_template_kwargs = @{ enable_thinking = $false }
                    } | ConvertTo-Json -Depth 6
                    $cpuBefore = $proc.TotalProcessorTime.TotalSeconds
                    $sw = [Diagnostics.Stopwatch]::StartNew()
                    $r = Invoke-RestMethod "$base/v1/chat/completions" -Method Post -ContentType "application/json; charset=utf-8" -Body ([Text.Encoding]::UTF8.GetBytes($body)) -TimeoutSec 300
                    $wall = $sw.Elapsed.TotalMilliseconds
                    $proc.Refresh()
                    $cores = ($proc.TotalProcessorTime.TotalSeconds - $cpuBefore) / ($wall / 1000)
                    $load = (Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average
                    if ($i -eq 0) { continue }
                    $t = $r.timings
                    $gen += [double]$t.predicted_per_second; $pre += [double]$t.prompt_per_second
                    $total += $wall; $promptTok += [double]$t.prompt_n
                    $rows.Add([pscustomobject]@{
                        engine = $engine.Name; model = $model; threads = $(if ($threads -eq 0) { "auto" } else { $threads }); run = $i
                        prompt_tokens = $t.prompt_n; prompt_tok_s = (Fmt $t.prompt_per_second "0.00"); output_tokens = $t.predicted_n
                        gen_tok_s = (Fmt $t.predicted_per_second "0.00"); wall_ms = (Fmt $wall "0"); engine_cores_used = (Fmt $cores "0.00"); system_load_pct = $load
                    })
                    Write-Host ("  run {0}: {1} tok/s generate, {2} tok/s prompt, {3:0} ms total, {4} cores, load {5}%" -f $i, (Fmt $t.predicted_per_second), (Fmt $t.prompt_per_second), $wall, (Fmt $cores "0.0"), $load)
                }
                $g = Get-Median $gen; $p = Get-Median $pre; $pt = Get-Median $promptTok
                # F8 pressed right after the customer stops: in the app the system prompt and profile are already
                # cached, so only the customer's turn (~60 tokens) is new; then ~56 tokens are generated.
                $firstWordsMs = 60 / $p * 1000 + 8 / $g * 1000
                $completeMs = 60 / $p * 1000 + 56 / $g * 1000
                $summary.Add([pscustomobject]@{
                    Label = $label; Engine = $engine.Name; Model = $model; Threads = $threads; Gen = $g; Pre = $p; PromptTok = $pt
                    GenMin = ($gen | Measure-Object -Minimum).Minimum; GenMax = ($gen | Measure-Object -Maximum).Maximum
                    FirstWords = $firstWordsMs; Complete = $completeMs; Load = $loadSec
                })
            }
            finally {
                if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
                Remove-Item "$log.out" -ErrorAction SilentlyContinue
                if ($ready) { Remove-Item $log -ErrorAction SilentlyContinue }   # keep the log only when the engine failed
            }
        }
    }
}

# ---------- 3. Report ----------
$rows | Export-Csv $csvPath -NoTypeInformation -Encoding UTF8
Add-Line ""
Add-Line "Results (median of $Runs runs; 56 output tokens per answer, like the app)"
Add-Line ("-" * 72)
foreach ($s in $summary) {
    Add-Line $s.Label
    Add-Line ("  generation {0} tok/s (range {1}-{2}) | prompt {3} tok/s | model load {4} s" -f (Fmt $s.Gen), (Fmt $s.GenMin), (Fmt $s.GenMax), (Fmt $s.Pre "0"), (Fmt $s.Load))
    Add-Line ("  estimated after F8 (customer just stopped): first words {0:0.0} s, complete answer {1:0.0} s" -f ($s.FirstWords / 1000), ($s.Complete / 1000))
}
if ($summary.Count -eq 0) { Add-Line "No configuration could be measured."; exit 1 }

$best = $summary | Sort-Object Gen -Descending | Select-Object -First 1
Add-Line ""
Add-Line "Recommendation"
Add-Line ("-" * 72)
Add-Line "Fastest configuration: $($best.Label)  ($(Fmt $best.Gen) tok/s)"
if ($best.Gen -ge 25) {
    Add-Line "Mode: Balanced (or Maximum Quality). This computer can finish a typical answer in about 3 s or less."
} elseif ($best.Gen -ge 12) {
    Add-Line "Mode: Balanced. Complete answers take a few seconds; first words appear quickly."
} else {
    Add-Line "Mode: Maximum Speed. For English-only calls also set the language to 'en' (Zipformer speech)."
    Add-Line "Answers on this computer will usually still be streaming when you press F8 right after the customer stops."
}
if ($best.Engine -like "GPU*") { Add-Line "Use the GPU: Settings -> AI -> GPU layers = 99 (requires AIVoice Copilot 0.5.0 or later; 0.4.0 always uses the CPU engine)." }
elseif ($best.Threads -gt 0) {
    $auto = $summary | Where-Object { $_.Engine -eq $best.Engine -and $_.Model -eq $best.Model -and $_.Threads -eq 0 } | Select-Object -First 1
    if (-not $auto -or $best.Gen -ge 1.10 * $auto.Gen) { Add-Line "Threads: set Settings -> AI -> Engine threads = $($best.Threads)." }
    else { Add-Line "Threads: keep the default (the difference is within measurement noise)." }
}
Add-Line ""
Add-Line "Notes"
Add-Line "- These figures are for the answer model alone. During a call, speech recognition also uses 1-2 cores,"
Add-Line "  so real answers are somewhat slower. Use the real-call validation guide to measure the full app."
Add-Line "- Estimates assume the app's prompt cache (system prompt and profile already processed when F8 is pressed)."
Add-Line "- Raw numbers: $csvPath"
$report | Set-Content $reportPath -Encoding UTF8
Write-Host ""; Write-Host "Report saved to $reportPath" -ForegroundColor Green
