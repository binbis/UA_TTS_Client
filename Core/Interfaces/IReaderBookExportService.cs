#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UA_TTS_Client.Core.Exceptions;
using UA_TTS_Client.Core.Models;

namespace UA_TTS_Client.Core.Interfaces;

/// <summary>
/// Exports a whole book (PDF, DOCX, ODT or TXT) into numbered audio parts, streaming WAV to disk.
/// </summary>
/// <remarks>
/// The service does not depend on the UI: the caller passes the source path and the
/// output folder, progress comes through <see cref="IProgress{T}"/>. Synthesis runs
/// sequentially so as not to overload the GPU. This service is intentionally separate
/// from <see cref="IAudioExportService"/> so that Quick TTS keeps its behaviour.
/// </remarks>
public interface IReaderBookExportService
{
    /// <summary>
    /// Parses the document (in page batches for PDF, whole for other formats), synthesizes every fragment, and writes
    /// <c>{BaseName}_{NNN}.mp3</c> / <c>.wav</c> parts to <paramref name="BookExportRequest.OutputDirectory"/>.
    /// </summary>
    /// <param name="request">Export parameters.</param>
    /// <param name="progress">Progress receiver, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Paths of the finished parts, in order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The source file does not exist, or no text could be synthesized.</exception>
    /// <exception cref="InvalidDataException">The document has no text (a PDF without a text layer is probably a scan), or a WAV fragment is invalid.</exception>
    /// <exception cref="TtsApiException">The server is unavailable or returned an error.</exception>
    /// <exception cref="IOException">A part file could not be written.</exception>
    Task<IReadOnlyList<string>> ExportBookAsync(
        BookExportRequest request,
        IProgress<BookExportProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
