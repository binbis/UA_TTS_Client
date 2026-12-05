#nullable enable

using System.Threading;
using System.Threading.Tasks;

namespace UA_TTS_Client.Core.Interfaces;

/// <summary>
/// Selects a folder through the system dialog.
/// </summary>
/// <remarks>
/// The interface lives in <c>Core</c> so that the ViewModel does not depend on Avalonia; the implementation is
/// the only UI-specific service in <c>Views/Services</c>.
/// </remarks>
public interface IFolderPickerService
{
    /// <summary>
    /// Shows the folder picker dialog.
    /// </summary>
    /// <param name="suggestedPath">Suggested start folder, or <see langword="null"/> for the default.</param>
    /// <param name="cancellationToken">Cancellation token for the operation.</param>
    /// <returns>The local path, or <see langword="null"/> if the user canceled the dialog.</returns>
    Task<string?> PickFolderAsync(
        string? suggestedPath,
        CancellationToken cancellationToken = default);
}
