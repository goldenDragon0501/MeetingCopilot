param([string]$Out)
Add-Type -AssemblyName System.Speech
New-Item -ItemType Directory -Force $Out | Out-Null
$items = @(
  @("We deploy the API on Kubernetes and store everything in PostgreSQL.", "API|Kubernetes|PostgreSQL"),
  @("The front end is React with TypeScript, and the mobile app uses React Native.", "React|TypeScript|React Native"),
  @("Our Shopify store syncs orders to the ERP every fifteen minutes.", "Shopify|ERP"),
  @("Can you integrate Stripe payments and send webhooks to our Node service?", "Stripe|webhooks|Node"),
  @("We cache sessions in Redis and run the workers in Docker containers.", "Redis|Docker"),
  @("The data pipeline uses Kafka and writes to a Snowflake warehouse.", "Kafka|Snowflake"),
  @("We need single sign-on with Azure Active Directory and OAuth.", "single sign-on|Azure|OAuth"),
  @("The dashboard should query BigQuery and refresh every thirty seconds.", "dashboard|BigQuery"),
  @("Our GraphQL gateway sits in front of three microservices on AWS Lambda.", "GraphQL|microservices|AWS Lambda"),
  @("Would you use Flutter or Kotlin for the Android version?", "Flutter|Kotlin|Android")
)
$fmt = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
$i = 0
foreach ($it in $items) {
  $i++
  $name = "tech{0:D2}" -f $i
  $s = New-Object System.Speech.Synthesis.SpeechSynthesizer
  $s.SelectVoice($(if ($i % 2) { 'Microsoft David Desktop' } else { 'Microsoft Zira Desktop' }))
  $s.SetOutputToWaveFile((Join-Path $Out "$name.wav"), $fmt)
  $s.Speak($it[0])
  $s.Dispose()
  Set-Content -Path (Join-Path $Out "$name.txt") -Value $it[0] -Encoding UTF8
  Set-Content -Path (Join-Path $Out "$name.terms") -Value $it[1] -Encoding UTF8
}
Get-ChildItem $Out | Measure-Object | Select-Object Count
