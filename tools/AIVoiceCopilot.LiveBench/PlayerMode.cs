using System.Diagnostics;
using NAudio.Wave;

namespace AIVoiceCopilot.LiveBench;

/// <summary>
/// The "customer" for the call-mode benchmark (<c>AIVoiceCopilot.exe --bench-callmode</c>). It plays spoken turns
/// through the default playback device, where the app hears them like a meeting app's audio (process loopback, or the
/// device in Audio Only mode). With <c>--video</c> it also shows an animated 640×360 window that the app links as the
/// customer's video, so Video Call mode does real thumbnail composition.
/// <para>Protocol (stdin/stdout, one line each): the player prints <c>READY id,id,…</c> (and <c>HWND n</c> with video);
/// then for each <c>PLAY id</c> it prints <c>START</c>, <c>ONSET</c> (speech starts), <c>SPEECHEND</c> (speech ends,
/// trailing silence excluded) and <c>DONE</c>. <c>QUIT</c> exits.</para>
/// </summary>
internal static class PlayerMode
{
    public static async Task<int> RunAsync(string dataDir, string prefix, bool video, bool silent = false)
    {
        var clips = SttData.LoadIndex(dataDir).Where(c => c.Id.StartsWith(prefix)).ToDictionary(c => c.Id);
        if (video) Console.WriteLine("HWND " + StartVideoWindow().ToInt64());
        Console.WriteLine("READY " + string.Join(",", clips.Keys));
        string? line;
        while ((line = Console.ReadLine()) is not null)
        {
            if (line.Trim() == "QUIT") break;
            if (!line.StartsWith("PLAY ")) continue;
            var id = line[5..].Trim();
            if (!clips.TryGetValue(id, out var clip)) { Console.WriteLine("ERROR unknown clip " + id); continue; }

            // The index stores paths relative to the folder it was made from: resolve them from the data folder.
            var wav = Path.IsPathRooted(clip.Wav) && File.Exists(clip.Wav) ? clip.Wav : Path.Combine(dataDir, Path.GetFileName(clip.Wav));
            var pcm = SttData.ReadWav(wav);
            var (onsetMs, offsetMs) = E2eBench.Bounds(pcm);
            var bytes = new byte[pcm.Length * 2];
            Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);
            if (silent)
            {
                // Text mode: nothing is listened to, so the same schedule runs without a playback device.
                var clock = Stopwatch.StartNew();
                Console.WriteLine($"START {id}");
                await Until(clock, onsetMs);
                Console.WriteLine($"ONSET {id}");
                await Until(clock, offsetMs);
                Console.WriteLine($"SPEECHEND {id}");
                await Until(clock, pcm.Length / 16.0);
                Console.WriteLine($"DONE {id}");
                continue;
            }
            using var stream = new RawSourceWaveStream(new MemoryStream(bytes), new WaveFormat(16000, 16, 1));
            // The remote-desktop virtual speaker occasionally refuses to open (E_ACCESSDENIED), or disappears while
            // the remote session reconnects (no default endpoint): retry for up to 10 s.
            NAudio.Wave.WasapiOut? output = null;
            for (var attempt = 0; output is null && attempt < 20; attempt++)
            {
                try
                {
                    var o = new NAudio.Wave.WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, 80);
                    try { o.Init(stream); output = o; }
                    catch { o.Dispose(); throw; }
                }
                catch (NAudio.CoreAudioApi.CoreAudioException) { stream.Position = 0; await Task.Delay(500); }
            }
            if (output is null) { Console.WriteLine($"ERROR playback device unavailable for {id}"); continue; }
            using var _ = output;
            var sw = Stopwatch.StartNew();
            output.Play();
            Console.WriteLine($"START {id}");
            await Until(sw, onsetMs);
            Console.WriteLine($"ONSET {id}");
            await Until(sw, offsetMs);
            Console.WriteLine($"SPEECHEND {id}");
            while (output.PlaybackState == PlaybackState.Playing) await Task.Delay(20);
            Console.WriteLine($"DONE {id}");
        }
        return 0;
    }

    private static async Task Until(Stopwatch sw, double ms)
    {
        var wait = ms - sw.Elapsed.TotalMilliseconds;
        if (wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(wait));
    }

    /// <summary>A window whose whole surface changes 30 times a second, like a video tile.</summary>
    private static IntPtr StartVideoWindow()
    {
        var ready = new TaskCompletionSource<IntPtr>();
        var thread = new Thread(() =>
        {
            var form = new VideoForm();
            form.Shown += (_, _) => ready.TrySetResult(form.Handle);
            System.Windows.Forms.Application.Run(form);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }

    private sealed class VideoForm : System.Windows.Forms.Form
    {
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 33 };
        private int _frame;

        public VideoForm()
        {
            Text = "AIVoice Copilot benchmark: customer video";
            ClientSize = new System.Drawing.Size(640, 360);
            StartPosition = System.Windows.Forms.FormStartPosition.Manual;
            Location = new System.Drawing.Point(40, 40);
            ShowInTaskbar = false;
            DoubleBuffered = true;
            _timer.Tick += (_, _) => { _frame++; Invalidate(); };
            _timer.Start();
        }

        protected override bool ShowWithoutActivation => true;

        protected override void OnPaint(System.Windows.Forms.PaintEventArgs e)
        {
            var g = e.Graphics;
            var hue = _frame * 3 % 360;
            using var bg = new System.Drawing.Drawing2D.LinearGradientBrush(ClientRectangle, FromHue(hue), FromHue((hue + 120) % 360), _frame % 360);
            g.FillRectangle(bg, ClientRectangle);
            var x = (int)(ClientSize.Width / 2 + Math.Sin(_frame / 15.0) * 220) - 40;
            var y = (int)(ClientSize.Height / 2 + Math.Cos(_frame / 11.0) * 110) - 40;
            g.FillEllipse(System.Drawing.Brushes.White, x, y, 80, 80);
            g.DrawString($"frame {_frame}", Font, System.Drawing.Brushes.Black, 8, 8);
        }

        private static System.Drawing.Color FromHue(int h)
        {
            double r = Math.Abs(h / 60.0 % 6 - 3) - 1, gg = 2 - Math.Abs(h / 60.0 % 6 - 2), b = 2 - Math.Abs(h / 60.0 % 6 - 4);
            static int C(double v) => (int)(Math.Clamp(v, 0, 1) * 255);
            return System.Drawing.Color.FromArgb(C(r), C(gg), C(b));
        }
    }
}
