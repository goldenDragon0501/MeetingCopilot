param([string]$Out)
# Realistic multi-sentence customer turns (pauses between sentences, elaboration, a correction, a late question).
Add-Type -AssemblyName System.Speech
New-Item -ItemType Directory -Force $Out | Out-Null
$turns = @(
  "We run a small logistics company with about forty drivers. Right now everything lives in spreadsheets, and it is getting messy. How long would it take to build a simple dispatch app?",
  "Our online store is on Shopify. We sell around two thousand orders a month. We want a dashboard that shows sales and stock in real time. Is that something you have done before?",
  "The current app is written in React Native. It crashes a lot on older Android phones. Actually, the bigger problem is the login, users get logged out every day. Where would you start?",
  "We are a clinic with three locations. We need online booking for patients, and reminders by text message. Security is really important to us. How would you handle patient data?",
  "Our API runs on Kubernetes in AWS. Under heavy load the pods keep restarting, and response times go up to several seconds. What would you check first?",
  "We have a budget of around fifteen thousand dollars. We need a mobile app and a small admin panel. Do you think that is realistic for a first version?"
)
$fmt = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
$i = 0
foreach ($t in $turns) {
  $i++
  $name = "turn{0:D2}" -f $i
  $s = New-Object System.Speech.Synthesis.SpeechSynthesizer
  $s.SelectVoice($(if ($i % 2) { 'Microsoft Zira Desktop' } else { 'Microsoft David Desktop' }))
  $s.Rate = -1
  $s.SetOutputToWaveFile((Join-Path $Out "$name.wav"), $fmt)
  $pb = New-Object System.Speech.Synthesis.PromptBuilder
  foreach ($sentence in ($t -split '(?<=[.?!])\s+')) { $pb.AppendText($sentence); $pb.AppendBreak([TimeSpan]::FromMilliseconds(550)) }
  $s.Speak($pb)
  $s.Dispose()
  Set-Content -Path (Join-Path $Out "$name.txt") -Value $t -Encoding UTF8
  Set-Content -Path (Join-Path $Out "$name.terms") -Value "" -Encoding UTF8
}
"$i turns"
