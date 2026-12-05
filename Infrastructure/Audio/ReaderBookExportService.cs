#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using UA_TTS_Client.Core.Enums;
using UA_TTS_Client.Core.Exceptions;
using UA_TTS_Client.Core.Interfaces;
using UA_TTS_Client.Core.Models;

namespace UA_TTS_Client.Infrastructure.Audio;

/// <summary>
/// Exports a book (PDF, DOCX, ODT or TXT) into numbered audio parts:
/// paged parsing → sequential synthesis → streamed WAV per part → (MP3 conversion) → atomic rename.
/// </summary>
/// <remarks>
/// Only one part (a few dozen megabytes) is ever held on disk; fragments are never
/// kept in RAM. The Quick TTS export path (<see cref="AudioExportService"/>) is untouched.
/// </remarks>
public sealed class ReaderBookExportService : IReaderBookExportService
{
    private const string Mp3Format = "mp3";
    private const int MaxSynthesisAttempts = 3;

    private readonly ITtsApiClient _apiClient;
    private readonly ITextChunker _textChunker;
    private readonly IReaderManifestStore _manifestStore;
    private readonly ILogger<ReaderBookExportService> _logger;

    /// <summary>
    /// Creates the book export service.
    /// </summary>
    /// <param name="apiClient">TTS server client.</param>
    /// <param name="textChunker">Service that splits text into fragments.</param>
    /// <param name="manifestStore">Store for the resume manifest next to the parts.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">One of the arguments is <see langword="null"/>.</exception>
    public ReaderBookExportService(
        ITtsApiClient apiClient,
        ITextChunker textChunker,
        IReaderManifestStore manifestStore,
        ILogger<ReaderBookExportService> logger)
    {
        _apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
        _textChunker = textChunker ?? throw new ArgumentNullException(nameof(textChunker));
        _manifestStore = manifestStore ?? throw new ArgumentNullException(nameof(manifestStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ExportBookAsync(
        BookExportRequest request,
        IProgress<BookExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SourceFilePath) || !File.Exists(request.SourceFilePath))
        {
            throw new ArgumentException("Файл документа не знайдено.", nameof(request));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.OutputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.BaseName);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.PageBatchSize, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.TargetPartChars, 1);

        var extension = request.Format == AudioExportFormat.Wav ? "wav" : "mp3";
        var outputDirectory = Path.GetFullPath(request.OutputDirectory);
        Directory.CreateDirectory(outputDirectory);

        var completedParts = new List<string>();
        var manifestParts = new List<ManifestPart>();
        var resume = request.ResumeManifest;
        var resumeSeen = resume is null
            ? 0
            : resume.TotalFragmentsSeen > 0
                ? resume.TotalFragmentsSeen
                : resume.LastCompletedFragment + resume.SkippedFragments;
        if (resume is not null && resume.Parts.Count > 0)
        {
            manifestParts.AddRange(resume.Parts);
            completedParts.AddRange(resume.Parts.Select(
                part => Path.Combine(outputDirectory, part.FileName)));
        }

        if (resume is not null)
        {
            CleanOrphanedParts(outputDirectory, request.BaseName, extension, resume);
        }

        var partNumber = NextFreePartNumber(outputDirectory, request.BaseName, extension);
        if (resume is not null && resume.Parts.Count > 0)
        {
            partNumber = Math.Max(partNumber, resume.Parts[^1].Number + 1);
        }

        if (partNumber > 1)
        {
            _logger.LogInformation(
                "Частини {BaseName}_001…{Extension} уже існують — нумерація починається з {PartNumber:000}",
                request.BaseName, extension, partNumber);
        }

        if (resume is not null)
        {
            _logger.LogInformation(
                "Продовження книги {BaseName}: пропущено {Seen} готових фрагментів, частин готово {Parts}",
                request.BaseName, resumeSeen, resume.Parts.Count);
        }

        var sessionCompletedAtStart = resume?.LastCompletedFragment ?? 0;
        var completedFragments = sessionCompletedAtStart;
        var skippedFragments = resume?.SkippedFragments ?? 0;
        // Fragments encountered in this run. It is incremented only after a fragment
        // is resumed-skipped, synthesized, or failed — never before synthesis — so a
        // fragment cancelled mid-synthesis is not lost on the next resume.
        var fragmentsSeen = 0;
        // Counters committed to the manifest: they advance only when a part is
        // finalized, so a part interrupted by a cancel or an error is re-synthesized
        // from its first fragment on the next resume instead of leaving a gap.
        var committedCompletedFragments = sessionCompletedAtStart;
        var committedSkippedFragments = skippedFragments;
        var committedFragmentsSeen = 0;
        var currentPartChars = 0;
        var stopwatch = Stopwatch.StartNew();

        // ETA extrapolation state: characters parsed so far and per-page / per-fragment sizes.
        var totalCharsParsed = 0;
        var pagesParsed = 0;
        var fragmentedChars = 0;
        var fragmentedCount = 0;
        int? totalPagesForEta = null;

        BookExportProgress Report(BookExportStage stage, int currentPage, int? pages)
        {
            var sessionCompleted = completedFragments - sessionCompletedAtStart;
            var average = sessionCompleted > 0
                ? stopwatch.Elapsed.TotalSeconds / sessionCompleted
                : 0d;

            var etaTotal = 0d;
            var etaPart = 0d;
            if (average > 0 && fragmentedCount > 0 && pagesParsed > 0 &&
                totalPagesForEta is > 0)
            {
                var avgCharsPerFragment = fragmentedChars / (double)fragmentedCount;
                if (avgCharsPerFragment > 0)
                {
                    var avgCharsPerPage = totalCharsParsed / (double)pagesParsed;
                    var estimatedTotalFragments =
                        avgCharsPerPage * totalPagesForEta.Value / avgCharsPerFragment;
                    var remainingFragments = Math.Max(0d, estimatedTotalFragments - fragmentsSeen);
                    etaTotal = remainingFragments * average;

                    var remainingCharsInPart =
                        Math.Max(0, request.TargetPartChars - currentPartChars);
                    etaPart = remainingCharsInPart / avgCharsPerFragment * average;
                }
            }

            return new BookExportProgress(
                stage, currentPage, pages, completedFragments, skippedFragments,
                average, etaTotal, etaPart, partNumber, completedParts.Count);
        }

        var sourceInfo = new FileInfo(request.SourceFilePath);
        var sourceSize = sourceInfo.Length;
        var sourceLastWriteUtc = sourceInfo.LastWriteTimeUtc == default
            ? DateTimeOffset.UtcNow
            : new DateTimeOffset(sourceInfo.LastWriteTimeUtc, TimeSpan.Zero);

        ReaderManifest BuildManifest() => new()
        {
            BaseName = request.BaseName,
            OutputDirectory = outputDirectory,
            SourcePdfPath = Path.GetFullPath(request.SourceFilePath),
            SourceFileSize = sourceSize,
            SourceLastWriteUtc = sourceLastWriteUtc,
            Voice = request.Voice,
            Speed = request.Speed,
            ChunkingMode = request.Chunking.Mode,
            ChunkingVersion = _textChunker.AlgorithmVersion,
            ExportFormat = request.Format,
            LastCompletedFragment = committedCompletedFragments,
            SkippedFragments = committedSkippedFragments,
            TotalFragmentsSeen = committedFragmentsSeen,
            Parts = manifestParts.ToArray(),
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        async Task WriteManifestQuietlyAsync(CancellationToken token)
        {
            try
            {
                await _manifestStore.WriteAsync(BuildManifest(), token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Не вдалося записати маніфест книги {BaseName}", request.BaseName);
            }
        }

        using var fileStream = File.OpenRead(request.SourceFilePath);
        var fileName = Path.GetFileName(request.SourceFilePath);

        WavStreamWriter? writer = null;
        FileStream? partStream = null;
        string? tempWavPath = null;
        var fragmentsInCurrentPart = 0;

        try
        {
            var startPage = 0;
            int? totalPages = null;
            // Last line of the previous batch ending in a hyphen: held back so the
            // chunker sees the word together with its continuation from the next batch.
            var pendingTail = string.Empty;
            while (totalPages is null || startPage < totalPages.Value)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(Report(BookExportStage.Parsing, startPage, totalPages));

                fileStream.Position = 0;
                var batch = await _apiClient.ParseFileRangeAsync(
                    fileStream, fileName, startPage, request.PageBatchSize, cancellationToken).ConfigureAwait(false);
                totalPages = batch.TotalPages ?? (startPage + request.PageBatchSize);
                totalPagesForEta = batch.TotalPages;
                totalCharsParsed += (batch.Text ?? string.Empty).Length;
                pagesParsed += Math.Min(request.PageBatchSize, totalPages.Value - startPage);

                var text = pendingTail.Length > 0
                    ? pendingTail + "\n" + (batch.Text ?? string.Empty)
                    : batch.Text ?? string.Empty;
                pendingTail = string.Empty;
                var isLastBatch = startPage + request.PageBatchSize >= totalPages.Value;
                if (!isLastBatch)
                {
                    (text, pendingTail) = SplitPendingTail(text);
                }

                var fragments = _textChunker.Split(
                    text,
                    request.Chunking);
                fragmentedChars += fragments.Sum(fragment => fragment.Text.Length);
                fragmentedCount += fragments.Count;

                foreach (var fragment in fragments)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (fragmentsSeen < resumeSeen)
                    {
                        fragmentsSeen++;
                        continue;
                    }

                    progress?.Report(Report(BookExportStage.Synthesizing, startPage, totalPages));

                    var wav = await TrySynthesizeAsync(request, fragment.Text, cancellationToken).ConfigureAwait(false);
                    if (wav is null)
                    {
                        skippedFragments++;
                        fragmentsSeen++;
                        _logger.LogWarning(
                            "Фрагмент пропущено після {Max} спроб (всього пропущено: {Skipped})",
                            MaxSynthesisAttempts, skippedFragments);
                        continue;
                    }

                    if (writer is null)
                    {
                        tempWavPath = Path.Combine(
                            outputDirectory,
                            $".{request.BaseName}_{partNumber:000}.{Guid.NewGuid():N}.tmp.wav");
                        partStream = new FileStream(
                            tempWavPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                        writer = new WavStreamWriter(partStream);
                        currentPartChars = 0;
                    }

                    writer.WritePcm(wav, completedFragments);
                    currentPartChars += fragment.Text.Length;
                    completedFragments++;
                    fragmentsSeen++;
                    fragmentsInCurrentPart++;

                    if (currentPartChars >= request.TargetPartChars)
                    {
                        progress?.Report(Report(BookExportStage.WritingPart, startPage, totalPages));
                        var finishedNumber = partNumber;
                        var finalPath = await FinalizePartAsync(
                            writer, partStream, tempWavPath, request.BaseName, partNumber,
                            outputDirectory, extension, request.Format, cancellationToken).ConfigureAwait(false);
                        writer = null;
                        partStream = null;
                        tempWavPath = null;
                        currentPartChars = 0;
                        completedParts.Add(finalPath);
                        manifestParts.Add(new ManifestPart(
                            finishedNumber, Path.GetFileName(finalPath), fragmentsInCurrentPart));
                        committedCompletedFragments = completedFragments;
                        committedSkippedFragments = skippedFragments;
                        committedFragmentsSeen = fragmentsSeen;
                        fragmentsInCurrentPart = 0;
                        partNumber++;
                        await WriteManifestQuietlyAsync(cancellationToken).ConfigureAwait(false);
                    }
                }

                startPage += request.PageBatchSize;
            }

            if (completedFragments == 0)
            {
                if (skippedFragments > 0)
                {
                    throw new TtsApiException(
                        "Не вдалося синтезувати жодного фрагмента. Перевірте, чи запущено сервер, і спробуйте ще раз.");
                }

                throw new InvalidDataException(
                    string.Equals(Path.GetExtension(fileName), ".pdf", StringComparison.OrdinalIgnoreCase)
                        ? "У файлі не знайдено текстового шару (можливо, це сканований PDF). OCR не підтримується."
                        : "У файлі не знайдено тексту.");
            }

            if (writer is not null)
            {
                progress?.Report(Report(BookExportStage.WritingPart, startPage, totalPages));
                var finishedNumber = partNumber;
                var finalPath = await FinalizePartAsync(
                    writer, partStream, tempWavPath, request.BaseName, partNumber,
                    outputDirectory, extension, request.Format, cancellationToken).ConfigureAwait(false);
                writer = null;
                partStream = null;
                tempWavPath = null;
                completedParts.Add(finalPath);
                manifestParts.Add(new ManifestPart(
                    finishedNumber, Path.GetFileName(finalPath), fragmentsInCurrentPart));
                committedCompletedFragments = completedFragments;
                committedSkippedFragments = skippedFragments;
                committedFragmentsSeen = fragmentsSeen;
                fragmentsInCurrentPart = 0;
                partNumber++;
                await WriteManifestQuietlyAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            try
            {
                writer?.Dispose();
            }
            catch
            {
                // Cleanup must not mask the original error.
            }

            try
            {
                partStream?.Dispose();
            }
            catch
            {
                // Cleanup must not mask the original error.
            }

            if (tempWavPath is not null)
            {
                TryDelete(tempWavPath);
            }

            // Leftover state after a cancel or an error: finished parts are already
            // on disk and on the manifest; an unfinished part is never recorded.
            if (manifestParts.Count > 0)
            {
                try
                {
                    _manifestStore.WriteAsync(BuildManifest(), CancellationToken.None)
                        .GetAwaiter().GetResult();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Не вдалося записати маніфест книги {BaseName}", request.BaseName);
                }
            }
        }

        _logger.LogInformation(
            "Експорт книги {BaseName} завершено: {Parts} частин ({Fragments} фрагментів, пропущено {Skipped}) у {Directory}",
            request.BaseName, completedParts.Count, completedFragments, skippedFragments, outputDirectory);
        return completedParts;
    }

    /// <summary>
    /// Synthesizes one fragment with retries (sequential, one at a time for the GPU).
    /// Returns <see langword="null"/> when every attempt failed; the caller skips
    /// the fragment and continues with the book instead of losing the whole export.
    /// </summary>
    private async Task<byte[]?> TrySynthesizeAsync(
        BookExportRequest request,
        string fragmentText,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= MaxSynthesisAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await _apiClient.SynthesizeAsync(
                    new TtsRequestDto
                    {
                        Text = fragmentText,
                        Voice = request.Voice,
                        Speed = request.Speed,
                        Volume = 1.0,
                        Translate = false
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (TtsApiException ex)
            {
                _logger.LogWarning(
                    ex, "Синтез фрагмента не вдався (спроба {Attempt} з {Max})", attempt, MaxSynthesisAttempts);
            }
        }

        return null;
    }

    /// <summary>
    /// Closes the current part: finishes the WAV, converts to MP3 when needed, and renames atomically.
    /// </summary>
    private async Task<string> FinalizePartAsync(
        WavStreamWriter writer,
        FileStream? partStream,
        string? tempWavPath,
        string baseName,
        int partNumber,
        string outputDirectory,
        string extension,
        AudioExportFormat format,
        CancellationToken cancellationToken)
    {
        writer.Finish();
        writer.Dispose();
        partStream?.Dispose();
        if (tempWavPath is null)
        {
            throw new InvalidDataException("Невизначено тимчасовий файл частини.");
        }

        var finalPath = GetFreePartPath(outputDirectory, baseName, partNumber, extension);
        if (format == AudioExportFormat.Wav)
        {
            File.Move(tempWavPath, finalPath, overwrite: false);
            return finalPath;
        }

        var wavBytes = await File.ReadAllBytesAsync(tempWavPath, cancellationToken).ConfigureAwait(false);
        var mp3Bytes = await _apiClient.ConvertAsync(wavBytes, Mp3Format, cancellationToken).ConfigureAwait(false);
        await WriteAtomicallyAsync(finalPath, mp3Bytes, cancellationToken).ConfigureAwait(false);
        TryDelete(tempWavPath);
        return finalPath;
    }

    /// <summary>Writers the file atomically: first to a temporary file, then a move.</summary>
    private static async Task WriteAtomicallyAsync(
        string destinationPath,
        byte[] data,
        CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(destinationPath);
        var directory = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            await File.WriteAllBytesAsync(tempPath, data, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    /// <summary>
    /// Splits off the last line when it ends in a hyphen after a letter, so it can be
    /// prepended to the next page batch and dehyphenated together with its continuation.
    /// </summary>
    /// <returns>The text to chunk now and the held-back last line (empty when there is none).</returns>
    private static (string Text, string Tail) SplitPendingTail(string text)
    {
        var trimmedRight = text.TrimEnd('\r', '\n');
        var lastNewline = trimmedRight.LastIndexOf('\n');
        var lastLine = lastNewline >= 0 ? trimmedRight[(lastNewline + 1)..] : trimmedRight;
        var trimmedLine = lastLine.TrimEnd(' ', '\t', '\r');
        if (trimmedLine.Length < 2 || trimmedLine[^1] != '-' || !char.IsLetter(trimmedLine[^2]))
        {
            return (text, string.Empty);
        }

        var head = lastNewline >= 0 ? trimmedRight[..(lastNewline + 1)] : string.Empty;
        return (head, lastLine);
    }

    /// <summary>
    /// Removes part files and temporary WAV files of this book that the resume manifest
    /// does not list (for example a part finalized just before a crash, before the manifest
    /// was written, or a temporary file left by a hard kill). Cleanup failures are logged,
    /// never thrown: they must not abort the export.
    /// </summary>
    private void CleanOrphanedParts(string directory, string baseName, string extension, ReaderManifest resume)
    {
        var keep = new HashSet<string>(resume.Parts.Select(part => part.FileName), StringComparer.Ordinal);
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                var name = Path.GetFileName(path);
                var isTempWav = name.StartsWith("." + baseName + "_", StringComparison.Ordinal)
                    && name.EndsWith(".tmp.wav", StringComparison.OrdinalIgnoreCase);
                var isOrphanPart = !keep.Contains(name) && IsPartFileName(name, baseName, extension);
                if (!isTempWav && !isOrphanPart)
                {
                    continue;
                }

                try
                {
                    File.Delete(path);
                    _logger.LogInformation(
                        "Прибрано незавершену частину книги {BaseName}: {File}", baseName, name);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Не вдалося прибрати незавершену частину книги {BaseName}: {File}", baseName, name);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Не вдалося переглянути теку частин книги {BaseName}", baseName);
        }
    }

    /// <summary>Whether the file name matches the <c>{BaseName}_NNN(.mp3|.wav)</c> part pattern.</summary>
    private static bool IsPartFileName(string fileName, string baseName, string extension)
    {
        var prefix = baseName + "_";
        var suffix = "." + extension;
        if (!fileName.StartsWith(prefix, StringComparison.Ordinal)
            || !fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var middle = fileName[prefix.Length..^suffix.Length];
        var numberPart = middle.Split('_')[0];
        return numberPart.Length >= 3 && numberPart.All(char.IsDigit);
    }

    /// <summary>Returns the first part number whose plain file does not exist yet.</summary>
    private static int NextFreePartNumber(string directory, string baseName, string extension)
    {
        var number = 1;
        while (File.Exists(Path.Combine(directory, $"{baseName}_{number:000}.{extension}")))
        {
            number++;
        }

        return number;
    }

    /// <summary>Returns a free part path, appending _1, _2, … on collision.</summary>
    private static string GetFreePartPath(string directory, string baseName, int partNumber, string extension)
    {
        var candidate = Path.Combine(directory, $"{baseName}_{partNumber:000}.{extension}");
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        for (var i = 1; ; i++)
        {
            candidate = Path.Combine(directory, $"{baseName}_{partNumber:000}_{i}.{extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cleanup must not mask the original error.
        }
    }
}
