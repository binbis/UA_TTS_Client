#nullable enable

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using UA_TTS_Client.Core.Interfaces;

namespace UA_TTS_Client.Views.Services;

/// <summary>
/// System folder picker based on Avalonia <see cref="IStorageProvider"/>.
/// </summary>
/// <remarks>
/// The only UI-specific service in the application: <c>Infrastructure</c> must not depend on
/// Avalonia, so the dialog lives in <c>Views</c>. Call only from the UI thread.
/// </remarks>
public sealed class AvaloniaFolderPickerService : IFolderPickerService
{
    /// <inheritdoc />
    public async Task<string?> PickFolderAsync(
        string? suggestedPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            desktop.MainWindow?.StorageProvider is not { } storageProvider)
        {
            return null;
        }

        var options = new FolderPickerOpenOptions
        {
            AllowMultiple = false
        };
        if (!string.IsNullOrWhiteSpace(suggestedPath) && Directory.Exists(suggestedPath))
        {
            var start = await storageProvider.TryGetFolderFromPathAsync(suggestedPath.Trim());
            if (start is not null)
            {
                options.SuggestedStartLocation = start;
            }
        }

        var folders = await storageProvider.OpenFolderPickerAsync(options);
        if (folders is null || folders.Count == 0)
        {
            return null;
        }

        return folders[0].TryGetLocalPath();
    }
}
