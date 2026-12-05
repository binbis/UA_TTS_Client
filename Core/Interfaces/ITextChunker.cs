#nullable enable

using System;
using System.Collections.Generic;
using UA_TTS_Client.Core.Models;

namespace UA_TTS_Client.Core.Interfaces;

/// <summary>
/// Splits text into logical fragments for chunked synthesis.
/// </summary>
/// <remarks>
/// The implementation must not depend on the UI, the network, or audio: it is a pure synchronous function
/// "text → fragments". It performs exactly two text transformations: dehyphenation (joining a word split
/// across a line break) and whitespace normalization.
/// </remarks>
public interface ITextChunker
{
    /// <summary>
    /// Version of the fragmentation algorithm.
    /// </summary>
    /// <remarks>
    /// Bump this value on every change that can alter fragment boundaries or counts. The Reader resume
    /// manifest stores the version it was written with and refuses to resume when it differs from the
    /// current one, because resume skips fragments by count.
    /// </remarks>
    int AlgorithmVersion { get; }

    /// <summary>
    /// Splits the text into fragments according to the mode.
    /// </summary>
    /// <param name="text">Input text.</param>
    /// <param name="options">Chunking options.</param>
    /// <returns>Fragments with sequential numbers starting from 1; an empty list if there is no text.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    IReadOnlyList<TextFragment> Split(string text, TextChunkingOptions options);
}
