#nullable enable

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UA_TTS_Client.ViewModels.Components;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UA_TTS_Client.Core.Enums;
using UA_TTS_Client.Core.Exceptions;
using UA_TTS_Client.Core.Interfaces;
using UA_TTS_Client.Core.Models;

namespace UA_TTS_Client.ViewModels.Tabs;

/// <summary>
/// Settings tab: server address, voice, speed, volume, chunking, export format, and hotkey.
/// </summary>
/// <remarks>
/// This ViewModel is the source of truth for <see cref="QuickTtsViewModel"/>: synthesis takes the
/// current voice, speed, chunking mode and batch size from here.
/// Volume is synchronized with the mini player in both directions.
/// </remarks>
public partial class SettingsViewModel : ViewModelBase, IDisposable
{
    private const double MinSpeed = 0.5;
    private const double MaxSpeed = 2.0;

    private static readonly ChunkingModeOption DefaultChunkingMode =
        new(TextChunkingMode.Paragraphs, "Абзаци");

    private static readonly ExportFormatOption DefaultExportFormat =
        new(AudioExportFormat.Mp3, "MP3 (аудіо, типово)");

    private readonly ISettingsService _settingsService;
    private readonly ITtsApiClient _apiClient;
    private readonly IServerProcessService _serverProcess;
    private readonly PlaybackControlViewModel _playback;
    private readonly IFolderPickerService _folderPicker;
    private readonly ILogger<SettingsViewModel> _logger;

    private bool _syncingVolume;
    private bool _disposed;

    /// <summary>
    /// Creates the settings ViewModel.
    /// </summary>
    /// <param name="settingsService">Service that saves the configuration.</param>
    /// <param name="apiClient">TTS server client (used for the voice list).</param>
    /// <param name="playback">Mini player that the volume is synchronized with.</param>
    /// <param name="serverProcess">Service that starts and stops the packaged server.</param>
    /// <param name="folderPicker">Service that picks the audio output folder in a system dialog.</param>
    /// <param name="initialConfig">Configuration loaded at application startup.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">One of the arguments is <see langword="null"/>.</exception>
    public SettingsViewModel(
        ISettingsService settingsService,
        ITtsApiClient apiClient,
        PlaybackControlViewModel playback,
        IServerProcessService serverProcess,
        IFolderPickerService folderPicker,
        AppConfig initialConfig,
        ILogger<SettingsViewModel> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
        _playback = playback ?? throw new ArgumentNullException(nameof(playback));
        _serverProcess = serverProcess ?? throw new ArgumentNullException(nameof(serverProcess));
        _folderPicker = folderPicker ?? throw new ArgumentNullException(nameof(folderPicker));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ArgumentNullException.ThrowIfNull(initialConfig);

        ApplyConfig(initialConfig);
        _playback.PropertyChanged += OnPlaybackPropertyChanged;
        _serverProcess.StateChanged += OnServerProcessStateChanged;
        UpdateServerProcessStatusText();
    }

    /// <summary>TTS server address.</summary>
    [ObservableProperty]
    public partial string ServerUrl { get; set; } = AppConfig.DefaultServerUrl;

    /// <summary>List of voices received from the server.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Voices { get; set; } = [];

    /// <summary>Selected voice.</summary>
    [ObservableProperty]
    public partial string? SelectedVoice { get; set; }

    /// <summary>Speech speed (from 0.5 to 2.0).</summary>
    [ObservableProperty]
    public partial double Speed { get; set; } = 1.0;

    /// <summary>Playback volume (from 0.0 to 1.0).</summary>
    [ObservableProperty]
    public partial double Volume { get; set; } = 1.0;

    /// <summary>Hotkey for capturing the selected text.</summary>
    [ObservableProperty]
    public partial string Hotkey { get; set; } = AppConfig.DefaultHotkey;

    /// <summary>Whether to start speech automatically after <c>Alt+Q</c>.</summary>
    [ObservableProperty]
    public partial bool AutoSynthesizeOnHotkey { get; set; } = true;

    /// <summary>Whether to activate the window and switch to Quick TTS after <c>Alt+Q</c>.</summary>
    [ObservableProperty]
    public partial bool ActivateOnHotkey { get; set; }

    /// <summary>Chunking mode options for the list in the settings.</summary>
    public IReadOnlyList<ChunkingModeOption> ChunkingModes { get; } =
    [
        DefaultChunkingMode,
        new(TextChunkingMode.Sentences, "Речення"),
        new(TextChunkingMode.MaxLength, "До 250 символів (розумне пакування)")
    ];

    /// <summary>Audio save format options for the list in the settings.</summary>
    public IReadOnlyList<ExportFormatOption> ExportFormats { get; } =
    [
        DefaultExportFormat,
        new(AudioExportFormat.Wav, "WAV (без стиснення)")
    ];

    /// <summary>Selected mode for splitting the text into fragments.</summary>
    [ObservableProperty]
    public partial ChunkingModeOption? SelectedChunkingMode { get; set; }

    /// <summary>Number of fragments per batch (from 1 to 10).</summary>
    [ObservableProperty]
    public partial int BatchSize { get; set; } = SpeechQueueOptions.DefaultBatchSize;

    /// <summary>Whether to stop after each batch (default) or play all batches back to back.</summary>
    [ObservableProperty]
    public partial bool PauseAfterEachBatch { get; set; } = true;

    /// <summary>Selected format for saving the spoken text.</summary>
    [ObservableProperty]
    public partial ExportFormatOption? SelectedExportFormat { get; set; }

    /// <summary>Current chunking mode (with a default value).</summary>
    public TextChunkingMode ChunkingMode => SelectedChunkingMode?.Mode ?? TextChunkingMode.Paragraphs;

    /// <summary>Current save format (with a default value).</summary>
    public AudioExportFormat ExportFormat => SelectedExportFormat?.Format ?? AudioExportFormat.Mp3;

    /// <summary>Path to the packaged server executable (empty = default location next to the client).</summary>
    [ObservableProperty]
    public partial string ServerExecutablePath { get; set; } = string.Empty;

    /// <summary>
    /// Folder where audio files are written (Reader parts and Quick TTS exports).
    /// Empty means the Downloads folder; the effective folder is <see cref="AudioOutputDirectoryResolved"/>.
    /// </summary>
    [ObservableProperty]
    public partial string AudioOutputDirectory { get; set; } = string.Empty;

    /// <summary>Effective audio output folder (the configured one, or the Downloads default).</summary>
    public string AudioOutputDirectoryResolved => AudioOutputPath.Resolve(AudioOutputDirectory);

    /// <summary>Human-readable state of the server process (started/stopped from here).</summary>
    [ObservableProperty]
    public partial string ServerProcessStatusText { get; set; } = "Сервер не запущено";

    /// <summary>Flag while the server is starting or stopping.</summary>
    [ObservableProperty]
    public partial bool IsServerControlBusy { get; set; }

    /// <summary>Message about a successful action.</summary>
    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    /// <summary>Error message.</summary>
    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    /// <summary>Flag indicating that a long-running operation is in progress.</summary>
    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>
    /// Loads the voice list from the server.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await RefreshVoicesAsync(cancellationToken);
    }

    /// <summary>
    /// Refreshes the voice list from the server.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    [RelayCommand]
    private async Task RefreshVoicesAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        ErrorMessage = null;
        StatusMessage = null;

        try
        {
            var voices = await _apiClient.GetVoicesAsync(cancellationToken);
            Voices = voices.ToArray();

            if (SelectedVoice is null || !Voices.Contains(SelectedVoice, StringComparer.Ordinal))
            {
                SelectedVoice = Voices.FirstOrDefault();
            }

            StatusMessage = $"Доступно голосів: {Voices.Count}";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Оновлення списку голосів скасовано.";
        }
        catch (TtsApiException ex)
        {
            _logger.LogWarning(ex, "Не вдалося отримати список голосів");
            ErrorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Непередбачена помилка під час отримання голосів");
            ErrorMessage = "Не вдалося отримати список голосів.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Starts the packaged server (by hand only, no auto-start) and refreshes the voice list.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    [RelayCommand]
    private async Task StartServerAsync(CancellationToken cancellationToken)
    {
        if (IsServerControlBusy)
        {
            return;
        }

        IsServerControlBusy = true;
        ErrorMessage = null;
        StatusMessage = null;
        try
        {
            var path = string.IsNullOrWhiteSpace(ServerExecutablePath) ? null : ServerExecutablePath.Trim();
            await _serverProcess.StartAsync(path, cancellationToken);
            StatusMessage = "Сервер запущено.";
            await RefreshVoicesAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Запуск сервера скасовано.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Не вдалося запустити сервер");
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsServerControlBusy = false;
        }
    }

    /// <summary>Stops the server process started by the client (a hand-started server is kept).</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    [RelayCommand]
    private async Task StopServerAsync(CancellationToken cancellationToken)
    {
        if (IsServerControlBusy)
        {
            return;
        }

        IsServerControlBusy = true;
        ErrorMessage = null;
        StatusMessage = null;
        try
        {
            await _serverProcess.StopAsync(cancellationToken);
            StatusMessage = "Сервер зупинено.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Зупинка сервера скасована.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Не вдалося зупинити сервер");
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsServerControlBusy = false;
        }
    }

    /// <summary>Opens the server log file with the default application.</summary>
    [RelayCommand]
    private void OpenLog()
    {
        ErrorMessage = null;
        var logPath = _serverProcess.LogFilePath;
        if (!File.Exists(logPath))
        {
            ErrorMessage = $"Файл логу ще не створено: {logPath}";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(logPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Не вдалося відкрити файл логу");
            ErrorMessage = $"Не вдалося відкрити лог: {logPath}";
        }
    }

    /// <summary>
    /// Saves the settings to disk.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    [RelayCommand]
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        ErrorMessage = null;
        StatusMessage = null;

        var urlText = ServerUrl.Trim();
        if (!Uri.TryCreate(urlText, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            ErrorMessage = "Адреса сервера має бути абсолютною: http:// або https://…";
            return;
        }

        var speed = RoundToStep(Math.Clamp(Speed, MinSpeed, MaxSpeed));
        var volume = RoundToStep(Math.Clamp(Volume, 0d, 1d));
        var batchSize = Math.Clamp(BatchSize, SpeechQueueOptions.MinBatchSize, SpeechQueueOptions.MaxBatchSize);

        var audioDirectory = string.IsNullOrWhiteSpace(AudioOutputDirectory)
            ? null
            : AudioOutputDirectory.Trim();
        if (!ValidateAudioOutputDirectory(audioDirectory))
        {
            return;
        }

        var config = new AppConfig
        {
            ServerUrl = uri.ToString().TrimEnd('/'),
            SelectedVoice = SelectedVoice,
            Speed = speed,
            Volume = volume,
            Hotkey = string.IsNullOrWhiteSpace(Hotkey) ? AppConfig.DefaultHotkey : Hotkey,
            AutoSynthesizeOnHotkey = AutoSynthesizeOnHotkey,
            ActivateOnHotkey = ActivateOnHotkey,
            ChunkingMode = this.ChunkingMode,
            BatchSize = batchSize,
            PauseAfterEachBatch = this.PauseAfterEachBatch,
            ExportFormat = this.ExportFormat,
            ServerExecutablePath = string.IsNullOrWhiteSpace(ServerExecutablePath)
                ? null
                : ServerExecutablePath.Trim(),
            AudioOutputDirectory = audioDirectory
        };

        IsBusy = true;
        try
        {
            await _settingsService.SaveAsync(config, cancellationToken);

            ServerUrl = config.ServerUrl;
            Speed = speed;
            Volume = volume;
            BatchSize = batchSize;
            StatusMessage = "Збережено. Нову адресу сервера буде застосовано після перезапуску.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Збереження скасовано.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Не вдалося зберегти налаштування");
            ErrorMessage = "Не вдалося записати файл налаштувань.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Applies the loaded configuration to the properties.
    /// </summary>
    private void ApplyConfig(AppConfig config)
    {
        ServerUrl = config.ServerUrl;
        SelectedVoice = config.SelectedVoice;
        Speed = double.IsFinite(config.Speed) ? RoundToStep(Math.Clamp(config.Speed, MinSpeed, MaxSpeed)) : 1.0;
        Volume = double.IsFinite(config.Volume) ? RoundToStep(Math.Clamp(config.Volume, 0d, 1d)) : 1.0;
        Hotkey = string.IsNullOrWhiteSpace(config.Hotkey) ? AppConfig.DefaultHotkey : config.Hotkey;
        AutoSynthesizeOnHotkey = config.AutoSynthesizeOnHotkey;
        ActivateOnHotkey = config.ActivateOnHotkey;
        SelectedChunkingMode = ChunkingModes.FirstOrDefault(option => option.Mode == config.ChunkingMode)
            ?? DefaultChunkingMode;
        BatchSize = Math.Clamp(config.BatchSize, SpeechQueueOptions.MinBatchSize, SpeechQueueOptions.MaxBatchSize);
        PauseAfterEachBatch = config.PauseAfterEachBatch;
        SelectedExportFormat = ExportFormats.FirstOrDefault(option => option.Format == config.ExportFormat)
            ?? DefaultExportFormat;
        ServerExecutablePath = config.ServerExecutablePath ?? string.Empty;
        AudioOutputDirectory = config.AudioOutputDirectory ?? string.Empty;
    }

    /// <summary>
    /// Validates the audio output folder before saving: it must be an absolute path
    /// that can be created and written to.
    /// </summary>
    /// <param name="audioDirectory">Configured folder, or <see langword="null"/> for the default.</param>
    /// <returns><see langword="true"/> when the value is usable.</returns>
    private bool ValidateAudioOutputDirectory(string? audioDirectory)
    {
        if (audioDirectory is null)
        {
            return true;
        }

        if (!Path.IsPathFullyQualified(audioDirectory))
        {
            ErrorMessage = "Папка для аудіофайлів має бути повним шляхом (наприклад, /home/user/Downloads або C:\\Users\\user\\Downloads).";
            return false;
        }

        try
        {
            Directory.CreateDirectory(audioDirectory);
            var probe = Path.Combine(audioDirectory, $".ua-tts-write-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _logger.LogWarning(ex, "Папка для аудіофайлів недоступна для запису: {Path}", audioDirectory);
            ErrorMessage = $"Не вдалося записати в папку для аудіофайлів: {audioDirectory}";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Opens the folder picker and writes the selected folder into <see cref="AudioOutputDirectory"/>.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    [RelayCommand]
    private async Task PickAudioOutputDirectoryAsync(CancellationToken cancellationToken)
    {
        ErrorMessage = null;
        StatusMessage = null;

        try
        {
            var current = string.IsNullOrWhiteSpace(AudioOutputDirectory)
                ? AudioOutputDirectoryResolved
                : AudioOutputDirectory.Trim();
            var picked = await _folderPicker.PickFolderAsync(current, cancellationToken);
            if (string.IsNullOrWhiteSpace(picked))
            {
                return;
            }

            AudioOutputDirectory = picked.Trim();
            StatusMessage = $"Папку для аудіофайлів обрано: {AudioOutputDirectory}. Не забудьте натиснути «Зберегти».";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Вибір папки скасовано.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Не вдалося відкрити вибір папки");
            ErrorMessage = "Не вдалося відкрити вибір папки.";
        }
    }

    /// <summary>Updates the effective folder after the configured one changes.</summary>
    partial void OnAudioOutputDirectoryChanged(string value) =>
        OnPropertyChanged(nameof(AudioOutputDirectoryResolved));

    /// <summary>Rounds the value to a step of 0.1.</summary>
    private static double RoundToStep(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);

    /// <summary>Updates the derived value after the chunking mode changes.</summary>
    partial void OnSelectedChunkingModeChanged(ChunkingModeOption? value) =>
        OnPropertyChanged(nameof(ChunkingMode));

    /// <summary>Updates the derived value after the save format changes.</summary>
    partial void OnSelectedExportFormatChanged(ExportFormatOption? value) =>
        OnPropertyChanged(nameof(ExportFormat));

    /// <summary>Passes the volume change to the mini player.</summary>
    partial void OnVolumeChanged(double value)
    {
        if (_syncingVolume)
        {
            return;
        }

        _syncingVolume = true;
        try
        {
            _playback.Volume = Math.Clamp(value, 0d, 1d);
        }
        finally
        {
            _syncingVolume = false;
        }
    }

    /// <summary>Picks up the volume change made in the mini player.</summary>
    private void OnPlaybackPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PlaybackControlViewModel.Volume) || _syncingVolume)
        {
            return;
        }

        _syncingVolume = true;
        try
        {
            Volume = _playback.Volume;
        }
        finally
        {
            _syncingVolume = false;
        }
    }

    /// <summary>Updates the server process status text when the service state changes.</summary>
    private void OnServerProcessStateChanged(object? sender, EventArgs e) => UpdateServerProcessStatusText();

    private void UpdateServerProcessStatusText()
    {
        ServerProcessStatusText = _serverProcess.State switch
        {
            Core.Enums.ServerProcessState.Starting =>
                "Запуск сервера… Перший запуск може тривати хвилини (завантаження моделі).",
            Core.Enums.ServerProcessState.Running => _serverProcess.IsStartedByClient
                ? "Сервер запущено"
                : "Сервер запущено вручну",
            Core.Enums.ServerProcessState.Failed => "Помилка запуску сервера. Деталі — у лозі.",
            _ => "Сервер не запущено"
        };
    }

    /// <summary>Unsubscribes from the mini player events.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _playback.PropertyChanged -= OnPlaybackPropertyChanged;
        _serverProcess.StateChanged -= OnServerProcessStateChanged;
    }
}
