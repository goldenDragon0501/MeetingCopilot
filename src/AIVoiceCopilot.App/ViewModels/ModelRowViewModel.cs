using System.Windows;
using System.Windows.Input;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Infrastructure.Models;

namespace AIVoiceCopilot.App.ViewModels;

/// <summary>A downloadable open model or engine build, with its install state and download progress.</summary>
public sealed class ModelRowViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;
    private double _progress;
    private bool _isDownloading;
    private string? _error;

    public ModelRowViewModel(ModelInfo info)
    {
        Info = info;
        DownloadCommand = new RelayCommand(async () => await DownloadAsync(), () => !IsDownloading);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsDownloading);
    }

    public ModelInfo Info { get; }
    public string Title => Info.DisplayName;
    public string Details => $"{Info.SizeText} · {Info.License} · {Info.Notes}";
    public bool IsInstalled => ModelStore.IsInstalled(Info);
    public bool CanDownload => !IsInstalled && !IsDownloading;
    public bool IsDownloading { get => _isDownloading; private set { if (Set(ref _isDownloading, value)) Changed(); } }
    public double Progress { get => _progress; private set { if (Set(ref _progress, value)) OnPropertyChanged(nameof(StatusText)); } }
    public string? Error { get => _error; private set { if (Set(ref _error, value)) OnPropertyChanged(nameof(StatusText)); } }

    public string StatusText => IsDownloading ? $"Downloading… {Progress:P0}"
        : Error is not null ? Error
        : IsInstalled ? (ModelStore.IsBundled(Info.FileName) ? "Built in" : "Installed") : "Not downloaded";

    public ICommand DownloadCommand { get; }
    public ICommand CancelCommand { get; }

    public event Action<ModelRowViewModel>? Installed;

    private async Task DownloadAsync()
    {
        Error = null;
        IsDownloading = true;
        _cts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<double>(p => Progress = p);
            await ModelStore.DownloadAsync(Info, progress, _cts.Token);
            Installed?.Invoke(this);
        }
        catch (OperationCanceledException)
        {
            Error = "Download cancelled";
        }
        catch (Exception ex)
        {
            Error = "Download failed: " + ex.Message;
        }
        finally
        {
            IsDownloading = false;
            _cts.Dispose();
            _cts = null;
            Changed();
        }
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(StatusText));
        Application.Current?.Dispatcher.InvokeAsync(CommandManager.InvalidateRequerySuggested);
    }
}
