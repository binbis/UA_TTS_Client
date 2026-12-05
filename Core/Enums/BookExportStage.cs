#nullable enable

namespace UA_TTS_Client.Core.Enums;

/// <summary>
/// Stages of a Reader book export.
/// </summary>
public enum BookExportStage
{
    /// <summary>Extracting text from a page batch of the document.</summary>
    Parsing,

    /// <summary>Synthesizing text fragments sequentially.</summary>
    Synthesizing,

    /// <summary>Closing a finished part (conversion for MP3, atomic rename).</summary>
    WritingPart
}
