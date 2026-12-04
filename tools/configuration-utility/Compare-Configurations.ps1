<#
.SYNOPSIS
  Finds the best answer-model configuration for AIVoice Copilot on THIS computer: Qwen2.5 1.5B versus SmolLM3 3B,
  CPU thread counts, and the GPU (Vulkan) engine. Optionally applies the result to the app's settings.

.DESCRIPTION
  Free and local. It needs an installed AIVoice Copilot 0.5.1 or later. The only internet access is the free,
  one-time download of what is missing, each file checked against its published SHA-256:
    - SmolLM3 3B Q4_K_M (1.9 GB, Hugging Face, Apache-2.0), unless it is already in the models folder;
    - the llama.cpp Vulkan engine that matches the app's engine (about 40 MB, GitHub), when a real GPU is present.

  Stage 1, speed sweep. Each model is measured with every configuration:
    - CPU engine with several thread counts (automatic, and counts around the number of physical cores);
    - Vulkan engine with the whole model on the GPU (GPU layers 99), if a Vulkan device is found.
  Each configuration answers the same 6 questions (2 English, 2 Portuguese, 2 Spanish) with the app's real prompts,
  answer grammar and conversation format (the bundled test player, LiveBench). Two rounds, in reverse order the
  second time, so that background load affects all configurations alike.

  Stage 2, speed and quality. Each model, in its fastest configuration, answers the 25 Portuguese and Spanish
  technical questions of the development benchmark (or all 102 questions with -Full). The report gives speed and
  quality side by side: expected concepts, answers that only ask back, the customer's language, echoes, invented
  commitments.

  A GPU is NOT assumed to be faster. The GPU is chosen only when it finished answers at least 10% faster than the
  best CPU configuration of the same model.

  Close AIVoice Copilot and heavy programs first. Plug in a laptop. It takes about 30-60 minutes.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\Compare-Configurations.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\Compare-Configurations.ps1 -Apply
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\Compare-Configurations.ps1 -Threads 0,4,6,8,12 -Full
#>
param(
    [int[]]$Threads = @(),            # empty = chosen from the CPU (automatic plus counts around the physical cores)
    [ValidateSet("auto", "skip", "force")][string]$Vulkan = "auto",
    [int]$Rounds = 2,
    [switch]$Full,                    # stage 2 with all 102 questions instead of the 25 Portuguese and Spanish ones
    [switch]$SkipQuality,             # stage 1 only
    [string]$QualityIds = "",         # stage 2 with these question ids instead (for a quick check), e.g. pt25,es25
    [switch]$Apply,                   # write the recommended model, threads and GPU layers to the app's settings
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath("Desktop")) "AIVoiceCopilot-configuration"),
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\AIVoiceCopilot"),
    [switch]$Force
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$Threads = @($Threads | ForEach-Object { "$_" -split "," } | Where-Object { $_ -ne "" } | ForEach-Object { [int]$_ })
$kit = $PSScriptRoot
$bench = Join-Path $kit "LiveBench\AIVoiceCopilot.LiveBench.exe"
$dataDir = Join-Path $env:LOCALAPPDATA "AIVoiceCopilot"
$modelsDir = Join-Path $dataDir "models"
$stamp = Get-Date -Format "yyyy-MM-dd_HHmmss"
$runDir = Join-Path $OutDir $stamp
New-Item -ItemType Directory -Force $runDir | Out-Null
$reportPath = Join-Path $OutDir "configuration-$stamp.txt"
$csvPath = Join-Path $OutDir "configuration-$stamp.csv"
$report = New-Object System.Collections.Generic.List[string]
function Add-Line([string]$s = "") { $report.Add($s); Write-Host $s }
function Save-Report { $report | Set-Content $reportPath -Encoding UTF8 }
$inv = [Globalization.CultureInfo]::InvariantCulture
function Fmt([double]$v, [string]$f = "0.0") { if ([double]::IsNaN($v)) { "n/a" } else { $v.ToString($f, $inv) } }
function Get-Median([double[]]$v) {
    $v = @($v | Where-Object { -not [double]::IsNaN($_) })
    if ($v.Count -eq 0) { return [double]::NaN }
    $s = $v | Sort-Object; $n = $s.Count
    if ($n % 2) { return [double]$s[($n - 1) / 2] } else { return ([double]$s[$n / 2 - 1] + [double]$s[$n / 2]) / 2 }
}
function Get-Load { (Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average }
function Invoke-Native([string]$exe, [string[]]$arguments) {
    $old = $ErrorActionPreference; $ErrorActionPreference = "Continue"
    try { (& $exe @arguments 2>&1 | ForEach-Object { "$_" }) -join "`n" } finally { $ErrorActionPreference = $old }
}
function Get-FreePort { $l = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0); $l.Start(); $p = $l.LocalEndpoint.Port; $l.Stop(); $p }

# The two candidates. Hashes are the files' published SHA-256 (Hugging Face LFS object ids).
$candidates = @(
    [pscustomobject]@{ Name = "Qwen2.5 1.5B"; File = "qwen2.5-1.5b-instruct-q4_0.gguf"; Size = 1066227232
        Sha = "dcd819ff094852c38faba6873d8ff0c9d51eadb2844539e52042ae5d647bbfdb"
        Url = "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_0.gguf" },
    [pscustomobject]@{ Name = "SmolLM3 3B"; File = "SmolLM3-Q4_K_M.gguf"; Size = 1915305312
        Sha = "8334b850b7bd46238c16b0c550df2138f0889bf433809008cc17a8b05761863e"
        Url = "https://huggingface.co/ggml-org/SmolLM3-3B-GGUF/resolve/main/SmolLM3-Q4_K_M.gguf" }
)
$sweepIds = "en09,en10,pt09,pt10,es09,es10"
$ptEsIds = "pt09,pt10,pt11,pt12,pt13,pt14,pt15,pt16,pt30,pt31,es09,es10,es11,es12,es13,es14,es15,es16,es30,pt07,pt08,pt33,es07,es08,es33"

# ---------- 0. Checks ----------
if (-not (Test-Path $bench)) { throw "The test player is missing: $bench. Extract the whole configuration utility folder." }
if ((Get-Process AIVoiceCopilot -ErrorAction SilentlyContinue) -and -not $Force) {
    Write-Host "AIVoice Copilot is running. Close it first so it does not compete for the CPU (or add -Force)." -ForegroundColor Yellow
    exit 2
}
$cpuExe = Join-Path $InstallDir "engine\llama-server.exe"
if (-not (Test-Path $cpuExe)) { throw "No llama.cpp engine found in $InstallDir\engine. Install AIVoice Copilot 0.5.1 first (install.ps1)." }

# ---------- 1. Hardware ----------
Add-Line "AIVoice Copilot configuration comparison  ($(Get-Date -Format 'yyyy-MM-dd HH:mm'))"
Add-Line ("=" * 78)
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$cs = Get-CimInstance Win32_ComputerSystem
$os = Get-CimInstance Win32_OperatingSystem
$gpus = @(Get-CimInstance Win32_VideoController)
$physical = [int](@(Get-CimInstance Win32_Processor | Measure-Object NumberOfCores -Sum).Sum)
$logical = [int](@(Get-CimInstance Win32_Processor | Measure-Object NumberOfLogicalProcessors -Sum).Sum)
$battery = Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue
$plan = (powercfg /getactivescheme 2>$null) -replace '^.*\((.*)\).*$', '$1'
$appExe = Join-Path $InstallDir "AIVoiceCopilot.exe"
$appVersion = if (Test-Path $appExe) { (Get-Item $appExe).VersionInfo.ProductVersion } else { "not found" }
Add-Line "App            : AIVoice Copilot $appVersion ($InstallDir)"
Add-Line "CPU            : $($cpu.Name.Trim()) ($physical cores, $logical logical, $($cpu.MaxClockSpeed) MHz max)"
Add-Line "RAM            : $(Fmt ($cs.TotalPhysicalMemory / 1GB)) GB total, $(Fmt ($os.FreePhysicalMemory / 1MB)) GB free"
Add-Line "Windows        : $($os.Caption) $($os.Version)"
Add-Line "Power plan     : $plan$(if ($battery) { "  | battery: $(if ($battery.BatteryStatus -eq 2) { 'plugged in' } else { 'ON BATTERY (slower)' })" })"
foreach ($g in $gpus) { Add-Line "GPU            : $($g.Name) (driver $($g.DriverVersion))" }
$realGpus = @($gpus | Where-Object { $_.Name -notmatch "Microsoft Basic|Remote|Virtual|Hyper-V|Jump Desktop|Virtual Display|Mobile Monitor|Parsec|Citrix|VMware SVGA|Standard VGA" })
$idleLoad = (1..5 | ForEach-Object { Get-Load; Start-Sleep -Milliseconds 800 } | Measure-Object -Average).Average
Add-Line "Background CPU : $(Fmt $idleLoad '0')% before the test$(if ($idleLoad -gt 20) { '  (HIGH: close other programs, the numbers will be slower than in a real call setup)' })"

# ---------- 2. Engines ----------
$engines = New-Object System.Collections.Generic.List[object]
$engines.Add([pscustomobject]@{ Name = "CPU"; Exe = $cpuExe; Gpu = $false })
$versionText = Invoke-Native $cpuExe @("--version")
$build = if ($versionText -match "build (\d+)") { "b$($Matches[1])" } else { $null }
Add-Line "CPU engine     : llama.cpp $(if ($build) { $build } else { '(version unknown)' })"
$vulkanDir = Join-Path $dataDir "engine\llama-vulkan"
$vkExe = Join-Path $vulkanDir "llama-server.exe"
$wantVulkan = ($Vulkan -eq "force") -or ($Vulkan -eq "auto" -and $realGpus.Count -gt 0)
if ($Vulkan -eq "auto" -and $realGpus.Count -eq 0) { Add-Line "GPU engine     : no GPU that can run Vulkan was found; only the CPU is tested." }
if ($wantVulkan -and -not (Test-Path $vkExe)) {
    if (-not $build) { Add-Line "GPU engine     : cannot tell the CPU engine's version, so the matching Vulkan engine is not downloaded." }
    else {
        # The same release the app downloads in Settings -> AI, into the same folder the app uses.
        $asset = "llama-$build-bin-win-vulkan-x64.zip"
        Add-Line "GPU engine     : downloading $asset (about 40 MB, free) ..."
        try {
            $zip = Join-Path $env:TEMP $asset
            Invoke-WebRequest "https://github.com/ggml-org/llama.cpp/releases/download/$build/$asset" -OutFile $zip -UseBasicParsing -Headers @{ "User-Agent" = "AIVoiceCopilot-configuration" }
            $expected = $null
            try {
                $rel = Invoke-RestMethod "https://api.github.com/repos/ggml-org/llama.cpp/releases/tags/$build" -Headers @{ "User-Agent" = "AIVoiceCopilot-configuration" }
                $digest = ($rel.assets | Where-Object { $_.name -eq $asset } | Select-Object -First 1).digest
                if ($digest -match "^sha256:([0-9a-f]{64})$") { $expected = $Matches[1] }
            } catch { }
            $actual = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
            if ($expected -and $expected -ne $actual) { throw "SHA-256 mismatch for $asset (expected $expected, got $actual)." }
            New-Item -ItemType Directory -Force $vulkanDir | Out-Null
            Expand-Archive $zip -DestinationPath $vulkanDir -Force
            Remove-Item $zip -ErrorAction SilentlyContinue
            Add-Line "GPU engine     : installed in $vulkanDir ($(if ($expected) { 'SHA-256 verified' } else { 'GitHub published no checksum' }))"
        } catch { Add-Line "GPU engine     : download failed ($($_.Exception.Message)); only the CPU is tested." }
    }
}
if ($wantVulkan -and (Test-Path $vkExe)) {
    $devices = Invoke-Native $vkExe @("--list-devices")
    $deviceLines = @($devices -split "\r?\n" | Where-Object { $_ -match "^\s*Vulkan\d+:" } | ForEach-Object { $_.Trim() })
    if ($deviceLines.Count -gt 0) {
        $engines.Add([pscustomobject]@{ Name = "GPU (Vulkan)"; Exe = $vkExe; Gpu = $true })
        Add-Line "GPU devices    : $($deviceLines -join '; ')"
    } else { Add-Line "GPU engine     : the Vulkan engine found no usable GPU device (update the graphics driver). Only the CPU is tested." }
}

# ---------- 3. Models ----------
foreach ($c in $candidates) {
    $path = Join-Path $modelsDir $c.File
    if ((Test-Path $path) -and (Get-Item $path).Length -eq $c.Size) { Add-Line "Model          : $($c.Name) ($($c.File)) present"; continue }
    Add-Line "Model          : downloading $($c.Name) ($([math]::Round($c.Size / 1GB, 1)) GB, free) ..."
    $tmp = "$path.download"
    New-Item -ItemType Directory -Force $modelsDir | Out-Null
    # BITS resumes after an interrupted connection; Invoke-WebRequest is the fallback.
    try { Start-BitsTransfer -Source $c.Url -Destination $tmp -DisplayName "AIVoice Copilot: $($c.Name)" }
    catch { Invoke-WebRequest $c.Url -OutFile $tmp -UseBasicParsing }
    $hash = (Get-FileHash $tmp -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $c.Sha) { Remove-Item $tmp -ErrorAction SilentlyContinue; throw "SHA-256 mismatch for $($c.File): expected $($c.Sha), got $hash." }
    Move-Item $tmp $path -Force
    Add-Line "Model          : $($c.Name) downloaded, SHA-256 verified"
}
Add-Line ""

# ---------- 4. Configurations ----------
if ($Threads.Count -eq 0) {
    $Threads = @(0, [math]::Max(2, $physical - 2), $physical, [math]::Min($logical, $physical + 2), $logical)
}
$Threads = @($Threads | Where-Object { $_ -ge 0 -and $_ -le $logical } | Select-Object -Unique)
$configs = New-Object System.Collections.Generic.List[object]
foreach ($t in $Threads) { $configs.Add([pscustomobject]@{ Engine = $engines[0]; Threads = $t; GpuLayers = 0; Label = "CPU, threads $(if ($t -eq 0) { 'auto' } else { $t })" }) }
foreach ($e in $engines | Where-Object { $_.Gpu }) { $configs.Add([pscustomobject]@{ Engine = $e; Threads = 0; GpuLayers = 99; Label = "GPU (Vulkan), GPU layers 99" }) }

function Read-Bench([string]$file) {
    $t = if (Test-Path $file) { Get-Content $file -Encoding UTF8 -Raw } else { "" }
    function Get-P50([string]$label) {
        if ($t -match "(?m)^\s*$([regex]::Escape($label))\s+P50 (\d+)") { [double]$Matches[1] } else { [double]::NaN }
    }
    function Get-P95([string]$label) {
        if ($t -match "(?m)^\s*$([regex]::Escape($label))\s+P50 \d+ \S+ . P95 (\d+)") { [double]$Matches[1] }
        elseif ($t -match "(?m)^\s*$([regex]::Escape($label))\s+P50 \d+ \S+ . P95 n/a \(<20 samples; max (\d+)\)") { [double]$Matches[1] }
        else { [double]::NaN }
    }
    function Get-Count([string]$label) { if ($t -match "$([regex]::Escape($label))[^:]*: (\d+)/(\d+)") { "$($Matches[1])/$($Matches[2])" } else { "n/a" } }
    $concepts = if ($t -match "expected concepts mentioned: (\d+)/(\d+) \((\d+)%\)") { "$($Matches[1])/$($Matches[2]) ($($Matches[3])%)" } else { "n/a" }
    [pscustomobject]@{
        FirstToken = Get-P50 "time to first token"; FirstSentence = Get-P50 "first spoken sentence"
        Complete = Get-P50 "complete response"; CompleteHigh = Get-P95 "complete response"; Gen = Get-P50 "generation speed"
        Answers = ([regex]::Matches($t, "(?m)^\[")).Count
        Valid = Get-Count "valid format"; Concepts = $concepts; AskBack = Get-Count "answers that only ask questions back"
        Language = Get-Count "answered in the customer's language"; Echo = Get-Count "answers that only repeat the customer"
        Invented = Get-Count "answers with invented price/deadline commitments"; Words = Get-P50 "spoken answer length"
    }
}

function Invoke-Config($model, $config, [string]$ids, [string]$tag) {
    $port = Get-FreePort
    $log = Join-Path $runDir "engine-$tag.log"
    $engineArgs = @("-m", "`"$(Join-Path $modelsDir $model.File)`"", "--host", "127.0.0.1", "--port", "$port", "-c", "4096", "-np", "1", "--jinja", "--no-webui")
    if ($config.Threads -gt 0) { $engineArgs += @("-t", "$($config.Threads)") }
    if ($config.GpuLayers -gt 0) { $engineArgs += @("-ngl", "$($config.GpuLayers)") }
    $proc = Start-Process -FilePath $config.Engine.Exe -ArgumentList $engineArgs -WindowStyle Hidden -PassThru -RedirectStandardError $log -RedirectStandardOutput "$log.out"
    try {
        $deadline = (Get-Date).AddMinutes(4); $ready = $false
        while ((Get-Date) -lt $deadline -and -not $proc.HasExited) {
            try { if ((Invoke-RestMethod "http://127.0.0.1:$port/health" -TimeoutSec 2).status -eq "ok") { $ready = $true; break } } catch { }
            Start-Sleep -Milliseconds 400
        }
        if (-not $ready) { Write-Host "  engine did not start (log: $log)" -ForegroundColor Yellow; return $null }
        $out = Join-Path $runDir "answers-$tag.txt"
        $load = Get-Load
        $old = $ErrorActionPreference; $ErrorActionPreference = "Continue"
        $selection = if ($ids -eq "full") { @("--set", "full") } else { @("--ids", $ids) }
        & $bench llm --url "http://127.0.0.1:$port/v1/" --model "$($model.Name) | $($config.Label)" --repeats 1 @selection --pid $proc.Id --out $out 2>&1 | Out-Null
        $ErrorActionPreference = $old
        $r = Read-Bench $out
        $r | Add-Member -NotePropertyName Load -NotePropertyValue $load
        return $r
    } finally {
        if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
        Remove-Item "$log.out" -ErrorAction SilentlyContinue
    }
}

# ---------- 5. Stage 1: speed sweep ----------
Add-Line "Stage 1: speed of every configuration (6 questions: 2 English, 2 Portuguese, 2 Spanish; $Rounds round$(if ($Rounds -ne 1) { "s" }))"
Add-Line ("-" * 78)
$rows = New-Object System.Collections.Generic.List[object]
$jobs = New-Object System.Collections.Generic.List[object]
foreach ($m in $candidates) { foreach ($c in $configs) { $jobs.Add([pscustomobject]@{ Model = $m; Config = $c }) } }
$i = 0
for ($round = 1; $round -le $Rounds; $round++) {
    $order = $jobs.ToArray(); if ($round % 2 -eq 0) { [array]::Reverse($order) }
    foreach ($j in $order) {
        $i++
        Write-Host ("[{0}/{1}] round {2}: {3} | {4}" -f $i, ($jobs.Count * $Rounds), $round, $j.Model.Name, $j.Config.Label) -ForegroundColor Cyan
        $r = Invoke-Config $j.Model $j.Config $sweepIds ("sweep-r$round-" + ($j.Model.File -replace '\W', '') + "-" + ($j.Config.Label -replace '\W', ''))
        if (-not $r -or [double]::IsNaN($r.Complete)) { Write-Host "  no result" -ForegroundColor Yellow; continue }
        Write-Host ("  complete answer P50 {0:0.0} s, first token {1:0.0} s, {2} tok/s, background {3}%" -f ($r.Complete / 1000), ($r.FirstToken / 1000), (Fmt $r.Gen '0'), $r.Load)
        $rows.Add([pscustomobject]@{ stage = 1; round = $round; model = $j.Model.Name; configuration = $j.Config.Label
            first_token_ms = $r.FirstToken; first_sentence_ms = $r.FirstSentence; complete_ms = $r.Complete; gen_tok_s = $r.Gen; background_load_pct = $r.Load })
    }
}
$rows | Export-Csv $csvPath -NoTypeInformation -Encoding UTF8

$best = @{}
foreach ($m in $candidates) {
    Add-Line ""
    Add-Line "$($m.Name)"
    $summary = foreach ($c in $configs) {
        $mine = @($rows | Where-Object { $_.model -eq $m.Name -and $_.configuration -eq $c.Label })
        if ($mine.Count -eq 0) { Add-Line ("  {0,-30} not measured" -f $c.Label); continue }
        $s = [pscustomobject]@{ Config = $c; Complete = (Get-Median $mine.complete_ms); FirstToken = (Get-Median $mine.first_token_ms)
            Sentence = (Get-Median $mine.first_sentence_ms); Gen = (Get-Median $mine.gen_tok_s); N = $mine.Count }
        Add-Line ("  {0,-30} complete answer {1,5} s | first spoken sentence {2,5} s | first token {3,5} s | {4,3} tok/s" -f $c.Label,
            (Fmt ($s.Complete / 1000)), (Fmt ($s.Sentence / 1000)), (Fmt ($s.FirstToken / 1000)), (Fmt $s.Gen '0'))
        $s
    }
    $bestCpu = @($summary | Where-Object { $_.Config.GpuLayers -eq 0 } | Sort-Object Complete)[0]
    $bestGpu = @($summary | Where-Object { $_.Config.GpuLayers -gt 0 } | Sort-Object Complete)[0]
    $choice = $bestCpu
    if ($bestGpu -and $bestCpu -and $bestGpu.Complete -le 0.9 * $bestCpu.Complete) { $choice = $bestGpu }
    # A thread count is worth setting only if it beats automatic by more than 10%; otherwise keep automatic.
    $auto = @($summary | Where-Object { $_.Config.GpuLayers -eq 0 -and $_.Config.Threads -eq 0 })[0]
    if ($choice -and $choice.Config.GpuLayers -eq 0 -and $auto -and $choice.Complete -gt 0.9 * $auto.Complete) { $choice = $auto }
    if ($choice) {
        $best[$m.Name] = $choice
        $why = if ($choice.Config.GpuLayers -gt 0) { "GPU at least 10% faster than the best CPU setting" }
               elseif ($bestGpu) { "GPU not at least 10% faster than the CPU" } else { "CPU only" }
        Add-Line "  -> chosen: $($choice.Config.Label) ($why)"
    }
}
Save-Report

# ---------- 6. Stage 2: speed and quality ----------
$quality = @{}
if (-not $SkipQuality) {
    $qIds = if ($QualityIds) { $QualityIds } elseif ($Full) { "full" } else { $ptEsIds }
    $qText = if ($QualityIds) { "questions $QualityIds" } elseif ($Full) { "all 102 questions (English, Portuguese, Spanish)" } else { "the 25 Portuguese and Spanish technical questions" }
    Add-Line ""
    Add-Line "Stage 2: speed and quality in the chosen configuration ($qText)"
    Add-Line ("-" * 78)
    foreach ($m in $candidates) {
        if (-not $best.ContainsKey($m.Name)) { continue }
        Write-Host "Stage 2: $($m.Name) | $($best[$m.Name].Config.Label) ..." -ForegroundColor Cyan
        $r = Invoke-Config $m $best[$m.Name].Config $qIds ("quality-" + ($m.File -replace '\W', ''))
        if ($r) { $quality[$m.Name] = $r }
    }
    $fmtRow = "  {0,-44} {1,-22} {2,-22}"
    $names = @($candidates | Where-Object { $quality.ContainsKey($_.Name) } | ForEach-Object { $_.Name })
    if ($names.Count -gt 0) {
        Add-Line ($fmtRow -f "", $names[0], $(if ($names.Count -gt 1) { $names[1] } else { "" }))
        Add-Line ($fmtRow -f "Configuration", $best[$names[0]].Config.Label, $(if ($names.Count -gt 1) { $best[$names[1]].Config.Label } else { "" }))
        function Row([string]$label, [scriptblock]$value) {
            $v = @($names | ForEach-Object { & $value $quality[$_] })
            Add-Line ($fmtRow -f $label, $v[0], $(if ($v.Count -gt 1) { $v[1] } else { "" }))
        }
        Row "Answers" { param($r) "$($r.Answers)" }
        Row "Time to first token (P50)" { param($r) "$(Fmt ($r.FirstToken / 1000)) s" }
        Row "First spoken sentence (P50)" { param($r) "$(Fmt ($r.FirstSentence / 1000)) s" }
        Row "Complete response (P50)" { param($r) "$(Fmt ($r.Complete / 1000)) s" }
        Row "Complete response (P95)" { param($r) "$(Fmt ($r.CompleteHigh / 1000)) s" }
        Row "Generation speed (P50)" { param($r) "$(Fmt $r.Gen '0') tok/s" }
        Row "Spoken answer length (P50)" { param($r) "$(Fmt $r.Words '0') words" }
        Row "Valid (answer + exactly two questions)" { param($r) $r.Valid }
        Row "Expected concepts mentioned" { param($r) $r.Concepts }
        Row "Answers that only ask questions back" { param($r) $r.AskBack }
        Row "Answered in the customer's language" { param($r) $r.Language }
        Row "Answers that only repeat the customer" { param($r) $r.Echo }
        Row "Invented price/deadline commitments *" { param($r) $r.Invented }
        Add-Line "  * The model alone. In the app, the price and budget guards regenerate such answers."
        foreach ($n in $names) {
            $r = $quality[$n]
            $rows.Add([pscustomobject]@{ stage = 2; round = 1; model = $n; configuration = $best[$n].Config.Label
                first_token_ms = $r.FirstToken; first_sentence_ms = $r.FirstSentence; complete_ms = $r.Complete; gen_tok_s = $r.Gen; background_load_pct = $r.Load })
        }
        $rows | Export-Csv $csvPath -NoTypeInformation -Encoding UTF8
    }
}

# ---------- 7. Recommendation ----------
Add-Line ""
Add-Line "Recommendation"
Add-Line ("-" * 78)
# Rule, stated so it can be checked against the numbers above: SmolLM3 is recommended only when it is fast enough
# for a live call on this computer (complete answer P50 <= 6 s and P95 <= 12 s in stage 2) AND it answered better
# (more expected concepts, or fewer answers that only ask back). Otherwise Qwen2.5 1.5B, which is the default.
$qwen = $candidates[0]; $smol = $candidates[1]
$pick = $qwen
$reason = "the default; SmolLM3 was not measured in stage 2"
if ($quality.ContainsKey($smol.Name) -and $quality.ContainsKey($qwen.Name)) {
    $s = $quality[$smol.Name]; $qw = $quality[$qwen.Name]
    $pct = { param($t) if ($t -match "\((\d+)%\)") { [int]$Matches[1] } else { -1 } }
    $asks = { param($t) if ($t -match "^(\d+)/") { [int]$Matches[1] } else { 999 } }
    $fast = ($s.Complete -le 6000) -and (-not [double]::IsNaN($s.CompleteHigh)) -and ($s.CompleteHigh -le 12000)
    $better = ((& $pct $s.Concepts) -gt (& $pct $qw.Concepts)) -or ((& $asks $s.AskBack) -lt (& $asks $qw.AskBack))
    if ($fast -and $better) { $pick = $smol; $reason = "complete answers P50 $(Fmt ($s.Complete / 1000)) s / P95 $(Fmt ($s.CompleteHigh / 1000)) s (within 6 s / 12 s) with better answers" }
    elseif (-not $fast) { $reason = "SmolLM3 is too slow here for a live call (complete answer P50 $(Fmt ($s.Complete / 1000)) s, P95 $(Fmt ($s.CompleteHigh / 1000)) s; the limit is 6 s / 12 s)" }
    else { $reason = "SmolLM3 was fast enough but did not answer better here" }
} elseif ($SkipQuality) { $reason = "stage 2 was skipped (-SkipQuality); Qwen2.5 1.5B stays the default" }
$cfg = $best[$pick.Name]
if (-not $cfg) { Add-Line "No configuration of $($pick.Name) could be measured; nothing to recommend."; Save-Report; exit 1 }
Add-Line "Model        : $($pick.Name) ($($pick.File)) - $reason"
Add-Line "Engine       : $($cfg.Config.Label)"
Add-Line "Settings     : Settings -> AI: Model for everyday answers '$($pick.File)', CPU threads $(if ($cfg.Config.Threads -eq 0) { '0 (automatic)' } else { $cfg.Config.Threads }), GPU layers $($cfg.Config.GpuLayers)."
Add-Line "Next step    : measure the whole app with this configuration (speech recognition shares the CPU):"
Add-Line "               in the validation kit folder, run: Run-Validation.cmd -Modes VoiceCall,Text -Model $($pick.File) -Threads $($cfg.Config.Threads) -GpuLayers $($cfg.Config.GpuLayers)"

if ($Apply) {
    $settingsPath = Join-Path $env:APPDATA "AIVoiceCopilot\settings.json"
    if (Get-Process AIVoiceCopilot -ErrorAction SilentlyContinue) { Add-Line "Not applied: AIVoice Copilot is running. Close it and run again with -Apply." }
    elseif (-not (Test-Path $settingsPath)) { Add-Line "Not applied: $settingsPath does not exist yet. Start AIVoice Copilot once, close it, and run again with -Apply." }
    else {
        $backup = "$settingsPath.before-configuration-$stamp"
        Copy-Item $settingsPath $backup
        $json = Get-Content $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $json.Ai.LocalFastModelFile = $pick.File
        $json.Ai.EngineThreads = [int]$cfg.Config.Threads
        $json.Ai.EngineGpuLayers = [int]$cfg.Config.GpuLayers
        # The presets (Balanced, ...) choose Qwen2.5 1.5B; another model needs the Custom mode to stay selected.
        if ($pick.File -ne $qwen.File) { $json.Mode = "Custom" }
        $text = $json | ConvertTo-Json -Depth 32
        [IO.File]::WriteAllText($settingsPath, $text, (New-Object Text.UTF8Encoding $false))
        Add-Line "Applied      : $settingsPath updated (backup: $backup)."
    }
} else { Add-Line "Not applied  : run again with -Apply to write these settings, or set them in Settings -> AI." }

Add-Line ""
Add-Line "Notes"
Add-Line "- The model engine ran alone at normal priority. In a call, speech recognition also needs 1-2 cores and the app"
Add-Line "  runs the engine at below-normal priority: confirm with the validation kit before deciding."
Add-Line "- Every answer, with its timings, is in $runDir; the measurements are in $csvPath."
Save-Report
Write-Host ""; Write-Host "Report saved to $reportPath" -ForegroundColor Green
