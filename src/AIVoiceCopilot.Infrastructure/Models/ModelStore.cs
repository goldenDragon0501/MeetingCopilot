using System.Diagnostics;
using System.IO.Compression;
using AIVoiceCopilot.Core.AI;

namespace AIVoiceCopilot.Infrastructure.Models;

/// <summary>
/// Where open models and the llama.cpp engine live on disk, and how they are downloaded.
/// <list type="bullet">
/// <item>Models: <c>%LOCALAPPDATA%\AIVoiceCopilot\models</c> (any compatible .bin / .gguf file you copy there works too).</item>
/// <item>Engine: <c>engine\</c> next to the app (bundled with the release) or <c>%LOCALAPPDATA%\AIVoiceCopilot\engine\</c>.</item>
/// </list>
/// Downloads only ever come from the pinned URLs in <see cref="ModelCatalog"/>.
/// </summary>
public static class ModelStore
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
    {
        Timeout = Timeout.InfiniteTimeSpan,
        DefaultRequestHeaders = { { "User-Agent", "AIVoiceCopilot-model-downloader" } },
    };

    public static string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIVoiceCopilot");
    public static string ModelsFolder => Path.Combine(Root, "models");
    public static string EngineFolder => Path.Combine(Root, "engine");

    public static string PathFor(string fileName) => Path.Combine(ModelsFolder, fileName);

    public static bool Exists(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName) && File.Exists(PathFor(fileName)) && new FileInfo(PathFor(fileName)).Length > 1024;

    /// <summary>Model files present in the models folder with the given extension (".bin" for Whisper, ".gguf" for language models).</summary>
    public static IReadOnlyList<string> InstalledFiles(string extension)
    {
        if (!Directory.Exists(ModelsFolder)) return Array.Empty<string>();
        return Directory.EnumerateFiles(ModelsFolder, "*" + extension).Select(Path.GetFileName).OfType<string>()
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The llama.cpp server program. With <paramref name="preferGpu"/> (GPU layers &gt; 0) a downloaded Vulkan build wins;
    /// otherwise the CPU build bundled next to the app, then any downloaded build.
    /// </summary>
    public static string? FindEngine(bool preferGpu = false)
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "engine", "llama-server.exe"),
            Path.Combine(EngineFolder, ModelCatalog.EngineVulkan.FileName, "llama-server.exe"),
            Path.Combine(EngineFolder, ModelCatalog.EngineCpu.FileName, "llama-server.exe"),
        };
        if (Directory.Exists(EngineFolder))
            candidates.AddRange(Directory.EnumerateFiles(EngineFolder, "llama-server.exe", SearchOption.AllDirectories));
        return ChooseEngine(candidates, File.Exists, preferGpu);
    }

    /// <summary>Picks the engine from <paramref name="candidates"/> (in preference order). Before 0.5.0 the bundled CPU
    /// build always won, so a downloaded GPU build was never used.</summary>
    public static string? ChooseEngine(IEnumerable<string> candidates, Func<string, bool> exists, bool preferGpu)
    {
        var present = candidates.Where(exists).ToList();
        if (preferGpu)
        {
            var gpu = present.FirstOrDefault(IsGpuEngine);
            if (gpu is not null) return gpu;
        }
        return present.FirstOrDefault();
    }

    public static bool IsGpuEngine(string path) =>
        path.Contains(ModelCatalog.EngineVulkan.FileName, StringComparison.OrdinalIgnoreCase)
        || path.Contains("vulkan", StringComparison.OrdinalIgnoreCase);

    public static string SherpaFolder => Path.Combine(ModelsFolder, "sherpa");

    /// <summary>Folder of an extracted streaming speech model.</summary>
    public static string StreamingModelPath(string name) => Path.Combine(SherpaFolder, name);

    public static bool IsInstalled(ModelInfo info) => info.Kind switch
    {
        ModelKind.Engine => File.Exists(Path.Combine(EngineFolder, info.FileName, "llama-server.exe")),
        ModelKind.StreamingSpeech => File.Exists(Path.Combine(StreamingModelPath(info.FileName), "tokens.txt")),
        _ => Exists(info.FileName),
    };

    /// <summary>Downloads a model (or the engine zip, which is then extracted). Progress is 0..1.</summary>
    public static async Task DownloadAsync(ModelInfo info, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(info.Kind switch { ModelKind.Engine => EngineFolder, ModelKind.StreamingSpeech => SherpaFolder, _ => ModelsFolder });
        var target = info.Kind switch
        {
            ModelKind.Engine => Path.Combine(EngineFolder, info.FileName + ".zip"),
            ModelKind.StreamingSpeech => Path.Combine(SherpaFolder, info.FileName + ".tar.bz2"),
            _ => PathFor(info.FileName),
        };
        var partial = target + ".part";

        using (var response = await Http.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? info.SizeBytes;
            await using var source = await response.Content.ReadAsStreamAsync(ct);
            await using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
            {
                var buffer = new byte[1 << 20];
                long done = 0;
                var lastReport = Stopwatch.GetTimestamp();
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                    done += read;
                    if (Stopwatch.GetElapsedTime(lastReport).TotalMilliseconds > 150)
                    {
                        progress?.Report(total > 0 ? Math.Min(1, (double)done / total) : 0);
                        lastReport = Stopwatch.GetTimestamp();
                    }
                }
            }
        }
        File.Move(partial, target, overwrite: true);

        if (info.Kind == ModelKind.StreamingSpeech)
        {
            // .tar.bz2: bzip2 (SharpZipLib, MIT) + tar (System.Formats.Tar). The archive holds one top-level folder.
            var dir = StreamingModelPath(info.FileName);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            await using (var archive = File.OpenRead(target))
            await using (var bz = new ICSharpCode.SharpZipLib.BZip2.BZip2InputStream(archive))
                await System.Formats.Tar.TarFile.ExtractToDirectoryAsync(bz, SherpaFolder, overwriteFiles: true, ct);
            File.Delete(target);
        }

        if (info.Kind == ModelKind.Engine)
        {
            var dir = Path.Combine(EngineFolder, info.FileName);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            ZipFile.ExtractToDirectory(target, dir);
            File.Delete(target);
            // Some release zips nest everything in a folder: flatten so llama-server.exe sits at the top.
            if (!File.Exists(Path.Combine(dir, "llama-server.exe")))
            {
                var nested = Directory.EnumerateFiles(dir, "llama-server.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (nested is not null)
                    foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(nested)!))
                        File.Move(f, Path.Combine(dir, Path.GetFileName(f)), overwrite: true);
            }
            await File.WriteAllTextAsync(Path.Combine(dir, "VERSION.txt"), $"{info.DisplayName}\n{info.Url}\n", ct);
        }
        progress?.Report(1);
    }

    public static void Delete(ModelInfo info)
    {
        if (info.Kind == ModelKind.StreamingSpeech)
        {
            var dir = StreamingModelPath(info.FileName);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            return;
        }
        if (info.Kind == ModelKind.Engine)
        {
            var dir = Path.Combine(EngineFolder, info.FileName);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        else if (File.Exists(PathFor(info.FileName)))
        {
            File.Delete(PathFor(info.FileName));
        }
    }
}
