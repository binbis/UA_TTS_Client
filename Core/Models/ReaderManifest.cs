#nullable enable

using System;
using System.Collections.Generic;
using UA_TTS_Client.Core.Enums;

namespace UA_TTS_Client.Core.Models;

/// <summary>
/// Manifest of an in-progress or finished Reader book export, stored next to the audio parts.
/// </summary>
/// <remarks>
/// It records the source document identity, a snapshot of the settings the book was exported with,
/// and which fragments and parts are already done, so the export can be resumed later.
/// Only completed parts are listed; a part being written is never recorded.
/// </remarks>
public sealed record ReaderManifest
{
    /// <summary>Manifest format version.</summary>
    public int Version { get; init; } = 1;

    /// <summary>Base file name of the parts (for example <c>Book</c>).</summary>
    public required string BaseName { get; init; }

    /// <summary>Folder holding the parts (and this manifest).</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>Full path of the source document at export time. The name is kept for manifest compatibility.</summary>
    public required string SourcePdfPath { get; init; }

    /// <summary>Size of the source document in bytes.</summary>
    public long SourceFileSize { get; init; }

    /// <summary>Last write time of the source document at export time.</summary>
    public DateTimeOffset SourceLastWriteUtc { get; init; }

    /// <summary>Voice snapshot from the settings.</summary>
    public string? Voice { get; init; }

    /// <summary>Speech speed snapshot from the settings.</summary>
    public double Speed { get; init; } = 1.0;

    /// <summary>Chunking mode snapshot from the settings.</summary>
    public TextChunkingMode ChunkingMode { get; init; } = TextChunkingMode.Paragraphs;

    /// <summary>
    /// Version of the fragmentation algorithm (<see cref="UA_TTS_Client.Core.Interfaces.ITextChunker.AlgorithmVersion"/>)
    /// that produced the fragment counts. Resume is allowed only when it matches the current version.
    /// </summary>
    public int ChunkingVersion { get; init; }

    /// <summary>Audio format snapshot from the settings.</summary>
    public AudioExportFormat ExportFormat { get; init; } = AudioExportFormat.Mp3;

    /// <summary>Number of fragments successfully synthesized so far.</summary>
    public int LastCompletedFragment { get; init; }

    /// <summary>Number of fragments skipped after failed retries.</summary>
    public int SkippedFragments { get; init; }

    /// <summary>
    /// Total number of fragments encountered so far (completed + skipped, across resumes).
    /// Resume skips that many leading fragments of the re-parsed book.
    /// </summary>
    public int TotalFragmentsSeen { get; init; }

    /// <summary>Completed parts, in order.</summary>
    public IReadOnlyList<ManifestPart> Parts { get; init; } = [];

    /// <summary>Last update time (UTC).</summary>
    public DateTimeOffset UpdatedAtUtc { get; init; }
}

/// <summary>
/// One finished audio part of a book export.
/// </summary>
/// <param name="Number">1-based part number (the <c>NNN</c> in the file name).</param>
/// <param name="FileName">Part file name without the folder.</param>
/// <param name="FragmentCount">Number of fragments stored in the part.</param>
public sealed record ManifestPart(int Number, string FileName, int FragmentCount);
