using System.Text.Json;
using Concentus;
using Concentus.Oggfile;

namespace AIVoiceCopilot.LiveBench;

/// <summary>One test clip: 16 kHz mono PCM16 WAV plus its reference transcript.</summary>
internal sealed record SttClip(string Id, string Lang, string Wav, string Reference, string[] Terms);

/// <summary>
/// Builds the identical audio test set used for every provider:
/// - Multilingual LibriSpeech test split (CC BY 4.0) for English, Spanish and Portuguese, via the Hugging Face
///   datasets-server API (Opus audio decoded with Concentus, BSD);
/// - English sentences full of technical terms, synthesised with Windows text-to-speech (generated separately).
/// Each clip gets 0.5 s of leading and 1.2 s of trailing silence so end-of-utterance detection can fire.
/// </summary>
internal static class SttData
{
    public static async Task FetchMlsAsync(string outDir, int perLanguage)
    {
        Directory.CreateDirectory(outDir);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var clips = LoadIndex(outDir).Where(c => !c.Id.StartsWith("ds-")).ToList();
        // English: LibriSpeech test-clean (CC BY 4.0, FLAC); MLS English is not served by the datasets API.
        var sources = new[]
        {
            ("openslr/librispeech_asr", "all", "test.clean", "en", "text"),
            ("facebook/multilingual_librispeech", "spanish", "test", "es", "transcript"),
            ("facebook/multilingual_librispeech", "portuguese", "test", "pt", "transcript"),
        };
        foreach (var (dataset, config, split, lang, textField) in sources)
        {
          var taken = 0;
          foreach (var offset in new[] { 0, 400, 800, 1200, 1600, 2000 })
          {
            if (taken >= perLanguage) break;
            var url = $"https://datasets-server.huggingface.co/rows?dataset={dataset}&config={config}&split={split}&offset={offset}&length=60";
            string? body = null;
            for (var attempt = 0; body is null; attempt++)
            {
                try { body = await http.GetStringAsync(url); }
                catch (HttpRequestException) when (attempt < 6) { await Task.Delay(5000 * (attempt + 1)); }
            }
            using var doc = JsonDocument.Parse(body);
            var rows = doc.RootElement.GetProperty("rows").EnumerateArray().ToList();
            var perOffset = 0;
            // Take every 5th row (different speakers/chapters), keeping clips of 4–16 s (one utterance window).
            for (var i = 0; i < rows.Count && taken < perLanguage && perOffset < 3; i += 5)
            {
                var row = rows[i].GetProperty("row");
                var text = row.GetProperty(textField).GetString()!;
                var audio = row.GetProperty("audio")[0];
                var src = audio.GetProperty("src").GetString()!;
                var id = $"ds-{lang}-{row.GetProperty("id").GetString()}";
                var wav = Path.Combine(outDir, id + ".wav");
                short[] pcm16k;
                var bytes = await http.GetByteArrayAsync(src);
                pcm16k = audio.GetProperty("type").GetString() == "audio/flac" ? DecodeFlac16k(bytes) : Downsample3(DecodeOggOpus(bytes));
                var dur = pcm16k.Length / 16000.0;
                if (dur is < 4 or > 16) continue;
                WriteWav(wav, Pad(pcm16k));
                clips.Add(new SttClip(id, lang, wav, text, Array.Empty<string>()));
                taken++; perOffset++;
                Console.WriteLine($"{id}  {dur:F1}s  {text[..Math.Min(70, text.Length)]}");
            }
          }
        }
        SaveIndex(outDir, clips);
    }

    /// <summary>Adds clips synthesised by the PowerShell TTS script (wav + .txt + .terms files in a folder).</summary>
    public static void AddTts(string outDir, string ttsDir)
    {
        var adding = Directory.GetFiles(ttsDir, "*.wav").Select(w => "tts-en-" + Path.GetFileNameWithoutExtension(w)).ToHashSet();
        var clips = LoadIndex(outDir).Where(c => !adding.Contains(c.Id)).ToList();
        foreach (var wav in Directory.GetFiles(ttsDir, "*.wav").OrderBy(f => f))
        {
            var id = "tts-en-" + Path.GetFileNameWithoutExtension(wav);
            var dest = Path.Combine(outDir, id + ".wav");
            WriteWav(dest, Pad(ReadWav(wav)));
            var text = File.ReadAllText(Path.ChangeExtension(wav, ".txt")).Trim();
            var terms = File.ReadAllText(Path.ChangeExtension(wav, ".terms")).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            clips.Add(new SttClip(id, "en", dest, text, terms));
        }
        SaveIndex(outDir, clips);
        Console.WriteLine($"{clips.Count} clips in {outDir}");
    }

    public static List<SttClip> LoadIndex(string dir)
    {
        var path = Path.Combine(dir, "index.json");
        return File.Exists(path) ? JsonSerializer.Deserialize<List<SttClip>>(File.ReadAllText(path))! : new List<SttClip>();
    }

    private static void SaveIndex(string dir, List<SttClip> clips) =>
        File.WriteAllText(Path.Combine(dir, "index.json"), JsonSerializer.Serialize(clips, new JsonSerializerOptions { WriteIndented = true }));

    private static short[] DecodeFlac16k(byte[] data)
    {
        using var dec = new PureFlac.FlacStreamDecoder(new MemoryStream(data));
        if (dec.SampleRate != 16000 || dec.Channels != 1 || dec.BitsPerSample != 16) throw new InvalidDataException($"FLAC {dec.SampleRate} Hz {dec.Channels} ch {dec.BitsPerSample} bit");
        var ms = new MemoryStream();
        var buf = new byte[65536]; int n;
        while ((n = dec.Read(buf)) > 0) ms.Write(buf, 0, n);
        var s = new short[ms.Length / 2];
        Buffer.BlockCopy(ms.GetBuffer(), 0, s, 0, s.Length * 2);
        return s;
    }

    private static short[] DecodeOggOpus(byte[] data)
    {
        var decoder = OpusCodecFactory.CreateDecoder(48000, 1);
        var ogg = new OpusOggReadStream(decoder, new MemoryStream(data));
        var all = new List<short>();
        while (ogg.HasNextPacket)
        {
            var packet = ogg.DecodeNextPacket();
            if (packet is not null) all.AddRange(packet);
        }
        return all.ToArray();
    }

    /// <summary>48 kHz → 16 kHz with a 63-tap windowed-sinc low-pass (cut-off 7.2 kHz).</summary>
    private static short[] Downsample3(short[] x)
    {
        const int taps = 63;
        var h = new double[taps];
        double fc = 7200.0 / 48000.0, sum = 0;
        for (var i = 0; i < taps; i++)
        {
            var n = i - (taps - 1) / 2.0;
            var sinc = n == 0 ? 2 * fc : Math.Sin(2 * Math.PI * fc * n) / (Math.PI * n);
            var w = 0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (taps - 1));
            h[i] = sinc * w; sum += h[i];
        }
        for (var i = 0; i < taps; i++) h[i] /= sum;
        var y = new short[x.Length / 3];
        for (var o = 0; o < y.Length; o++)
        {
            double acc = 0; var c = o * 3;
            for (var k = 0; k < taps; k++) { var idx = c + k - taps / 2; if (idx >= 0 && idx < x.Length) acc += h[k] * x[idx]; }
            y[o] = (short)Math.Clamp(Math.Round(acc), short.MinValue, short.MaxValue);
        }
        return y;
    }

    private static short[] Pad(short[] pcm)
    {
        var lead = 16000 / 2; var tail = 16000 * 12 / 10;
        var r = new short[lead + pcm.Length + tail];
        Array.Copy(pcm, 0, r, lead, pcm.Length);
        return r;
    }

    public static short[] ReadWav(string path)
    {
        var b = File.ReadAllBytes(path);
        var pos = 12; int channels = 1, rate = 16000, bits = 16;
        while (pos + 8 <= b.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(b, pos, 4); var size = BitConverter.ToInt32(b, pos + 4);
            if (id == "fmt ") { channels = BitConverter.ToInt16(b, pos + 10); rate = BitConverter.ToInt32(b, pos + 12); bits = BitConverter.ToInt16(b, pos + 22); }
            if (id == "data")
            {
                if (channels != 1 || rate != 16000 || bits != 16) throw new InvalidDataException($"{path}: need 16 kHz mono PCM16 (got {rate} Hz, {channels} ch, {bits} bit)");
                var n = Math.Min(size, b.Length - pos - 8) / 2;
                var s = new short[n];
                Buffer.BlockCopy(b, pos + 8, s, 0, n * 2);
                return s;
            }
            pos += 8 + size + (size & 1);
        }
        throw new InvalidDataException(path + ": no data chunk");
    }

    public static void WriteWav(string path, short[] pcm)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + pcm.Length * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(16000); w.Write(32000); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(pcm.Length * 2);
        var bytes = new byte[pcm.Length * 2]; Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length); w.Write(bytes);
    }
}
