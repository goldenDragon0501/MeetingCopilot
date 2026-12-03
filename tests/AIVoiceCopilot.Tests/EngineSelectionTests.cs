using AIVoiceCopilot.Infrastructure.Models;
using Xunit;

namespace AIVoiceCopilot.Tests;

public class EngineSelectionTests
{
    private const string Bundled = @"C:\Apps\AIVoiceCopilot\engine\llama-server.exe";
    private const string Vulkan = @"C:\Data\AIVoiceCopilot\engine\llama-vulkan\llama-server.exe";
    private const string Cpu = @"C:\Data\AIVoiceCopilot\engine\llama-cpu\llama-server.exe";
    private static readonly string[] Order = { Bundled, Vulkan, Cpu };

    private static Func<string, bool> Present(params string[] files) => p => files.Contains(p);

    [Fact]
    public void GpuLayersSet_PrefersDownloadedVulkanOverBundledCpu()
    {
        Assert.Equal(Vulkan, ModelStore.ChooseEngine(Order, Present(Bundled, Vulkan), preferGpu: true));
    }

    [Fact]
    public void NoGpuLayers_KeepsBundledCpuEngine()
    {
        Assert.Equal(Bundled, ModelStore.ChooseEngine(Order, Present(Bundled, Vulkan), preferGpu: false));
    }

    [Fact]
    public void GpuRequestedButNotDownloaded_FallsBackToCpu()
    {
        Assert.Equal(Bundled, ModelStore.ChooseEngine(Order, Present(Bundled), preferGpu: true));
    }

    [Fact]
    public void NothingInstalled_ReturnsNull()
    {
        Assert.Null(ModelStore.ChooseEngine(Order, Present(), preferGpu: true));
    }

    [Theory]
    [InlineData(@"C:\x\llama-vulkan\llama-server.exe", true)]
    [InlineData(@"C:\x\llama-b12918-bin-win-vulkan-x64\llama-server.exe", true)]
    [InlineData(@"C:\x\engine\llama-server.exe", false)]
    public void RecognisesGpuBuilds(string path, bool gpu) => Assert.Equal(gpu, ModelStore.IsGpuEngine(path));
}
