<#
.SYNOPSIS
  Measures how fast AIVoice Copilot's local answer model runs on THIS computer, compares the CPU engine with the GPU
  (Vulkan) engine, and recommends settings.

.DESCRIPTION
  Standalone: it needs only an installed AIVoice Copilot (0.4.0 or later; 0.5.0 recommended) and a downloaded answer
  model. No .NET SDK, no API keys, no cost. The only internet access is the optional, free download of the llama.cpp
  Vulkan engine from GitHub (the same build the app uses), verified against GitHub's published SHA-256.

  It:
    1. records the hardware (CPU, cores, instruction sets, RAM, GPUs, virtual machine or not, power plan, background load);
    2. finds the CPU engine of the installed app and, when the computer has a real GPU (for example Intel UHD Graphics
       630), the matching Vulkan engine: downloaded if missing (-Vulkan auto), into the folder the app itself uses;
    3. starts each engine with the same model on 127.0.0.1 only and sends the same kind of request the app sends,
       several times. Engines alternate across rounds (CPU, GPU, then GPU, CPU, ...) so that background load affects
       both alike;
    4. writes a report and the raw numbers, compares CPU and GPU side by side, and recommends a mode and settings.

  A GPU is NOT assumed to be faster: integrated GPUs share memory bandwidth with the CPU and are often slower for
  generation. The GPU is recommended only when it measured at least 10% faster for the complete answer.

  Close AIVoice Copilot (or at least end the AI session) before running it, otherwise both compete for the CPU.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\Measure-AIVoiceCopilot.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\Measure-AIVoiceCopilot.ps1 -Runs 8 -Rounds 3 -Vulkan force
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\Measure-AIVoiceCopilot.ps1 -Models qwen2.5-1.5b-instruct-q4_0.gguf,Qwen3-1.7B-Q4_K_M.gguf
#>
param(
    [string[]]$Models = @("qwen2.5-1.5b-instruct-q4_0.gguf"),
    [int]$Runs = 5,
    [int]$Rounds = 2,
    [ValidateSet("auto", "skip", "force")][string]$Vulkan = "auto",
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath("Desktop")) "AIVoiceCopilot-benchmark"),
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\AIVoiceCopilot"),
    [switch]$Force
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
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
function Get-Load { (Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average }
# Native programs write their version and device lists to stderr; Windows PowerShell 5.1 turns that into an error
# under ErrorActionPreference = Stop, so run them with Continue.
function Invoke-Native([string]$exe, [string[]]$arguments) {
    $old = $ErrorActionPreference; $ErrorActionPreference = "Continue"
    try { (& $exe @arguments 2>&1 | ForEach-Object { "$_" }) -join "`n" } finally { $ErrorActionPreference = $old }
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
# Display adapters that cannot run Vulkan compute (remote desktop, basic display, virtual adapters).
$realGpus = @($gpus | Where-Object { $_.Name -notmatch "Microsoft Basic|Remote|Virtual|Hyper-V|Jump Desktop|Virtual Display|Mobile Monitor|Parsec|Citrix|VMware SVGA|Standard VGA" })
$samples = 1..5 | ForEach-Object { Get-Load; Start-Sleep -Milliseconds 800 }
$idleLoad = ($samples | Measure-Object -Average).Average
Add-Line "Background CPU : $(Fmt $idleLoad '0')% before the test$(if ($idleLoad -gt 25) { '  (HIGH: close other programs for accurate numbers)' })"
Add-Line ""

# ---------- 2. Engines and models ----------
$engines = New-Object System.Collections.Generic.List[object]
$cpuExe = Join-Path $InstallDir "engine\llama-server.exe"
if (-not (Test-Path $cpuExe)) { throw "No llama.cpp engine found in $InstallDir\engine. Install AIVoice Copilot 0.4.0 or later first." }
$engines.Add([pscustomobject]@{ Name = "CPU"; Exe = $cpuExe; Gpu = $false })
$versionText = Invoke-Native $cpuExe @("--version")
$build = if ($versionText -match "build (\d+)") { "b$($Matches[1])" } else { $null }
Add-Line "CPU engine     : llama.cpp $(if ($build) { $build } else { '(version unknown)' })"

$vulkanDir = Join-Path $dataDir "engine\llama-vulkan"
$vkExe = Join-Path $vulkanDir "llama-server.exe"
if (-not (Test-Path $vkExe)) {
    $other = Get-ChildItem (Join-Path $dataDir "engine") -Recurse -Filter llama-server.exe -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match "vulkan" } | Select-Object -First 1
    if ($other) { $vkExe = $other.FullName }
}
$wantVulkan = ($Vulkan -eq "force") -or ($Vulkan -eq "auto" -and $realGpus.Count -gt 0)
if ($Vulkan -eq "auto" -and $realGpus.Count -eq 0) { Add-Line "GPU engine     : no GPU that can run Vulkan was found; only the CPU is tested." }
if ($wantVulkan -and -not (Test-Path $vkExe)) {
    if (-not $build) { Add-Line "GPU engine     : cannot tell the CPU engine's version, so the matching Vulkan engine is not downloaded." }
    else {
        # The same release the app downloads in Settings -> AI (ModelCatalog.EngineVulkan), into the same folder.
        $asset = "llama-$build-bin-win-vulkan-x64.zip"
        $url = "https://github.com/ggml-org/llama.cpp/releases/download/$build/$asset"
        Add-Line "GPU engine     : downloading $asset (about 40 MB, free) ..."
        try {
            $zip = Join-Path $env:TEMP $asset
            Invoke-WebRequest $url -OutFile $zip -UseBasicParsing -Headers @{ "User-Agent" = "AIVoiceCopilot-benchmark" }
            $expected = $null
            try {
                $rel = Invoke-RestMethod "https://api.github.com/repos/ggml-org/llama.cpp/releases/tags/$build" -Headers @{ "User-Agent" = "AIVoiceCopilot-benchmark" }
                $digest = ($rel.assets | Where-Object { $_.name -eq $asset } | Select-Object -First 1).digest
                if ($digest -match "^sha256:([0-9a-f]{64})$") { $expected = $Matches[1] }
            } catch { }
            $actual = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
            if ($expected -and $expected -ne $actual) { throw "SHA-256 mismatch for $asset (expected $expected, got $actual)." }
            New-Item -ItemType Directory -Force $vulkanDir | Out-Null
            Expand-Archive $zip -DestinationPath $vulkanDir -Force
            Remove-Item $zip -ErrorAction SilentlyContinue
            $vkExe = Join-Path $vulkanDir "llama-server.exe"
            Add-Line "GPU engine     : installed in $vulkanDir ($(if ($expected) { 'SHA-256 verified' } else { 'GitHub published no checksum; size and archive checked only' }))"
        } catch { Add-Line "GPU engine     : download failed ($($_.Exception.Message)); only the CPU is tested." }
    }
}
if ($wantVulkan -and (Test-Path $vkExe)) {
    $devices = Invoke-Native $vkExe @("--list-devices")
    $deviceLines = @($devices -split "\r?\n" | Where-Object { $_ -match "^\s*Vulkan\d+:" } | ForEach-Object { $_.Trim() })
    if ($deviceLines.Count -gt 0) {
        $engines.Add([pscustomobject]@{ Name = "GPU (Vulkan)"; Exe = $vkExe; Gpu = $true })
        Add-Line "GPU devices    : $($deviceLines -join '; ')"
    } else {
        Add-Line "GPU engine     : the Vulkan engine found no usable GPU device (driver missing or too old?). Only the CPU is tested."
    }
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
$acc = @{}          # label -> measurements across rounds
$labels = New-Object System.Collections.Generic.List[string]
$roundLoads = @()
for ($round = 1; $round -le $Rounds; $round++) {
    # Alternate the engine order so a burst of background load does not always hit the same engine.
    $order = $engines.ToArray()
    if ($round % 2 -eq 0) { [array]::Reverse($order) }
    $roundLoad = Get-Load; $roundLoads += $roundLoad
    Write-Host ""; Write-Host "Round $round of $Rounds (background CPU $roundLoad%)" -ForegroundColor Cyan
    foreach ($engine in $order) {
        foreach ($model in $models) {
            foreach ($threads in $threadSettings) {
                $label = "$($engine.Name) | $model | threads $(if ($threads -eq 0) { 'auto' } else { $threads })"
                if (-not $acc.ContainsKey($label)) {
                    $acc[$label] = [pscustomobject]@{ Engine = $engine.Name; Model = $model; Threads = $threads; Gen = @(); Pre = @(); Total = @(); Load = @() }
                    $labels.Add($label)
                }
                Write-Host "Testing $label ..." -ForegroundColor Cyan
                $port = Get-FreePort
                $log = Join-Path $OutDir "engine-$stamp-$port.log"
                $engineArgs = @("-m", "`"$(Join-Path $modelsDir $model)`"", "--host", "127.0.0.1", "--port", "$port", "-c", "4096", "-np", "1", "--jinja", "--no-webui")
                if ($threads -gt 0) { $engineArgs += @("-t", "$threads") }
                if ($engine.Gpu) { $engineArgs += @("-ngl", "99") }
                $proc = Start-Process -FilePath $engine.Exe -ArgumentList $engineArgs -WindowStyle Hidden -PassThru -RedirectStandardError $log -RedirectStandardOutput "$log.out"
                $ready = $false
                try {
                    $base = "http://127.0.0.1:$port"
                    $deadline = (Get-Date).AddMinutes(3); $loadSw = [Diagnostics.Stopwatch]::StartNew()
                    while ((Get-Date) -lt $deadline -and -not $proc.HasExited) {
                        try { $h = Invoke-RestMethod "$base/health" -TimeoutSec 2; if ($h.status -eq "ok") { $ready = $true; break } } catch { }
                        Start-Sleep -Milliseconds 300
                    }
                    if (-not $ready) { Add-Line "$label : engine did not start (see $log)"; continue }
                    $acc[$label].Load += $loadSw.Elapsed.TotalSeconds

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
                        $load = Get-Load
                        if ($i -eq 0) { continue }
                        $t = $r.timings
                        $acc[$label].Gen += [double]$t.predicted_per_second
                        $acc[$label].Pre += [double]$t.prompt_per_second
                        $acc[$label].Total += $wall
                        $rows.Add([pscustomobject]@{
                            round = $round; engine = $engine.Name; model = $model; threads = $(if ($threads -eq 0) { "auto" } else { $threads }); run = $i
                            prompt_tokens = $t.prompt_n; prompt_tok_s = (Fmt $t.prompt_per_second "0.00"); output_tokens = $t.predicted_n
                            gen_tok_s = (Fmt $t.predicted_per_second "0.00"); wall_ms = (Fmt $wall "0"); engine_cores_used = (Fmt $cores "0.00"); system_load_pct = $load
                        })
                        Write-Host ("  run {0}: {1} tok/s generate, {2} tok/s prompt, {3:0} ms total, {4} cores, load {5}%" -f $i, (Fmt $t.predicted_per_second), (Fmt $t.prompt_per_second), $wall, (Fmt $cores "0.0"), $load)
                    }
                }
                finally {
                    if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
                    Remove-Item "$log.out" -ErrorAction SilentlyContinue
                    if ($ready) { Remove-Item $log -ErrorAction SilentlyContinue }   # keep the log only when the engine failed
                }
            }
        }
    }
}

$summary = New-Object System.Collections.Generic.List[object]
foreach ($label in $labels) {
    $a = $acc[$label]
    if ($a.Gen.Count -eq 0) { continue }
    $g = Get-Median $a.Gen; $p = Get-Median $a.Pre
    # F8 pressed right after the customer stops: in the app the system prompt and profile are already cached, so only
    # the customer's turn (~60 tokens) is new; then ~56 tokens are generated.
    $summary.Add([pscustomobject]@{
        Label = $label; Engine = $a.Engine; Model = $a.Model; Threads = $a.Threads; Gen = $g; Pre = $p
        GenMin = ($a.Gen | Measure-Object -Minimum).Minimum; GenMax = ($a.Gen | Measure-Object -Maximum).Maximum; N = $a.Gen.Count
        FirstWords = 60 / $p * 1000 + 8 / $g * 1000; Complete = 60 / $p * 1000 + 56 / $g * 1000; Load = (Get-Median $a.Load)
    })
}

# ---------- 3. Report ----------
$rows | Export-Csv $csvPath -NoTypeInformation -Encoding UTF8
Add-Line ""
Add-Line "Results (median of $Runs runs x $Rounds rounds; 56 output tokens per answer, like the app)"
Add-Line "Background CPU at the start of each round: $(($roundLoads | ForEach-Object { "$_%" }) -join ', ')"
Add-Line ("-" * 72)
foreach ($s in $summary) {
    Add-Line $s.Label
    Add-Line ("  generation {0} tok/s (range {1}-{2}, n={3}) | prompt {4} tok/s | model load {5} s" -f (Fmt $s.Gen), (Fmt $s.GenMin), (Fmt $s.GenMax), $s.N, (Fmt $s.Pre "0"), (Fmt $s.Load))
    Add-Line ("  estimated after F8 (customer just stopped): first words {0:0.0} s, complete answer {1:0.0} s" -f ($s.FirstWords / 1000), ($s.Complete / 1000))
}
if ($summary.Count -eq 0) { Add-Line "No configuration could be measured."; $report | Set-Content $reportPath -Encoding UTF8; exit 1 }

$bestCpu = $summary | Where-Object { $_.Engine -eq "CPU" } | Sort-Object Complete | Select-Object -First 1
$bestGpu = $summary | Where-Object { $_.Engine -ne "CPU" } | Sort-Object Complete | Select-Object -First 1
Add-Line ""
Add-Line "CPU versus GPU"
Add-Line ("-" * 72)
$useGpu = $false
if ($bestGpu -and $bestCpu) {
    Add-Line ("CPU best: {0} tok/s generate, {1} tok/s prompt, complete answer {2:0.0} s" -f (Fmt $bestCpu.Gen), (Fmt $bestCpu.Pre "0"), ($bestCpu.Complete / 1000))
    Add-Line ("GPU best: {0} tok/s generate, {1} tok/s prompt, complete answer {2:0.0} s" -f (Fmt $bestGpu.Gen), (Fmt $bestGpu.Pre "0"), ($bestGpu.Complete / 1000))
    $useGpu = $bestGpu.Complete -le 0.9 * $bestCpu.Complete
    if ($useGpu) { Add-Line "The GPU finished answers at least 10% faster here." }
    else { Add-Line "The GPU was not at least 10% faster here: keep the CPU engine (GPU layers = 0)." }
} else { Add-Line "Only the CPU engine was measured." }
$best = if ($useGpu) { $bestGpu } else { $bestCpu }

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
if ($useGpu) { Add-Line "Use the GPU: Settings -> AI -> GPU layers = 99 (AIVoice Copilot 0.5.0 or later; 0.4.0 always uses the CPU engine)." }
elseif ($best.Threads -gt 0) {
    $auto = $summary | Where-Object { $_.Engine -eq $best.Engine -and $_.Model -eq $best.Model -and $_.Threads -eq 0 } | Select-Object -First 1
    if (-not $auto -or $best.Gen -ge 1.10 * $auto.Gen) { Add-Line "Threads: set Settings -> AI -> Engine threads = $($best.Threads)." }
    else { Add-Line "Threads: keep the default (the difference is within measurement noise)." }
}
Add-Line ""
Add-Line "Notes"
Add-Line "- These figures are for the answer model alone, at normal priority. During a call, speech recognition also uses"
Add-Line "  1-2 cores, and AIVoice Copilot 0.5.0 runs the engine at below-normal priority by default so speech"
Add-Line "  recognition is never starved. Real answers are therefore somewhat slower."
Add-Line "  Use the real-call validation guide to measure the full app."
Add-Line "- Estimates assume the app's prompt cache (system prompt and profile already processed when F8 is pressed)."
Add-Line "- Raw numbers: $csvPath"
$report | Set-Content $reportPath -Encoding UTF8
Write-Host ""; Write-Host "Report saved to $reportPath" -ForegroundColor Green
