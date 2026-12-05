#nullable enable

using System.Threading;
using System.Threading.Tasks;
using UA_TTS_Client.Core.Models;

namespace UA_TTS_Client.Core.Interfaces;

/// <summary>
/// Stores Reader book export manifests next to the audio parts.
/// </summary>
public interface IReaderManifestStore
{
    /// <summary>
    /// Writes the manifest atomically to <c>{BaseName}.manifest.json</c> in the manifest's output folder.
    /// </summary>
    /// <param name="manifest">Manifest to write.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="System.ArgumentNullException"><paramref name="manifest"/> is <see langword="null"/>.</exception>
    Task WriteAsync(ReaderManifest manifest, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the manifest path for the given output folder and base name.
    /// </summary>
    /// <param name="outputDirectory">Folder holding the parts.</param>
    /// <param name="baseName">Base file name of the parts.</param>
    /// <returns>The full manifest path.</returns>
    /// <exception cref="System.ArgumentException">One of the string arguments is empty.</exception>
    string GetManifestPath(string outputDirectory, string baseName);

    /// <summary>
    /// Reads the manifest for the given output folder and base name.
    /// </summary>
    /// <param name="outputDirectory">Folder holding the parts.</param>
    /// <param name="baseName">Base file name of the parts.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The manifest, or <see langword="null"/> when there is none (or it is unusable).</returns>
    /// <exception cref="System.ArgumentException">One of the string arguments is empty.</exception>
    Task<ReaderManifest?> ReadAsync(
        string outputDirectory,
        string baseName,
        CancellationToken cancellationToken = default);
}
