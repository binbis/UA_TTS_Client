#nullable enable

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UA_TTS_Client.Core.Enums;
using UA_TTS_Client.Core.Exceptions;
using UA_TTS_Client.Core.Interfaces;
using UA_TTS_Client.Core.Models;

namespace UA_TTS_Client.ViewModels.Tabs;

/// <summary>
/// Reader tab: parses a document (PDF, DOCX, ODT or TXT) on the server and writes the spoken book as numbered audio parts.
/// </summary>
/// <remarks>
/// The extracted text is never shown in the UI; only progress is displayed. Voice, speed
/// and format are taken from <see cref="SettingsViewModel"/>; fragmentation is fixed for books.
/// Parts are written silently to the configured audio output folder.
/// </remarks>
public partial class ReaderViewModel : ViewModelBase
{
    /// <summary>File extensions the Reader accepts.</summary>
    private static readonly string[] SupportedExtensions = [".pdf", ".docx", ".odt", ".txt"];

    private readonly IFileOpenDialogService _fileOpenDialog;
    private readonly IReaderBookExportService _bookExport;
    private readonly IReaderManifestStore _manifestStore;
    private readonly ITextChunker _textChunker;
    private readonly SettingsViewModel _settings;
    private readonly ILogger<ReaderViewModel> _logger;

    private string? _sourceFilePath;
    private ReaderManifest? _resumeManifest;
    private readonly List<string> _completedParts = [];
    private int? _startPart;

    /// <summary>
    /// Creates the ViewModel for the Reader tab.
    /// </summary>
    /// <param name="fileOpenDialog">System file open dialog.</param>
    /// <param name="bookExport">Service that exports the book into audio parts.</param>
    /// <param name="manifestStore">Store for the resume manifest next to the parts.</param>
    /// <param name="textChunker">Text chunker (its algorithm version gates resume).</param>
    /// <param name="settings">Settings (voice, speed, chunking, format, output folder).</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">One of the arguments is <see langword="null"/>.</exception>
    public ReaderViewModel(
        IFileOpenDialogService fileOpenDialog,
        IReaderBookExportService bookExport,
        IReaderManifestStore manifestStore,
        ITextChunker textChunker,
        SettingsViewModel settings,
        ILogger<ReaderViewModel> logger)
    {
        _fileOpenDialog = fileOpenDialog ?? throw new ArgumentNullException(nameof(fileOpenDialog));
        _bookExport = bookExport ?? throw new ArgumentNullException(nameof(bookExport));
        _manifestStore = manifestStore ?? throw new ArgumentNullException(nameof(manifestStore));
        _textChunker = textChunker ?? throw new ArgumentNullException(nameof(textChunker));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Tab title.</summary>
    [ObservableProperty]
    public partial string Title { get; set; } = "Reader";

    /// <summary>Name of the selected document file.</summary>
    [ObservableProperty]
    public partial string? SourceFileName { get; set; }

    /// <summary>Size of the selected document file as a display string.</summary>
    [ObservableProperty]
    public partial string? SourceFileSizeText { get; set; }

    /// <summary>Current operation status.</summary>
    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    /// <summary>Error text shown to the user.</summary>
    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    /// <summary>Progress text (parsing pages / synthesizing fragments / writing parts).</summary>
    [ObservableProperty]
    public partial string? ProgressText { get; set; }

    /// <summary>Progress in percent (from 0 to 100).</summary>
    [ObservableProperty]
    public partial double ProgressPercent { get; set; }

    /// <summary>Indicates that a book export is running.</summary>
    [ObservableProperty]
    public partial bool IsProcessing { get; set; }

    /// <summary>Whether a resume manifest was found for the selected document.</summary>
    [ObservableProperty]
    public partial bool HasResumeManifest { get; set; }

    /// <summary>Resume manifest summary for the user.</summary>
    [ObservableProperty]
    public partial string? ResumeInfoText { get; set; }

    /// <summary>Effective output folder where parts will be written.</summary>
    public string OutputFolderText => _settings.AudioOutputDirectoryResolved;

    /// <summary>
    /// Selects a document file through the system dialog.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    [RelayCommand]
    private async Task PickFileAsync(CancellationToken cancellationToken)
    {
        ErrorMessage = null;
        StatusMessage = null;

        try
        {
            var path = await _fileOpenDialog.PickOpenPathAsync("*.pdf;*.docx;*.odt;*.txt", cancellationToken);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            SetSourceFile(path);
            await LoadResumeInfoAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The dialog was cancelled.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Не вдалося відкрити вибір файлу");
            ErrorMessage = "Не вдалося відкрити вибір файлу.";
        }
    }

    /// <summary>
    /// Accepts a file dropped onto the Reader view.
    /// </summary>
    /// <param name="path">Dropped file path.</param>
    public void AcceptDroppedFile(string? path)
    {
        ErrorMessage = null;
        StatusMessage = null;

        if (string.IsNullOrWhiteSpace(path))
        {
            ErrorMessage = "Не вдалося визначити файл. Перетягніть файл у віконце.";
            return;
        }

        var extension = Path.GetExtension(path);
        if (Array.IndexOf(SupportedExtensions, extension.ToLowerInvariant()) < 0)
        {
            ErrorMessage = "Підтримуються PDF, DOCX, ODT і TXT. Обрано інший тип файлу.";
            return;
        }

        if (!File.Exists(path))
        {
            ErrorMessage = "Файл не знайдено.";
            return;
        }

        SetSourceFile(path);
        _ = LoadResumeInfoAsync();
    }

    /// <summary>
    /// Starts the book export (the "Обробити" (Process) button).
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    [RelayCommand(CanExecute = nameof(CanProcess), IncludeCancelCommand = true)]
    private async Task ProcessAsync(CancellationToken cancellationToken)
    {
        await RunExportAsync(null, cancellationToken);
    }

    /// <summary>
    /// Resumes the book export from the manifest ("Продовжити" (Resume) button).
    /// The manifest must still match the selected document and the current settings;
    /// otherwise the user is asked to start over with "Обробити".
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    [RelayCommand(CanExecute = nameof(CanResume), IncludeCancelCommand = true)]
    private async Task ResumeAsync(CancellationToken cancellationToken)
    {
        if (_resumeManifest is null)
        {
            return;
        }

        var mismatch = GetResumeMismatch(_resumeManifest);
        if (mismatch is not null)
        {
            ErrorMessage = $"{mismatch} Натисніть «Обробити», щоб почати з нуля.";
            StatusMessage = null;
            return;
        }

        await RunExportAsync(_resumeManifest, cancellationToken);
    }

    private async Task RunExportAsync(ReaderManifest? resume, CancellationToken cancellationToken)
    {
        if (_sourceFilePath is null)
        {
            return;
        }

        ErrorMessage = null;
        StatusMessage = null;
        ProgressPercent = 0;
        _completedParts.Clear();
        _startPart = null;
        IsProcessing = true;

        try
        {
            var baseName = SanitizeBaseName(Path.GetFileNameWithoutExtension(_sourceFilePath));
            var request = new BookExportRequest
            {
                SourceFilePath = _sourceFilePath,
                OutputDirectory = _settings.AudioOutputDirectoryResolved,
                BaseName = baseName,
                Voice = _settings.SelectedVoice,
                Speed = _settings.Speed,
                // Chunking stays at the BookExportRequest default: books use a fixed
                // fragmentation (sentences up to 1000 characters), not the settings mode.
                Format = _settings.ExportFormat,
                ResumeManifest = resume
            };

            var progress = new Progress<BookExportProgress>(OnBookProgress);
            var parts = await _bookExport.ExportBookAsync(request, progress, cancellationToken);
            _completedParts.AddRange(parts);

            ProgressPercent = 100;
            ProgressText = null;
            var startNote = _startPart is > 1
                ? $" (нумерація з {_startPart:000} — раніші частини вже були в теці)"
                : string.Empty;
            StatusMessage = parts.Count == 1
                ? $"Готово: {parts[0]}{startNote}"
                : $"Готово: {parts.Count} частин у теці {_settings.AudioOutputDirectoryResolved}{startNote}.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Обробку скасовано.";
        }
        catch (TtsApiException ex)
        {
            _logger.LogWarning(ex, "Помилка обробки книги");
            ErrorMessage = ex.Message;
            StatusMessage = null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
        {
            _logger.LogError(ex, "Не вдалося обробити книгу");
            ErrorMessage = ex.Message;
            StatusMessage = null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Непередбачена помилка обробки книги");
            ErrorMessage = "Не вдалося обробити книгу.";
            StatusMessage = null;
        }
        finally
        {
            ProgressText = null;
            IsProcessing = false;
        }
    }

    /// <summary>
    /// Clears the selected file and the result.
    /// </summary>
    [RelayCommand]
    private void Reset()
    {
        _sourceFilePath = null;
        _resumeManifest = null;
        HasResumeManifest = false;
        ResumeInfoText = null;
        _completedParts.Clear();
        SourceFileName = null;
        SourceFileSizeText = null;
        ProgressText = null;
        ProgressPercent = 0;
        StatusMessage = null;
        ErrorMessage = null;
        ProcessCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
    }

    private void SetSourceFile(string path)
    {
        _sourceFilePath = Path.GetFullPath(path);
        SourceFileName = Path.GetFileName(_sourceFilePath);

        try
        {
            var length = new FileInfo(_sourceFilePath).Length;
            SourceFileSizeText = $"{FormatBytes(length)} · частини збережуться в: {OutputFolderText}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SourceFileSizeText = $"Частини збережуться в: {OutputFolderText}";
        }

        _resumeManifest = null;
        HasResumeManifest = false;
        ResumeInfoText = null;
        _completedParts.Clear();
        ProgressText = null;
        ProgressPercent = 0;
        StatusMessage = "Файл обрано. Натисніть «Обробити».";
        ProcessCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Loads the resume manifest for the selected document, when one exists.</summary>
    private async Task LoadResumeInfoAsync(CancellationToken cancellationToken = default)
    {
        if (_sourceFilePath is null || IsProcessing)
        {
            return;
        }

        try
        {
            var baseName = SanitizeBaseName(Path.GetFileNameWithoutExtension(_sourceFilePath));
            var manifest = await _manifestStore.ReadAsync(
                _settings.AudioOutputDirectoryResolved, baseName, cancellationToken);
            if (manifest is null || manifest.Parts.Count == 0)
            {
                _resumeManifest = null;
                HasResumeManifest = false;
                ResumeInfoText = null;
                ResumeCommand.NotifyCanExecuteChanged();
                return;
            }

            _resumeManifest = manifest;
            HasResumeManifest = true;
            ResumeInfoText =
                $"Знайдено маніфест: {manifest.Parts.Count} частин, {manifest.LastCompletedFragment} фрагментів готово. «Продовжити» пропустит їх і допише далі.";
            ResumeCommand.NotifyCanExecuteChanged();
        }
        catch (OperationCanceledException)
        {
            // Loading was cancelled; keep the previous state.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Не вдалося прочитати маніфест книги");
            _resumeManifest = null;
            HasResumeManifest = false;
            ResumeInfoText = null;
            ResumeCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// Checks that the manifest still matches the selected document and the current settings.
    /// </summary>
    /// <returns>Ukrainian mismatch text, or <see langword="null"/> when the manifest can be reused.</returns>
    private string? GetResumeMismatch(ReaderManifest manifest)
    {
        if (_sourceFilePath is null)
        {
            return "Файл документа не обрано.";
        }

        var info = new FileInfo(_sourceFilePath);
        var lastWriteUtc = info.LastWriteTimeUtc == default
            ? DateTimeOffset.UtcNow
            : new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
        if (info.Length != manifest.SourceFileSize || lastWriteUtc != manifest.SourceLastWriteUtc)
        {
            return "Джерельний файл не збігається з маніфестом (переміщено, змінено або замінено).";
        }

        // The chunking mode no longer comes from the settings (books use a fixed
        // fragmentation), so it is not compared here; the algorithm version below
        // still guards resume against changed fragment boundaries.
        if (manifest.Voice != _settings.SelectedVoice ||
            Math.Abs(manifest.Speed - _settings.Speed) > double.Epsilon ||
            manifest.ExportFormat != _settings.ExportFormat)
        {
            return "Налаштування (голос, швидкість або формат) відрізняються від маніфесту.";
        }

        if (manifest.ChunkingVersion != _textChunker.AlgorithmVersion)
        {
            return "Алгоритм фрагментації оновлено (маніфест створено попередньою версією програми).";
        }

        return null;
    }

    private void OnBookProgress(BookExportProgress progress)
    {
        _startPart ??= progress.CurrentPart;

        switch (progress.Stage)
        {
            case BookExportStage.Parsing:
                ProgressPercent = progress.TotalPages is > 0
                    ? Math.Clamp(progress.CurrentPage * 100d / progress.TotalPages.Value, 0d, 25d)
                    : 0d;
                ProgressText = progress.TotalPages is > 0
                    ? $"Витягуємо текст: сторінка {Math.Min(progress.CurrentPage + 1, progress.TotalPages.Value)} з {progress.TotalPages.Value}…"
                    : "Витягуємо текст…";
                break;
            case BookExportStage.Synthesizing:
                ProgressPercent = 25d + Math.Min(progress.CompletedFragments, 10000) * 70d / 10000d;
                // The total fragment count is unknown while parsing is ongoing, so the
                // bar is driven by parts; the text carries the fragment counter.
                ProgressText = BuildSynthesisText(progress);
                break;
            case BookExportStage.WritingPart:
                ProgressText = $"Записуємо частину {progress.CurrentPart:000}…";
                break;
            default:
                ProgressText = "Обробка книги…";
                break;
        }
    }

    /// <summary>Builds the synthesis progress text with skip counter and ETAs.</summary>
    private static string BuildSynthesisText(BookExportProgress progress)
    {
        var text =
            $"Синтезуємо: готово {progress.CompletedFragments} · частина {progress.CurrentPart:000}…";
        if (progress.SkippedFragments > 0)
        {
            text += $" (пропущено {progress.SkippedFragments})";
        }

        if (progress.EstimatedRemainingTotalSeconds > 0)
        {
            text += $" · до кінця ~{FormatDuration(progress.EstimatedRemainingTotalSeconds)}";
        }

        if (progress.EstimatedRemainingPartSeconds > 0)
        {
            text += $" (частина ~{FormatDuration(progress.EstimatedRemainingPartSeconds)})";
        }

        if (progress.EstimatedRemainingTotalSeconds <= 0 && progress.AverageSecondsPerFragment > 0)
        {
            text += $" · ~{progress.AverageSecondsPerFragment:0.0} с/фрагмент";
        }

        return text;
    }

    /// <summary>Formats a duration for the progress line (Ukrainian, compact).</summary>
    private static string FormatDuration(double seconds)
    {
        var rounded = (long)Math.Round(seconds);
        if (rounded < 60)
        {
            return $"{rounded} с";
        }

        var minutes = rounded / 60;
        var rest = rounded % 60;
        return minutes < 60
            ? $"{minutes} хв {rest} с"
            : $"{minutes / 60} год {minutes % 60} хв";
    }

    private bool CanProcess() => !IsProcessing && _sourceFilePath is not null;

    private bool CanResume() => !IsProcessing && _sourceFilePath is not null && _resumeManifest is not null;

    /// <summary>Updates command availability while processing is running.</summary>
    partial void OnIsProcessingChanged(bool value)
    {
        ProcessCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
    }

    private static string SanitizeBaseName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Book";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var builder = new System.Text.StringBuilder(name.Trim());
        for (var i = 0; i < builder.Length; i++)
        {
            if (Array.IndexOf(invalid, builder[i]) >= 0)
            {
                builder[i] = '_';
            }
        }

        var cleaned = builder.ToString().Trim(' ', '.');
        return cleaned.Length > 0 ? cleaned : "Book";
    }

    /// <summary>Formats a file size for display.</summary>
    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024 * 1024 * 1024 => $"{bytes / (1024d * 1024d * 1024d):0.0} ГБ",
        >= 1024 * 1024 => $"{bytes / (1024d * 1024d):0.0} МБ",
        >= 1024 => $"{bytes / 1024d:0.0} КБ",
        _ => $"{bytes} Б"
    };
}
