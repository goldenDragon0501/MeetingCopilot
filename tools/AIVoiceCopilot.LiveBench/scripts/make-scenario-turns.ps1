param([string]$Out, [string]$Scenarios)
# Synthesises the English benchmark scenarios (LlmScenarios.cs, exported as "id|text" lines) as customer turns.
# Sentences are separated by short pauses, as a person speaks. Only English Windows voices exist on the test machine.
Add-Type -AssemblyName System.Speech
New-Item -ItemType Directory -Force $Out | Out-Null
$fmt = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
$i = 0
foreach ($line in Get-Content $Scenarios -Encoding UTF8) {
  $id, $text = $line -split '\|', 2
  $i++
  $s = New-Object System.Speech.Synthesis.SpeechSynthesizer
  $s.SelectVoice($(if ($i % 2) { 'Microsoft Zira Desktop' } else { 'Microsoft David Desktop' }))
  $s.SetOutputToWaveFile((Join-Path $Out "scn-$id.wav"), $fmt)
  $pb = New-Object System.Speech.Synthesis.PromptBuilder
  foreach ($sentence in ($text -split '(?<=[.?!,])\s+')) { $pb.AppendText($sentence); $pb.AppendBreak([TimeSpan]::FromMilliseconds(250)) }
  $s.Speak($pb)
  $s.Dispose()
  Set-Content -Path (Join-Path $Out "scn-$id.txt") -Value $text -Encoding UTF8
  Set-Content -Path (Join-Path $Out "scn-$id.terms") -Value "" -Encoding UTF8
}
"$i turns"
