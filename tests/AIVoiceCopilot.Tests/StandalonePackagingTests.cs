using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Infrastructure.Models;
using Xunit;

namespace AIVoiceCopilot.Tests;

/// <summary>
/// 0.5.3 standalone executable: the default models and engines are embedded and unpacked beside the app
/// (<see cref="AppContext.BaseDirectory"/>). These tests point <see cref="ModelStore"/> at a temporary "unpacked bundle".
/// </summary>
[Collection(nameof(StandalonePackagingTests))]
public sealed class StandalonePackagingTests : IDisposable
{
    private readonly string _bundle = Path.Combine(Path.GetTempPath(), "aivc-bundle-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _savedModels = ModelStore.BundledModelsFolder;
    private readonly string _savedEngines = ModelStore.BundledEngineFolder;

    public StandalonePackagingTests()
    {
        Directory.CreateDirectory(Path.Combine(_bundle, "models", "sherpa", ModelCatalog.NemotronMultilingual.FileName));
        Directory.CreateDirectory(Path.Combine(_bundle, "engine"));
        Directory.CreateDirectory(Path.Combine(_bundle, "engine-vulkan"));
        File.WriteAllBytes(Path.Combine(_bundle, "models", ModelCatalog.DefaultFastLlm.FileName), new byte[4096]);
        File.WriteAllText(Path.Combine(_bundle, "models", "sherpa", ModelCatalog.NemotronMultilingual.FileName, "tokens.txt"), "a 0");
        File.WriteAllText(Path.Combine(_bundle, "engine", "llama-server.exe"), "");
        File.WriteAllText(Path.Combine(_bundle, "engine-vulkan", "llama-server.exe"), "");
        ModelStore.BundledModelsFolder = Path.Combine(_bundle, "models");
        ModelStore.BundledEngineFolder = _bundle;
    }

    public void Dispose()
    {
        ModelStore.BundledModelsFolder = _savedModels;
        ModelStore.BundledEngineFolder = _savedEngines;
        try { Directory.Delete(_bundle, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Built_in_models_are_found_without_the_users_models_folder()
    {
        var llm = ModelCatalog.DefaultFastLlm.FileName;
        Assert.StartsWith(_bundle, ModelStore.PathFor(llm));
        Assert.True(ModelStore.Exists(llm));
        Assert.True(ModelStore.IsBundled(llm));
        Assert.True(ModelStore.IsInstalled(ModelCatalog.DefaultFastLlm)); // no download offered on first launch
        Assert.Contains(llm, ModelStore.InstalledFiles(".gguf"));

        var speech = ModelCatalog.NemotronMultilingual;
        Assert.StartsWith(_bundle, ModelStore.StreamingModelPath(speech.FileName));
        Assert.True(ModelStore.IsInstalled(speech));
        Assert.True(ModelStore.IsBundled(speech.FileName));
        Assert.Contains(speech.FileName, ModelStore.InstalledStreamingModels());
    }

    [Fact]
    public void Downloads_and_deletes_only_touch_the_users_folder_never_the_executables_models()
    {
        Assert.StartsWith(ModelStore.ModelsFolder, ModelStore.UserPathFor(ModelCatalog.DefaultFastLlm.FileName));
        Assert.StartsWith(ModelStore.SherpaFolder, ModelStore.UserStreamingModelPath(ModelCatalog.NemotronMultilingual.FileName));

        // Names that exist only in the test bundle (never a real downloaded model of the user's).
        var id = Guid.NewGuid().ToString("N");
        var llm = new ModelInfo(ModelKind.Language, $"test-only-{id}.gguf", "test", "https://invalid", 4096, "MIT", "");
        var speech = new ModelInfo(ModelKind.StreamingSpeech, $"test-only-{id}", "test", "https://invalid", 1, "MIT", "");
        File.WriteAllBytes(Path.Combine(_bundle, "models", llm.FileName), new byte[4096]);
        Directory.CreateDirectory(Path.Combine(_bundle, "models", "sherpa", speech.FileName));
        File.WriteAllText(Path.Combine(_bundle, "models", "sherpa", speech.FileName, "tokens.txt"), "a 0");
        Assert.True(ModelStore.IsBundled(llm.FileName));

        ModelStore.Delete(llm);
        ModelStore.Delete(speech);
        Assert.True(File.Exists(Path.Combine(_bundle, "models", llm.FileName)));
        Assert.True(File.Exists(Path.Combine(_bundle, "models", "sherpa", speech.FileName, "tokens.txt")));
    }

    [Fact]
    public void A_model_that_is_not_built_in_still_resolves_to_the_users_folder()
    {
        var optional = ModelCatalog.SmolLm3.FileName;
        Assert.Equal(ModelStore.UserPathFor(optional), ModelStore.PathFor(optional));
        Assert.False(ModelStore.IsBundled(optional));
    }

    [Theory]
    [InlineData(false, "engine")]
    [InlineData(true, "engine-vulkan")]
    public void The_built_in_engines_are_used_CPU_by_default_and_Vulkan_with_GPU_layers(bool preferGpu, string folder)
    {
        var exe = ModelStore.FindEngine(preferGpu);
        Assert.Equal(Path.Combine(_bundle, folder, "llama-server.exe"), exe);
        Assert.True(ModelStore.IsInstalled(ModelCatalog.EngineCpu));
        Assert.True(ModelStore.IsInstalled(ModelCatalog.EngineVulkan));
    }

    [Fact]
    public void The_standalone_build_embeds_everything_in_one_file()
    {
        var csproj = File.ReadAllText(Path.Combine(Repo(), "src", "AIVoiceCopilot.App", "AIVoiceCopilot.App.csproj"));
        Assert.Contains("<IncludeAllContentForSelfExtract>true</IncludeAllContentForSelfExtract>", csproj);
        Assert.Contains("<IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>", csproj);
        Assert.Contains("<KeepNativesBesideExe Condition=\"'$(Standalone)' == 'true'\">false</KeepNativesBesideExe>", csproj);

        var script = File.ReadAllText(Path.Combine(Repo(), "build", "publish-standalone.ps1"));
        Assert.Contains("Files outside the executable", script); // the build fails if anything is left beside the exe
        foreach (var model in new[] { ModelCatalog.DefaultFastLlm, ModelCatalog.WhisperBase, ModelCatalog.NemotronMultilingual, ModelCatalog.ZipformerEnglish })
            Assert.Contains(model.FileName, script);
        Assert.Contains(ModelCatalog.DefaultFastLlm.SizeBytes.ToString(), script);
        Assert.Contains("engine-vulkan", script);
    }

    // ------------------------------------------------------------------ the payload appended to the executable

    /// <summary>Writes a fake "executable": some bundle bytes, then the payload exactly as publish-standalone.ps1 does.</summary>
    private string FakeExe(params (string Path, byte[] Data)[] files)
    {
        var exe = Path.Combine(_bundle, "fake.exe");
        using var fs = File.Create(exe);
        fs.Write(new byte[1000]); // the .NET bundle
        var entries = new List<PayloadFile>();
        foreach (var (path, data) in files)
        {
            entries.Add(new PayloadFile(path, fs.Position, data.Length, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data))));
            fs.Write(data);
        }
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = "test-" + Guid.NewGuid().ToString("N")[..8], totalBytes = files.Sum(f => (long)f.Data.Length),
            files = entries.Select(e => new { path = e.Path, offset = e.Offset, length = e.Length, sha256 = e.Sha256 }),
        });
        fs.Write(json);
        fs.Write(BitConverter.GetBytes((long)json.Length));
        fs.Write(System.Text.Encoding.ASCII.GetBytes(EmbeddedPayload.Magic));
        return exe;
    }

    [Fact]
    public void The_payload_is_unpacked_once_verified_and_used_for_models_and_engines()
    {
        var savedRoot = EmbeddedPayload.BuiltinRoot;
        EmbeddedPayload.BuiltinRoot = Path.Combine(_bundle, "builtin");
        try
        {
            Directory.CreateDirectory(Path.Combine(EmbeddedPayload.BuiltinRoot, "old-version")); // left by a previous exe
            var model = new byte[300_000]; Random.Shared.NextBytes(model);
            var exe = FakeExe(($"models\\{ModelCatalog.DefaultFastLlm.FileName}", model), ("engine\\llama-server.exe", new byte[] { 1, 2, 3 }));

            var index = EmbeddedPayload.ReadIndex(exe)!;
            Assert.Equal(2, index.Files.Count);
            Assert.False(EmbeddedPayload.IsExtracted(index));
            var reports = new List<double>();
            EmbeddedPayload.Extract(exe, index, new SyncProgress(reports.Add));
            Assert.True(EmbeddedPayload.IsExtracted(index));
            Assert.Equal(1, reports[^1]);
            Assert.Equal(model, File.ReadAllBytes(Path.Combine(EmbeddedPayload.FolderFor(index), "models", ModelCatalog.DefaultFastLlm.FileName)));
            Assert.False(Directory.Exists(Path.Combine(EmbeddedPayload.BuiltinRoot, "old-version"))); // the app's own old copy removed

            EmbeddedPayload.Use(index);
            Assert.StartsWith(EmbeddedPayload.FolderFor(index), ModelStore.PathFor(ModelCatalog.DefaultFastLlm.FileName));
            Assert.Equal(Path.Combine(EmbeddedPayload.FolderFor(index), "engine", "llama-server.exe"), ModelStore.FindEngine());
        }
        finally { EmbeddedPayload.BuiltinRoot = savedRoot; }
    }

    [Fact]
    public void A_damaged_executable_is_reported_and_nothing_half_unpacked_is_used()
    {
        var savedRoot = EmbeddedPayload.BuiltinRoot;
        EmbeddedPayload.BuiltinRoot = Path.Combine(_bundle, "builtin");
        try
        {
            var exe = FakeExe(("models\\a.gguf", new byte[5000]));
            var index = EmbeddedPayload.ReadIndex(exe)!;
            using (var fs = new FileStream(exe, FileMode.Open)) { fs.Seek(1000 + 10, SeekOrigin.Begin); fs.WriteByte(0xFF); } // corrupt a model byte

            var error = Assert.Throws<InvalidDataException>(() => EmbeddedPayload.Extract(exe, index, null));
            Assert.Contains("Download AIVoiceCopilot.exe again", error.Message);
            Assert.False(EmbeddedPayload.IsExtracted(index));
        }
        finally { EmbeddedPayload.BuiltinRoot = savedRoot; }
    }

    [Fact]
    public void A_development_build_has_no_payload()
    {
        var exe = Path.Combine(_bundle, "plain.exe");
        File.WriteAllBytes(exe, new byte[4096]);
        Assert.Null(EmbeddedPayload.ReadIndex(exe));
        Assert.Null(EmbeddedPayload.ReadIndex(Path.Combine(_bundle, "missing.exe")));
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
