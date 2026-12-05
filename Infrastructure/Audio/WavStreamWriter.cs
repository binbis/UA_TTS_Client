#nullable enable

using System;
using System.IO;
using System.Text;

namespace UA_TTS_Client.Infrastructure.Audio;

/// <summary>
/// Streams WAV fragments to disk instead of keeping them in memory.
/// </summary>
/// <remarks>
/// <para>Used by the Reader book export so that a book never accumulates in RAM:
/// each part is at most a few dozen megabytes. The WAV layout is identical to
/// <see cref="WavAudioConcatenator"/> (24 kHz, mono, 16-bit PCM, 44-byte header),
/// and fragment validation is shared with it via <see cref="WavAudioConcatenator.ExtractDataChunk"/>.</para>
/// <para>The header is written last by <see cref="Finish"/> (the first 44 bytes are
/// reserved on creation), so call <see cref="Finish"/> before closing the stream.</para>
/// </remarks>
public sealed class WavStreamWriter : IDisposable
{
    private const int ExpectedSampleRate = 24000;
    private const short PcmAudioFormat = 1;
    private const short ExpectedChannels = 1;
    private const short ExpectedBitsPerSample = 16;
    private const int HeaderSize = 44;

    private readonly Stream _output;
    private long _dataSize;
    private bool _finished;

    /// <summary>
    /// Creates the writer on a seekable, writable stream.
    /// </summary>
    /// <param name="output">Destination stream (kept open; the caller disposes it).</param>
    /// <exception cref="ArgumentNullException"><paramref name="output"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The stream is not seekable or not writable.</exception>
    public WavStreamWriter(Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanSeek || !output.CanWrite)
        {
            throw new ArgumentException("Потік для запису WAV має бути seekable та writable.", nameof(output));
        }

        _output = output;
        _output.Position = 0;
        _output.Write(new byte[HeaderSize], 0, HeaderSize);
    }

    /// <summary>
    /// Appends the PCM data of a single synthesized WAV fragment.
    /// </summary>
    /// <param name="wavFragment">WAV file contents from the server (24 kHz, mono, 16-bit PCM).</param>
    /// <param name="fragmentIndex">Fragment index (for error reporting).</param>
    /// <exception cref="InvalidDataException">The fragment is not a valid WAV of the expected format.</exception>
    public void WritePcm(byte[] wavFragment, int fragmentIndex)
    {
        ArgumentNullException.ThrowIfNull(wavFragment);
        if (_finished)
        {
            throw new ObjectDisposedException(nameof(WavStreamWriter), "Writer уже завершено.");
        }

        var dataChunk = WavAudioConcatenator.ExtractDataChunk(wavFragment, fragmentIndex);
        if (_dataSize + dataChunk.Length > int.MaxValue - HeaderSize)
        {
            throw new InvalidDataException("Частина книги перевищила максимальний розмір WAV (RIFF 32-bit).");
        }

        _output.Write(dataChunk, 0, dataChunk.Length);
        _dataSize += dataChunk.Length;
    }

    /// <summary>
    /// Writes the RIFF header (patched into the reserved first 44 bytes) and flushes.
    /// </summary>
    public void Finish()
    {
        if (_finished)
        {
            return;
        }

        if (_dataSize == 0)
        {
            throw new InvalidDataException("Немає аудіоданих для запису WAV.");
        }

        var dataSize = checked((int)_dataSize);
        _output.Flush();
        _output.Position = 0;
        using var writer = new BinaryWriter(_output, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(dataSize + HeaderSize - 8);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write(PcmAudioFormat);
        writer.Write(ExpectedChannels);
        writer.Write(ExpectedSampleRate);
        writer.Write(ExpectedSampleRate * ExpectedChannels * ExpectedBitsPerSample / 8);
        writer.Write((short)(ExpectedChannels * ExpectedBitsPerSample / 8));
        writer.Write(ExpectedBitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataSize);
        writer.Flush();

        _output.Position = _dataSize + HeaderSize;
        _output.Flush();
        _finished = true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // The stream is owned by the caller; nothing to close here.
    }
}
