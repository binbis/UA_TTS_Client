#nullable enable

using UA_TTS_Client.Core.Enums;

namespace UA_TTS_Client.Core.Models;

/// <summary>
/// Parameters for exporting a whole book (PDF, DOCX, ODT or TXT) into numbered audio parts.
/// </summary>
public sealed record BookExportRequest
{
    /// <summary>Path to the source document file.</summary>
    public required string SourceFilePath { get; init; }

    /// <summary>Folder where the audio parts are written.</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>Base file name of the parts (for example <c>Book</c> for <c>Book_001.mp3</c>).</summary>
    public required string BaseName { get; init; }

    /// <summary>Voice name; <see langword="null"/> means the server's default voice.</summary>
    public string? Voice { get; init; }

    /// <summary>Speech speed; 1.0 is normal.</summary>
    public double Speed { get; init; } = 1.0;

    /// <summary>
    /// Text chunking options. Books always use the fixed defaults (sentence packing up to
    /// 1000 characters), independent of the Quick TTS chunking mode in the settings.
    /// </summary>
    public TextChunkingOptions Chunking { get; init; } =
        new() { Mode = TextChunkingMode.MaxLength, MaxChunkLength = 1000 };

    /// <summary>Audio format of the parts.</summary>
    public AudioExportFormat Format { get; init; } = AudioExportFormat.Mp3;

    /// <summary>
    /// Existing manifest to resume from, or <see langword="null"/> for a fresh export.
    /// When set, the leading fragments it already covers are skipped and part
    /// numbering (and the manifest) continue from it.
    /// </summary>
    public ReaderManifest? ResumeManifest { get; init; }

    /// <summary>Number of PDF pages per parse request (PDF only; other formats are parsed whole).</summary>
    public int PageBatchSize { get; init; } = 100;

    /// <summary>Target number of characters per part (a part never splits a fragment).</summary>
    public int TargetPartChars { get; init; } = 12_000;
}
