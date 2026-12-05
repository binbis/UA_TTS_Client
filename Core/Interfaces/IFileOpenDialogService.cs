#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;

namespace UA_TTS_Client.Core.Interfaces;

/// <summary>
/// Selects a file to open through the system dialog.
/// </summary>
/// <remarks>
/// The interface lives in <c>Core</c> so that the ViewModel does not depend on Avalonia; the implementation is
/// the only UI-specific service in <c>Views/Services</c>.
/// </remarks>
public interface IFileOpenDialogService
{
    /// <summary>
    /// Shows the file open dialog.
    /// </summary>
    /// <param name="fileNameFilter">File name pattern for the filter (for example <c>*.pdf</c>), or several patterns separated by <c>;</c> (for example <c>*.pdf;*.docx</c>).</param>
    /// <param name="cancellationToken">Cancellation token for the operation.</param>
    /// <returns>The local path, or <see langword="null"/> if the user canceled the dialog.</returns>
    /// <exception cref="ArgumentException"><paramref name="fileNameFilter"/> is empty.</exception>
    Task<string?> PickOpenPathAsync(
        string fileNameFilter,
        CancellationToken cancellationToken = default);
}
