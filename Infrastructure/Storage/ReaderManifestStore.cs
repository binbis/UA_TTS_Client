#nullable enable

using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UA_TTS_Client.Core.Interfaces;
using UA_TTS_Client.Core.Models;

namespace UA_TTS_Client.Infrastructure.Storage;

/// <summary>
/// Stores Reader book export manifests atomically next to the audio parts.
/// </summary>
public sealed class ReaderManifestStore : IReaderManifestStore
{
    private const string Suffix = ".manifest.json";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ILogger<ReaderManifestStore> _logger;

    /// <summary>
    /// Creates the store.
    /// </summary>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException"><paramref name="logger"/> is <see langword="null"/>.</exception>
    public ReaderManifestStore(ILogger<ReaderManifestStore> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task WriteAsync(ReaderManifest manifest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var path = GetManifestPath(manifest.OutputDirectory, manifest.BaseName);
        var json = JsonSerializer.Serialize(manifest, SerializerOptions);
        var tempPath = string.Concat(path, ".", Guid.NewGuid().ToString("N"), ".tmp");

        try
        {
            await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }

        _logger.LogDebug(
            "Маніфест записано: {Path} (фрагментів: {Fragments}, частин: {Parts})",
            path, manifest.LastCompletedFragment, manifest.Parts.Count);
    }

    /// <inheritdoc />
    public async Task<ReaderManifest?> ReadAsync(
        string outputDirectory,
        string baseName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseName);
        var path = GetManifestPath(outputDirectory, baseName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            var manifest = JsonSerializer.Deserialize<ReaderManifest>(json, SerializerOptions);
            if (manifest is null)
            {
                _logger.LogWarning("Маніфест {Path} порожній — ігноруємо", path);
            }

            return manifest;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Маніфест {Path} пошкоджено — ігноруємо", path);
            return null;
        }
    }

    /// <inheritdoc />
    public string GetManifestPath(string outputDirectory, string baseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseName);
        return Path.Combine(Path.GetFullPath(outputDirectory), baseName + Suffix);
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
