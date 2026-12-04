# Measuring AIVoice Copilot 0.5.1 on the target computer

This guide is for the computer the app will run on:

- **CPU:** Intel Core i5-10400 (6 cores, 12 threads);
- **RAM:** 32 GB;
- **GPU:** Intel UHD Graphics 630.

Further development decisions will be based on these measurements, not on the shared development server, which
was overloaded.

**0.5.1 is a test prerelease. It is not production-ready.** Everything here is free and local: no API key, no paid
service.

Time needed:

| Part | Time |
|---|---|
| Installation | 15 minutes, plus downloads |
| Configuration utility | 30–60 minutes |
| Validation kit, two call modes | 40–80 minutes |

## 1. Download

From <https://github.com/goldenDragon0501/MeetingCopilot/releases/tag/v0.5.1>, download these three files and their
`.sha256` files into one folder, for example `C:\AIVoiceCopilot-0.5.1`:

| File | What it is |
|---|---|
| `AIVoiceCopilot-0.5.1-win-x64.zip` | The app |
| `AIVoiceCopilot-configuration-utility-0.5.1.zip` | Compares Qwen2.5 1.5B and SmolLM3 3B, thread counts and the GPU |
| `AIVoiceCopilot-validation-kit-0.5.1.zip` | Measures the whole app in real call modes |

`AIVoiceCopilot-hardware-benchmark-0.5.1.zip` is optional: a quick CPU vs GPU check, no questions.

Check each download in PowerShell. The hash printed must equal the one in the matching `.sha256` file:

```powershell
cd C:\AIVoiceCopilot-0.5.1
Get-FileHash .\AIVoiceCopilot-0.5.1-win-x64.zip -Algorithm SHA256
Get-Content .\AIVoiceCopilot-0.5.1-win-x64.zip.sha256
```

Then right-click each ZIP → **Extract All…**, keeping the default folder names.

## 2. Prepare the computer

1. **Update the Intel graphics driver** from intel.com, for example with Intel Driver & Support Assistant. An old
   driver can make the Vulkan engine fail, or find no GPU.
2. **Power:**
   - Settings → System → Power: **Best performance**;
   - on a laptop, plug in the charger.
3. **Close other programs:** browsers, meeting apps, games and backups.
4. **Sound:** set the speaker volume **low but not muted**. The validation kit plays its test questions through the
   speakers.

## 3. Install the app

In the extracted `AIVoiceCopilot-0.5.1-win-x64` folder, open PowerShell (Shift + right-click → *Open PowerShell
window here*) and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Desktop
```

This installs into `%LOCALAPPDATA%\Programs\AIVoiceCopilot`, with Start menu and desktop shortcuts. It needs no
administrator rights and no .NET. An earlier version is replaced; its settings and models are kept.

Then start **AIVoice Copilot** and open **Settings** (gear icon):

1. **Speech:** download **Nemotron 3.5 multilingual** (450 MB).
2. **AI:** download **Qwen2.5 1.5B Instruct Q4_0** (1.1 GB).
3. **AI, optional:**
   - download **SmolLM3 3B** (1.9 GB) now, otherwise the configuration utility downloads it;
   - download **llama.cpp (GPU, Vulkan)**, otherwise the utility downloads it.
4. Click **Save** and close the app.

## 4. Run the configuration utility

Open the `AIVoiceCopilot-configuration-utility-0.5.1` folder and double-click **`Compare-Configurations.cmd`**.
Leave the computer alone until it finishes. It measures each model, Qwen2.5 1.5B and SmolLM3 3B, with:

- **CPU engine:** threads automatic, 4, 6, 8 and 12;
- **GPU engine (Vulkan, UHD 630):** all layers on the GPU.

It answers 6 questions per configuration, in two rounds. Then each model, in its fastest configuration, answers the
25 Portuguese and Spanish technical questions, for quality.

The report is saved in **`Desktop\AIVoiceCopilot-configuration`**. Its last part says:

- which model and settings to use, and why;
- the exact validation command for the next step.

To write those settings into the app automatically, run it again with `-Apply`. That repeats the measurement. Or
enter them yourself in Settings → AI:

- **Model for everyday answers:** the model file;
- **CPU threads** and **GPU layers**.

```powershell
powershell -ExecutionPolicy Bypass -File .\Compare-Configurations.ps1 -Apply
```

## 5. Run the validation kit with that configuration

The configuration utility measures the answer model alone. In a call, speech recognition runs at the same time.
This step measures the whole app, with spoken test questions.

Open the `AIVoiceCopilot-validation-kit-0.5.1` folder, open PowerShell there, and run the command the report printed.
For example:

```powershell
.\Run-Validation.cmd -Modes VoiceCall,Text -Model qwen2.5-1.5b-instruct-q4_0.gguf -Threads 0 -GpuLayers 0
```

The first run creates the 34 spoken questions with the Windows voices, which takes about a minute. Each call mode
then takes 20–40 minutes. Reports go to **`Desktop\AIVoiceCopilot-validation`**.

If the configuration utility recommended **SmolLM3 3B**, also validate Qwen2.5 1.5B, so that both models are measured
in the whole app:

```powershell
.\Run-Validation.cmd -Modes VoiceCall -Model qwen2.5-1.5b-instruct-q4_0.gguf -Threads 0 -GpuLayers 0
```

## 6. Send the results

Zip and send these two folders from the Desktop:

- `AIVoiceCopilot-configuration`
- `AIVoiceCopilot-validation`

They contain:

- the hardware description;
- the test questions and the model's answers;
- timings and load.

They contain no audio and nothing from your own calls.

**Also useful, if possible:** a short real call (a colleague as the customer, with their consent). Note what felt
slow or wrong, following [REAL-CALL-VALIDATION.md](REAL-CALL-VALIDATION.md).

## Undo

- **Settings:** `-Apply` keeps the previous settings as `%APPDATA%\AIVoiceCopilot\settings.json.before-configuration-<date>`.
  Copy it back over `settings.json` to undo.
- **Uninstall:** run `uninstall.ps1` in `%LOCALAPPDATA%\Programs\AIVoiceCopilot`. Add `-RemoveData` to also delete
  the models and settings.
