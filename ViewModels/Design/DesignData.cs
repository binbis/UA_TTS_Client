#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using UA_TTS_Client.Core.Enums;
using UA_TTS_Client.Core.Interfaces;
using UA_TTS_Client.Core.Models;
using UA_TTS_Client.ViewModels.Components;
using UA_TTS_Client.ViewModels.Tabs;

namespace UA_TTS_Client.ViewModels.Design;

/// <summary>
/// Preview data for XAML in Rider.
/// </summary>
/// <remarks>
/// Used only by the designer: the code-behind of the corresponding View sets it as the
/// <c>DataContext</c> when <c>Design.IsDesignMode</c> is true. While the application runs,
/// all ViewModels are created through DI with real services.
/// </remarks>
public static class DesignData
{
    private static readonly AppConfig PreviewConfig = new();

    /// <summary>Mini player with a fake audio service.</summary>
    public static PlaybackControlViewModel Playback { get; } =
        new(PreviewConfig, new PreviewAudioPlayer(), new PreviewFragmentPlaybackService(),
            NullLogger<PlaybackControlViewModel>.Instance);

    /// <summary>Settings tab with test voices.</summary>
    public static SettingsViewModel Settings { get; } = CreateSettings();

    /// <summary>Quick TTS tab with test text.</summary>
    public static QuickTtsViewModel QuickTts { get; } =
        new(new PreviewClipboard(), new PreviewTextChunker(), Settings, Playback,
            new PreviewAudioExportService(),
            NullLogger<QuickTtsViewModel>.Instance);

    /// <summary>Reader tab with test data.</summary>
    public static ReaderViewModel Reader { get; } =
        new(new PreviewFileOpenDialogService(), new PreviewBookExportService(), new PreviewManifestStore(),
            new PreviewTextChunker(), Settings, NullLogger<ReaderViewModel>.Instance);

    /// <summary>Main window ViewModel for the window preview.</summary>
    public static MainWindowViewModel MainWindow { get; } =
        new(QuickTts, Settings, Reader, Playback, new PreviewTtsApiClient(), new PreviewHotkeyService(),
            NullLogger<MainWindowViewModel>.Instance);

    private static SettingsViewModel CreateSettings()
    {
        var viewModel = new SettingsViewModel(
            new PreviewSettingsService(),
            new PreviewTtsApiClient(),
            Playback,
            new PreviewServerProcessService(),
            new PreviewFolderPickerService(),
            PreviewConfig,
            NullLogger<SettingsViewModel>.Instance)
        {
            Voices = ["Вероніка Дорош", "Денис Денисенко"],
            SelectedVoice = "Вероніка Дорош",
            StatusMessage = "Дані для прев'ю"
        };

        return viewModel;
    }
}

/// <summary>Fake audio service that plays nothing.</summary>
file sealed class PreviewAudioPlayer : IAudioPlayerService
{
    public PlaybackState State => PlaybackState.Idle;

    public double Volume => 1.0;

    public event EventHandler<PlaybackState>? StateChanged
    {
        add { }
        remove { }
    }

    public event EventHandler? TrackEnded
    {
        add { }
        remove { }
    }

    public Task PlayAsync(byte[] wavData, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public void Pause()
    {
    }

    public void Resume()
    {
    }

    public void Stop()
    {
    }

    public void SetVolume(double volume)
    {
    }
}

/// <summary>Fake fragment queue for previews.</summary>
file sealed class PreviewFragmentPlaybackService : IFragmentPlaybackService
{
    public event EventHandler<FragmentStartedEventArgs>? FragmentStarted
    {
        add { }
        remove { }
    }

    public event EventHandler<BatchCompletedEventArgs>? BatchCompleted
    {
        add { }
        remove { }
    }

    public event EventHandler? QueueCompleted
    {
        add { }
        remove { }
    }

    public event EventHandler<Exception>? Failed
    {
        add { }
        remove { }
    }

    public bool HasQueue => false;

    public bool IsBatchPending => false;

    public int CurrentFragment => 0;

    public int TotalFragments => 0;

    public int CurrentBatch => 0;

    public int TotalBatches => 0;

    public Task StartAsync(
        IReadOnlyList<TextFragment> fragments,
        SpeechQueueOptions options,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task ContinueAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public void Pause()
    {
    }

    public void Resume()
    {
    }

    public void Stop()
    {
    }
}

/// <summary>Fake server process controller for previews.</summary>
file sealed class PreviewServerProcessService : IServerProcessService
{
    public ServerProcessState State => ServerProcessState.NotRunning;

    public bool IsStartedByClient => false;

    public string LogFilePath => "/home/user/.local/share/ua-tts/logs/server.log";

    public event EventHandler? StateChanged
    {
        add { }
        remove { }
    }

    public string GetDefaultExecutablePath() => "/home/user/UA_TTS/Server/UA_TTS_Server";

    public Task StartAsync(string? executablePath, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<IReadOnlyList<string>> ReadLogTailAsync(int lineCount, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>([]);
}

/// <summary>Fake text chunker for previews.</summary>
file sealed class PreviewTextChunker : ITextChunker
{
    public int AlgorithmVersion => 1;

    public IReadOnlyList<TextFragment> Split(string text, TextChunkingOptions options)
        => string.IsNullOrWhiteSpace(text) ? [] : [new TextFragment(1, text.Trim())];
}

/// <summary>Fake API client with two voices.</summary>
file sealed class PreviewTtsApiClient : ITtsApiClient
{
    private static readonly string[] PreviewVoices = ["Вероніка Дорош", "Денис Денисенко"];

    public Task<IReadOnlyList<string>> GetVoicesAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(PreviewVoices);

    public Task<ServerHealth> GetHealthAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(new ServerHealth { Status = "ok", Device = "cuda", Voices = PreviewVoices.Length });

    public Task<string> VerbalizeAsync(string text, CancellationToken cancellationToken = default)
        => Task.FromResult(text);

    public Task<byte[]> SynthesizeAsync(TtsRequestDto request, CancellationToken cancellationToken = default)
        => Task.FromResult(Array.Empty<byte>());

    public Task<byte[]> ConvertAsync(byte[] wavData, string format, CancellationToken cancellationToken = default)
        => Task.FromResult(Array.Empty<byte>());

    public Task<string> ParseFileAsync(Stream fileStream, string fileName, CancellationToken cancellationToken = default)
        => Task.FromResult(string.Empty);

    public Task<ParsedFileText> ParseFileRangeAsync(
        Stream fileStream, string fileName, int startPage, int pageCount,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new ParsedFileText(string.Empty, 0));
}

/// <summary>Fake audio export service that does nothing.</summary>
file sealed class PreviewAudioExportService : IAudioExportService
{
    public Task ExportAsync(
        AudioExportRequest request,
        IProgress<AudioExportProgress>? progress = null,
        CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>Fake file open dialog (always cancelled).</summary>
file sealed class PreviewFileOpenDialogService : IFileOpenDialogService
{
    public Task<string?> PickOpenPathAsync(
        string fileNameFilter,
        CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
}

/// <summary>Fake folder picker (always cancelled).</summary>
file sealed class PreviewFolderPickerService : IFolderPickerService
{
    public Task<string?> PickFolderAsync(
        string? suggestedPath,
        CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
}

/// <summary>Fake manifest store that never finds a manifest.</summary>
file sealed class PreviewManifestStore : IReaderManifestStore
{
    public Task WriteAsync(ReaderManifest manifest, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public string GetManifestPath(string outputDirectory, string baseName)
        => Path.Combine(outputDirectory, baseName + ".manifest.json");

    public Task<ReaderManifest?> ReadAsync(
        string outputDirectory,
        string baseName,
        CancellationToken cancellationToken = default) => Task.FromResult<ReaderManifest?>(null);
}

/// <summary>Fake book export service that does nothing.</summary>
file sealed class PreviewBookExportService : IReaderBookExportService
{
    public Task<IReadOnlyList<string>> ExportBookAsync(
        BookExportRequest request,
        IProgress<BookExportProgress>? progress = null,
        CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
}

/// <summary>Fake settings storage.</summary>
file sealed class PreviewSettingsService : ISettingsService
{
    public Task<AppConfig> LoadAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(new AppConfig());

    public Task SaveAsync(AppConfig config, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}

/// <summary>Fake clipboard service.</summary>
file sealed class PreviewClipboard : IClipboardAutomationService
{
    public Task<string> CaptureSelectedTextAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(string.Empty);
}

/// <summary>Fake hotkey.</summary>
file sealed class PreviewHotkeyService : IGlobalHotkeyService
{
    public event EventHandler? HotkeyPressed
    {
        add { }
        remove { }
    }

    public void Start()
    {
    }

    public Task StopAsync() => Task.CompletedTask;
}
