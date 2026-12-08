using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AIVoiceCopilot.Infrastructure.Models;

/// <summary>One file carried inside the executable: absolute offset in the .exe, length and SHA-256 (lower-case hex).</summary>
public sealed record PayloadFile(string Path, long Offset, long Length, string Sha256);

/// <summary>The table of contents of the embedded payload. <see cref="Id"/> changes whenever any file changes.</summary>
public sealed record PayloadIndex(string Id, long TotalBytes, IReadOnlyList<PayloadFile> Files);

/// <summary>
/// Standalone build (0.5.3): the AI engines and default models are appended to the end of AIVoiceCopilot.exe, after the
/// .NET single-file bundle, uncompressed. The .NET bundler cannot hold more than 2 GB (measured: an uncompressed 2.06 GB
/// bundle produced an empty file) and compressing the models made the first launch take 48 s with nothing on screen.
/// <para>
/// Layout of the end of the file: <c>[file bytes…][index JSON (UTF-8)][index length: int64 LE][magic "AIVCPAY1"]</c>.
/// On first launch the files are copied once into <c>%LOCALAPPDATA%\AIVoiceCopilot\builtin\&lt;id&gt;</c>, each checked
/// against its SHA-256; a progress window is shown meanwhile. Later launches only check that the files are present.
/// </para>
/// </summary>
public static class EmbeddedPayload
{
    public const string Magic = "AIVCPAY1";
    private const string CompleteMarker = ".complete";

    public static string BuiltinRoot { get; set; } = Path.Combine(ModelStore.Root, "builtin");

    /// <summary>The payload index of <paramref name="exePath"/>, or null when the file carries none (development builds).</summary>
    public static PayloadIndex? ReadIndex(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return null;
        using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length < 16) return null;
        var tail = new byte[16];
        fs.Seek(-16, SeekOrigin.End);
        fs.ReadExactly(tail);
        if (Encoding.ASCII.GetString(tail, 8, 8) != Magic) return null;
        var length = BitConverter.ToInt64(tail, 0);
        if (length <= 0 || length > 16 << 20 || length > fs.Length - 16) return null;
        var json = new byte[length];
        fs.Seek(-16 - length, SeekOrigin.End);
        fs.ReadExactly(json);
        return JsonSerializer.Deserialize<PayloadIndex>(json, JsonOptions);
    }

    public static string FolderFor(PayloadIndex index) => Path.Combine(BuiltinRoot, index.Id);

    /// <summary>Already unpacked: the completion marker exists and every file has its expected size.</summary>
    public static bool IsExtracted(PayloadIndex index)
    {
        var dir = FolderFor(index);
        if (!File.Exists(Path.Combine(dir, CompleteMarker))) return false;
        foreach (var f in index.Files)
        {
            var path = Path.Combine(dir, f.Path);
            if (!File.Exists(path) || new FileInfo(path).Length != f.Length) return false;
        }
        return true;
    }

    /// <summary>Free space needed on the drive of <see cref="BuiltinRoot"/> before unpacking.</summary>
    public static long RequiredBytes(PayloadIndex index) => index.TotalBytes + (64L << 20);

    /// <summary>
    /// Copies the payload into <see cref="FolderFor"/>, verifying every file, then removes older unpacked versions.
    /// Safe against two app instances starting at once (a named mutex) and against interruption (a .partial folder).
    /// </summary>
    public static void Extract(string exePath, PayloadIndex index, IProgress<double>? progress, CancellationToken ct = default)
    {
        using var mutex = new Mutex(false, @"Local\AIVoiceCopilot-builtin-" + index.Id);
        try { mutex.WaitOne(); } catch (AbandonedMutexException) { }
        try
        {
            if (IsExtracted(index)) { progress?.Report(1); return; }
            Directory.CreateDirectory(BuiltinRoot);
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(BuiltinRoot))!);
            if (drive.AvailableFreeSpace < RequiredBytes(index))
                throw new IOException($"AIVoice Copilot needs {RequiredBytes(index) / 1e9:0.0} GB of free space on {drive.Name} to unpack its built-in AI models (first launch only); {drive.AvailableFreeSpace / 1e9:0.0} GB is free.");

            var target = FolderFor(index);
            var partial = target + ".partial";
            if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
            Directory.CreateDirectory(partial);

            using var source = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
            var buffer = new byte[4 << 20];
            long done = 0;
            foreach (var file in index.Files)
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.GetFullPath(Path.Combine(partial, file.Path));
                if (!path.StartsWith(Path.GetFullPath(partial) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Invalid path in the embedded payload: " + file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    output.SetLength(file.Length);
                    source.Seek(file.Offset, SeekOrigin.Begin);
                    var left = file.Length;
                    while (left > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        var n = source.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                        if (n <= 0) throw new EndOfStreamException("The executable is incomplete (download it again).");
                        output.Write(buffer, 0, n);
                        hash.AppendData(buffer, 0, n);
                        left -= n;
                        done += n;
                        progress?.Report(index.TotalBytes > 0 ? (double)done / index.TotalBytes : 1);
                    }
                }
                if (!string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"The built-in file {file.Path} is damaged (checksum mismatch). Download AIVoiceCopilot.exe again.");
            }
            File.WriteAllText(Path.Combine(partial, CompleteMarker), index.Id);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            Directory.Move(partial, target);
            RemoveOtherVersions(index);
            progress?.Report(1);
        }
        finally { mutex.ReleaseMutex(); }
    }

    /// <summary>Points <see cref="ModelStore"/> at the unpacked built-in models and engines.</summary>
    public static void Use(PayloadIndex index)
    {
        var dir = FolderFor(index);
        ModelStore.BundledModelsFolder = Path.Combine(dir, "models");
        ModelStore.BundledEngineFolder = dir;
    }

    /// <summary>Older unpacked versions (from a previous AIVoiceCopilot.exe) are the app's own copies: removed when unused.</summary>
    private static void RemoveOtherVersions(PayloadIndex index)
    {
        foreach (var dir in Directory.EnumerateDirectories(BuiltinRoot))
        {
            if (string.Equals(Path.GetFileName(dir), index.Id, StringComparison.OrdinalIgnoreCase)) continue;
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { } // in use by a running older version
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
}
